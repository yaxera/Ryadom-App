using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ryadom.Core;

namespace Ryadom.App;

/// <summary>
/// Small token-protected HTTP server for uploading files from a phone browser.
/// It uses a raw TcpListener instead of HttpListener so it needs no URL ACL or
/// administrator rights on Windows. A browser page sends each file as a raw
/// POST body, which keeps the server small and works in Safari and Chrome.
/// </summary>
public sealed class PhoneUploadServer : IDisposable
{
    private const int PreferredPort = 47830;
    private const long MaxUploadBytes = 64L * 1024 * 1024 * 1024;
    private readonly TransferCoordinator _coordinator;
    private readonly object _sync = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string? _token;
    private string? _url;
    private bool _disposed;

    public PhoneUploadServer(TransferCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public event Action? StateChanged;
    public event Action<string>? UploadCompleted;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _listener is not null;
            }
        }
    }

    public string? Url
    {
        get
        {
            lock (_sync)
            {
                return _url;
            }
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PhoneUploadServer));
            }

            if (_listener is not null)
            {
                return;
            }
        }

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Any, PreferredPort);
            try
            {
                listener.Start(32);
            }
            catch (SocketException)
            {
                listener.Stop();
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start(32);
            }

            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var host = _coordinator.LocalIpAddress;
            if (string.IsNullOrWhiteSpace(host))
            {
                throw new InvalidOperationException(Loc.T("Не удалось определить адрес в локальной сети."));
            }

            var url = $"http://{host}:{port}/?t={token}";
            var cts = new CancellationTokenSource();
            lock (_sync)
            {
                if (_disposed)
                {
                    cts.Dispose();
                    listener.Stop();
                    throw new ObjectDisposedException(nameof(PhoneUploadServer));
                }

                _listener = listener;
                _cts = cts;
                _token = token;
                _url = url;
                _acceptTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            }

            RaiseStateChanged();
        }
        catch
        {
            try
            {
                listener?.Stop();
            }
            catch
            {
            }

            throw;
        }
    }

    public void Stop()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            listener = _listener;
            cts = _cts;
            _listener = null;
            _cts = null;
            _token = null;
            _url = null;
            _acceptTask = null;
        }

        if (listener is null)
        {
            return;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            listener.Stop();
        }
        catch
        {
        }

        cts?.Dispose();
        RaiseStateChanged();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
    }

    private void RaiseStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Phone upload state handler error: {ex}");
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await Task.Delay(80, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientSafeAsync(client, token));
        }
    }

    private async Task HandleClientSafeAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                await HandleClientAsync(stream, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Phone upload request error: {ex}");
        }
    }

    private async Task HandleClientAsync(NetworkStream stream, CancellationToken token)
    {
        var (headerText, leftover) = await ReadHeadersAsync(stream, token).ConfigureAwait(false);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return;
        }

        var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 3)
        {
            await SendResponseAsync(stream, 400, "text/plain; charset=utf-8",
                "Bad request", token).ConfigureAwait(false);
            return;
        }

        var method = requestParts[0].ToUpperInvariant();
        var target = requestParts[1];
        var questionIndex = target.IndexOf('?');
        var path = questionIndex >= 0 ? target[..questionIndex] : target;
        var queryText = questionIndex >= 0 ? target[(questionIndex + 1)..] : "";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var separator = lines[i].IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            headers[lines[i][..separator].Trim()] = lines[i][(separator + 1)..].Trim();
        }

        if (method == "GET" && path == "/favicon.ico")
        {
            await SendResponseAsync(stream, 204, "image/x-icon", "", token).ConfigureAwait(false);
            return;
        }

        var query = ParseQuery(queryText);
        var expectedToken = _token;
        if (expectedToken is null ||
            !query.TryGetValue("t", out var suppliedToken) ||
            !FixedTimeEquals(suppliedToken, expectedToken))
        {
            await SendResponseAsync(stream, 403, "text/html; charset=utf-8",
                BuildDeniedPage(), token).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path == "/")
        {
            await SendResponseAsync(stream, 200, "text/html; charset=utf-8",
                BuildPage(), token).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path == "/upload")
        {
            if (!headers.TryGetValue("Content-Length", out var lengthText) ||
                !long.TryParse(lengthText, out var contentLength))
            {
                await SendResponseAsync(stream, 411, "text/plain; charset=utf-8",
                    "Content-Length required", token).ConfigureAwait(false);
                return;
            }

            if (contentLength <= 0 || contentLength > MaxUploadBytes)
            {
                await SendResponseAsync(stream, 413, "text/plain; charset=utf-8",
                    "File is too large", token).ConfigureAwait(false);
                return;
            }

            if (!query.TryGetValue("name", out var rawName) || string.IsNullOrWhiteSpace(rawName) || rawName.Length > 700)
            {
                await SendResponseAsync(stream, 400, "text/plain; charset=utf-8",
                    "File name required", token).ConfigureAwait(false);
                return;
            }

            string savedName;
            try
            {
                savedName = await SaveUploadAsync(stream, leftover, contentLength, rawName, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                await SendResponseAsync(stream, 500, "text/plain; charset=utf-8",
                    "Could not save the file", token).ConfigureAwait(false);
                return;
            }

            await SendResponseAsync(stream, 200, "text/plain; charset=utf-8",
                "OK", token).ConfigureAwait(false);
            try
            {
                UploadCompleted?.Invoke(savedName);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Phone upload completed handler error: {ex}");
            }

            return;
        }

        await SendResponseAsync(stream, 404, "text/plain; charset=utf-8",
            "Not found", token).ConfigureAwait(false);
    }

    private static async Task<(string HeaderText, byte[] Leftover)> ReadHeadersAsync(
        NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[32 * 1024];
        var total = 0;
        var headerEnd = -1;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new IOException("The connection was closed before HTTP headers arrived.");
            }

            total += read;
            for (var i = Math.Max(0, total - read - 3); i <= total - 4; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                {
                    headerEnd = i;
                    break;
                }
            }

            if (headerEnd >= 0)
            {
                break;
            }
        }

        if (headerEnd < 0)
        {
            throw new InvalidDataException("The HTTP headers are too large.");
        }

        var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var leftover = new byte[total - (headerEnd + 4)];
        Buffer.BlockCopy(buffer, headerEnd + 4, leftover, 0, leftover.Length);
        return (headerText, leftover);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = equals >= 0 ? part[..equals] : part;
            var value = equals >= 0 ? part[(equals + 1)..] : "";
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                value = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch
            {
                // Invalid percent-encoding cannot match a token and is rejected below.
            }

            result[key] = value;
        }

        return result;
    }

    private async Task<string> SaveUploadAsync(
        NetworkStream stream,
        byte[] leftover,
        long contentLength,
        string rawName,
        CancellationToken token)
    {
        var receiveFolder = _coordinator.ReceiveFolder;
        Directory.CreateDirectory(receiveFolder);
        var fileName = SanitizeUploadedFileName(rawName);
        var tempPath = Path.Combine(receiveFolder, ".ryadom-web-" + Guid.NewGuid().ToString("N") + ".tmp");
        var written = 0L;
        try
        {
            await using (var file = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81_920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var firstCount = (int)Math.Min(leftover.Length, contentLength);
                if (firstCount > 0)
                {
                    await file.WriteAsync(leftover.AsMemory(0, firstCount), token).ConfigureAwait(false);
                    written += firstCount;
                }

                var buffer = new byte[81_920];
                while (written < contentLength)
                {
                    var toRead = (int)Math.Min(buffer.Length, contentLength - written);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        throw new IOException("The connection was closed before the file finished uploading.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    written += read;
                }

                await file.FlushAsync(token).ConfigureAwait(false);
            }

            return MoveToUniqueDestination(tempPath, receiveFolder, fileName);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
            }

            throw;
        }
    }

    private static string MoveToUniqueDestination(string tempPath, string folder, string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = fileName;
        for (var suffix = 1; suffix < 100_000; suffix++)
        {
            var destination = Path.Combine(folder, candidate);
            try
            {
                File.Move(tempPath, destination);
                return candidate;
            }
            catch (IOException) when (File.Exists(destination))
            {
                candidate = $"{stem} ({suffix}){extension}";
            }
        }

        throw new IOException("Could not choose a free file name.");
    }

    private static string SanitizeUploadedFileName(string rawName)
    {
        var normalized = rawName.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        if (slash >= 0)
        {
            normalized = normalized[(slash + 1)..];
        }

        normalized = normalized.Trim();
        if (string.IsNullOrEmpty(normalized) || normalized is "." or "..")
        {
            throw new InvalidDataException("The file name is empty or invalid.");
        }

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch < 32 || Array.IndexOf(invalid, ch) >= 0)
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(ch);
            }
        }

        var name = builder.ToString().TrimEnd(' ', '.');
        if (name.Length == 0)
        {
            name = "file";
        }

        if (name.Length > 180)
        {
            var extension = Path.GetExtension(name);
            if (extension.Length > 20)
            {
                extension = "";
            }

            var stem = extension.Length > 0 ? Path.GetFileNameWithoutExtension(name) : name;
            var maxStem = Math.Max(1, 180 - extension.Length);
            name = (stem.Length > maxStem ? stem[..maxStem] : stem).TrimEnd(' ', '.') + extension;
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        if (reserved.Contains(Path.GetFileNameWithoutExtension(name)))
        {
            name = "_" + name;
        }

        return name;
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.ASCII.GetBytes(left);
        var rightBytes = Encoding.ASCII.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static async Task SendResponseAsync(
        NetworkStream stream,
        int status,
        string contentType,
        string body,
        CancellationToken token)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var headers = new StringBuilder();
        headers.Append("HTTP/1.1 ").Append(status).Append(' ').Append(ReasonPhrase(status)).Append("\r\n");
        headers.Append("Content-Type: ").Append(contentType).Append("\r\n");
        headers.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
        headers.Append("Connection: close\r\n");
        headers.Append("Cache-Control: no-store\r\n");
        headers.Append("X-Content-Type-Options: nosniff\r\n");
        headers.Append("Referrer-Policy: no-referrer\r\n");
        if (contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
        {
            headers.Append("Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src data:\r\n");
        }

        headers.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
        }

        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        411 => "Length Required",
        413 => "Payload Too Large",
        500 => "Internal Server Error",
        _ => "Status"
    };

    private string BuildDeniedPage()
    {
        var ru = _coordinator.Language == AppLanguage.Russian;
        var title = ru ? "Ссылка недействительна" : "Invalid link";
        var text = ru
            ? "Откройте актуальную ссылку в разделе «Приём с телефона» настроек «Рядом» на компьютере."
            : "Open the current link in the “Receive from phone” section of Ryadom Settings on the computer.";
        return "<!doctype html><html lang=\"" + (ru ? "ru" : "en") +
               "\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>" +
               WebUtility.HtmlEncode(title) + "</title><style>body{font-family:system-ui,-apple-system,sans-serif;background:#f5f5f0;color:#1c2a22;margin:0;padding:32px;line-height:1.5}.card{max-width:480px;margin:10vh auto;background:#fff;border-radius:22px;padding:26px;box-shadow:0 10px 35px rgba(16,36,27,.1)}h1{font-size:24px;margin:0 0 10px}p{margin:0;color:#55665c}</style></head><body><main class=\"card\"><h1>" +
               WebUtility.HtmlEncode(title) + "</h1><p>" + WebUtility.HtmlEncode(text) + "</p></main></body></html>";
    }

    private string BuildPage()
    {
        var ru = _coordinator.Language == AppLanguage.Russian;
        var computer = WebUtility.HtmlEncode(_coordinator.DisplayName);
        var uploadUrl = JsonSerializer.Serialize("/upload?t=" + _token);
        var ruFlag = ru ? "true" : "false";
        var htmlLang = ru ? "ru" : "en";
        var page = $$$"""
<!doctype html>
<html lang="{{{htmlLang}}}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="color-scheme" content="light">
<title>{{{(ru ? "Рядом — отправить файлы на компьютер" : "Ryadom — send files to computer")}}}</title>
<style>
:root{color-scheme:light;--bg:#f5f5f0;--surface:#fff;--ink:#1c2a22;--muted:#5f7067;--accent:#1d6a4f;--accent-soft:#e7f3ed;--line:#dfe8e1}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,system-ui,sans-serif;line-height:1.45}
main{max-width:560px;margin:0 auto;padding:28px 18px 40px}
.brand{display:flex;align-items:center;gap:13px;margin-bottom:24px}
.logo{width:48px;height:48px;border-radius:15px;background:var(--accent);color:#fff;display:flex;align-items:center;justify-content:center;font-size:27px;font-weight:700}
.eyebrow{font-size:11px;font-weight:700;letter-spacing:.08em;color:var(--accent);margin-bottom:3px}
h1{font-size:24px;line-height:1.18;margin:0;letter-spacing:-.02em}
.card{background:var(--surface);border:1px solid var(--line);border-radius:22px;padding:21px;box-shadow:0 8px 28px rgba(16,36,27,.07)}
.computer{background:var(--accent-soft);color:var(--accent);border-radius:14px;padding:12px 14px;font-size:13px;margin-bottom:17px}
.computer strong{display:block;font-size:16px;margin-top:2px;color:var(--ink);overflow-wrap:anywhere}
.hint{color:var(--muted);font-size:13.5px;margin:0 0 15px}
input[type=file]{position:absolute;opacity:0;width:1px;height:1px;overflow:hidden}
.pick{display:block;text-align:center;border:1.5px dashed #a7c9b7;border-radius:16px;padding:18px 14px;font-size:15px;font-weight:650;color:var(--accent);background:#f8fcf9;cursor:pointer}
.pick:active{background:var(--accent-soft)}
button{display:block;width:100%;border:0;border-radius:15px;padding:14px 18px;margin-top:12px;background:var(--accent);color:#fff;font:inherit;font-weight:700;font-size:15px;cursor:pointer}
button:disabled{opacity:.4;cursor:default}
#status{min-height:22px;margin-top:12px;font-size:13px;color:var(--muted);overflow-wrap:anywhere}
.small{color:#84938a;font-size:11.5px;margin:17px 2px 0}
</style>
</head>
<body>
<main>
<div class="brand">
<div class="logo" aria-hidden="true">⇄</div>
<div><div class="eyebrow">{{{(ru ? "РЯДОМ · ЛОКАЛЬНАЯ СЕТЬ" : "RYADOM · LOCAL NETWORK")}}}</div><h1>{{{(ru ? "Отправить файлы на компьютер" : "Send files to your computer")}}}</h1></div>
</div>
<section class="card">
<div class="computer">{{{(ru ? "Компьютер" : "Computer")}}}<strong>{{{computer}}}</strong></div>
<p class="hint">{{{(ru ? "Выберите один или несколько файлов. Они сохранятся в папку приёма на компьютере." : "Choose one or several files. They will be saved to the receive folder on the computer.")}}}</p>
<label class="pick" for="files">{{{(ru ? "Выбрать файлы" : "Choose files")}}}</label>
<input id="files" type="file" multiple>
<button id="send" type="button" disabled>{{{(ru ? "Отправить файлы" : "Send files")}}}</button>
<div id="status" role="status" aria-live="polite"></div>
</section>
<p class="small">{{{(ru ? "Файлы передаются напрямую по вашей локальной сети. Ссылка действует, пока сервер запущен на компьютере." : "Files are transferred directly over your local network. This link works while the server is running on the computer.")}}}</p>
</main>
<script>
(function(){
  var ru={{{ruFlag}}};
  var uploadUrl={{{uploadUrl}}};
  var input=document.getElementById('files');
  var button=document.getElementById('send');
  var status=document.getElementById('status');
  var busy=false;
  function t(r,e){return ru?r:e;}
  function refresh(){button.disabled=busy||input.files.length===0;}
  function uploadOne(file,index,total){
    return new Promise(function(resolve,reject){
      var xhr=new XMLHttpRequest();
      xhr.open('POST',uploadUrl+'&name='+encodeURIComponent(file.name));
      xhr.setRequestHeader('Content-Type','application/octet-stream');
      xhr.upload.onprogress=function(e){
        if(e.lengthComputable){
          status.textContent=t('Отправка ','Sending ')+(index+1)+' / '+total+' · '+file.name+' — '+Math.round(e.loaded*100/e.total)+'%';
        }
      };
      xhr.onload=function(){if(xhr.status>=200&&xhr.status<300){resolve();}else{reject(new Error(xhr.responseText||('HTTP '+xhr.status)));}};
      xhr.onerror=function(){reject(new Error(t('Ошибка сети','Network error')));};
      xhr.send(file);
    });
  }
  input.addEventListener('change',function(){status.textContent='';refresh();});
  button.addEventListener('click',async function(){
    var files=Array.from(input.files);
    if(busy||files.length===0){return;}
    busy=true;refresh();
    var done=0;
    try{
      for(var i=0;i<files.length;i++){
        await uploadOne(files[i],i,files.length);
        done++;
      }
      status.textContent=t('Готово! Файлов отправлено: ','Done! Files sent: ')+done;
      input.value='';
    }catch(e){
      status.textContent=t('Ошибка: ','Error: ')+(e&&e.message?e.message:e);
    }finally{
      busy=false;refresh();
    }
  });
  refresh();
})();
</script>
</body>
</html>
""";
        return page;
    }
}
