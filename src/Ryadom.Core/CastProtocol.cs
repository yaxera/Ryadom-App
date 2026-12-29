using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ryadom.Core;

/// <summary>
/// Small LAN protocol used by the "Cast to TV" feature.
/// Control messages are length-prefixed JSON; media frames carry a one-byte kind (JPEG or PCM audio).
/// Older receivers get legacy raw JPEG frames because they do not advertise typed-frame support.
/// Video is streamed from a tiny HTTP server hosted by the sender.
/// </summary>
public static class CastProtocol
{
    public const int Version = 1;
    public const int FrameVersion = 2;
    public const int MaxJsonBytes = 256 * 1024;
    public const int MaxFrameBytes = 12 * 1024 * 1024;
    public const byte FrameKindJpeg = 1;
    public const byte FrameKindAudioPcm16 = 2;
    public const string FeatureScreenAudio = "screen-audio";
    public const string ModeScreen = "screen";
    public const string ModeVideo = "video";
    public const string HelloType = "cast-hello";
    public const string AcceptType = "cast-accept";
    public const string DeclineType = "cast-decline";
    public const string StopType = "cast-stop";
    public const string StateType = "cast-state";

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task WriteJsonAsync(Stream stream, object message, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        await WriteFrameAsync(stream, payload, token).ConfigureAwait(false);
    }

    public static async Task<JsonDocument> ReadJsonAsync(Stream stream, CancellationToken token)
    {
        var payload = await ReadFrameAsync(stream, MaxJsonBytes, token).ConfigureAwait(false)
            ?? throw new EndOfStreamException("Соединение с телевизором закрыто.");
        return JsonDocument.Parse(payload);
    }

    public static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        if (payload.Length <= 0 || payload.Length > MaxFrameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(payload));
        }

        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, payload.Length);
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a media frame whose payload starts with a kind byte. The kind is included in the
    /// length prefix, so older receivers never consume a typed frame unless they negotiated it.
    /// </summary>
    public static async Task WriteTypedFrameAsync(
        Stream stream,
        byte kind,
        ReadOnlyMemory<byte> payload,
        CancellationToken token)
    {
        if (kind is not (FrameKindJpeg or FrameKindAudioPcm16))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (payload.Length <= 0 || payload.Length > MaxFrameBytes - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(payload));
        }

        var header = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), payload.Length + 1);
        header[4] = kind;
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>Returns null when the peer closed the connection cleanly before a frame.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        var prefix = new byte[4];
        var read = 0;
        while (read < prefix.Length)
        {
            var got = await stream.ReadAsync(prefix.AsMemory(read, prefix.Length - read), token).ConfigureAwait(false);
            if (got == 0)
            {
                if (read == 0)
                {
                    return null;
                }

                throw new EndOfStreamException("Соединение закрыто посреди сообщения.");
            }

            read += got;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length <= 0 || length > maxBytes)
        {
            throw new InvalidDataException("Некорректный размер сообщения трансляции.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        return payload;
    }

    public static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static string? MessageType(JsonElement element) => GetString(element, "type");

    public static int? GetInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number)
            ? number
            : null;

    public static bool HasFeature(string? features, string feature)
    {
        if (string.IsNullOrWhiteSpace(features))
        {
            return false;
        }

        foreach (var part in features.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(part, feature, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>PCM format of the audio stream attached to a screen-cast session.</summary>
public sealed record CastAudioFormat(int SampleRate, int Channels, int Bits, string Encoding)
{
    public const string Pcm16 = "pcm16";

    public bool IsPcm16 =>
        Bits == 16 &&
        (Channels == 1 || Channels == 2) &&
        SampleRate is >= 8000 and <= 192000 &&
        string.Equals(Encoding, Pcm16, StringComparison.OrdinalIgnoreCase);

    public static CastAudioFormat? FromHello(JsonElement hello)
    {
        var sampleRate = CastProtocol.GetInt32(hello, "audioSampleRate");
        var channels = CastProtocol.GetInt32(hello, "audioChannels");
        var bits = CastProtocol.GetInt32(hello, "audioBits");
        var encoding = CastProtocol.GetString(hello, "audioEncoding");
        if (sampleRate is null || channels is null || bits is null || string.IsNullOrWhiteSpace(encoding))
        {
            return null;
        }

        return new CastAudioFormat(sampleRate.Value, channels.Value, bits.Value, encoding);
    }
}

public sealed class CastHelloFrame
{
    public string Type { get; set; } = CastProtocol.HelloType;
    public int Version { get; set; } = CastProtocol.Version;
    public int FrameVersion { get; set; } = CastProtocol.FrameVersion;
    public string? Features { get; set; }
    public string SenderId { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string Mode { get; set; } = CastProtocol.ModeScreen;
    public string? Title { get; set; }
    public string? VideoUrl { get; set; }
    public int AudioSampleRate { get; set; }
    public int AudioChannels { get; set; }
    public int AudioBits { get; set; }
    public string? AudioEncoding { get; set; }
}

public sealed class CastControlFrame
{
    public string Type { get; set; } = "";
    public string? Message { get; set; }
    public string? Title { get; set; }
    public int FrameVersion { get; set; }
    public string? Features { get; set; }
}

/// <summary>Client side of a cast session (senders: Windows module and Android app).</summary>
public sealed class CastSenderClient : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private bool _disposed;

    private CastSenderClient(TcpClient client, NetworkStream stream)
    {
        _client = client;
        _stream = stream;
    }

    public int FrameVersion { get; private set; }
    public string? Features { get; private set; }
    public bool SupportsTypedFrames => FrameVersion >= CastProtocol.FrameVersion;
    public bool SupportsScreenAudio =>
        SupportsTypedFrames && CastProtocol.HasFeature(Features, CastProtocol.FeatureScreenAudio);

    public static async Task<CastSenderClient> ConnectAsync(
        string host,
        int port,
        CastHelloFrame hello,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(host) || port is <= 0 or > 65535)
        {
            throw new ArgumentException("Некорректный адрес телевизора.");
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port, token).ConfigureAwait(false);
            try
            {
                client.SendBufferSize = 1024 * 1024;
                client.ReceiveBufferSize = 256 * 1024;
            }
            catch (SocketException)
            {
            }

            var stream = client.GetStream();
            await CastProtocol.WriteJsonAsync(stream, hello, token).ConfigureAwait(false);

            using var response = await CastProtocol.ReadJsonAsync(stream, token).ConfigureAwait(false);
            var type = CastProtocol.MessageType(response.RootElement);
            if (type == CastProtocol.AcceptType)
            {
                var sender = new CastSenderClient(client, stream)
                {
                    FrameVersion = CastProtocol.GetInt32(response.RootElement, "frameVersion") ?? 0,
                    Features = CastProtocol.GetString(response.RootElement, "features")
                };
                return sender;
            }

            var message = CastProtocol.GetString(response.RootElement, "message");
            throw new InvalidOperationException(
                type == CastProtocol.DeclineType
                    ? "Телевизор отклонил трансляцию." + (string.IsNullOrWhiteSpace(message) ? "" : " " + message)
                    : "Телевизор не подтвердил трансляцию.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task SendScreenFrameAsync(byte[] jpeg, CancellationToken token)
    {
        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (SupportsTypedFrames)
            {
                await CastProtocol.WriteTypedFrameAsync(
                    _stream, CastProtocol.FrameKindJpeg, jpeg, token).ConfigureAwait(false);
            }
            else
            {
                await CastProtocol.WriteFrameAsync(_stream, jpeg, token).ConfigureAwait(false);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Sends one PCM16 audio packet to a receiver that advertised screen-audio support.</summary>
    public async Task SendAudioFrameAsync(ReadOnlyMemory<byte> pcm, CancellationToken token)
    {
        if (!SupportsScreenAudio)
        {
            return;
        }

        if (pcm.Length == 0)
        {
            return;
        }

        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await CastProtocol.WriteTypedFrameAsync(
                _stream, CastProtocol.FrameKindAudioPcm16, pcm, token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task SendControlAsync(string type, string? message, CancellationToken token)
    {
        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await CastProtocol.WriteJsonAsync(
                _stream, new CastControlFrame { Type = type, Message = message }, token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<CastControlFrame?> ReadControlAsync(CancellationToken token)
    {
        var payload = await CastProtocol.ReadFrameAsync(_stream, CastProtocol.MaxJsonBytes, token).ConfigureAwait(false);
        if (payload is null)
        {
            return null;
        }

        return JsonSerializer.Deserialize<CastControlFrame>(payload, CastProtocol.Json);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _stream.Dispose();
        }
        catch
        {
        }

        _client.Dispose();
    }
}

public sealed record CastTargetInfo(string Id, string Name, string IpAddress, int CastPort);

/// <summary>Snapshot written by the Windows app and watched by the cast module.</summary>
public sealed class CastTargetsDocument
{
    public string SenderId { get; set; } = "";
    public string SenderName { get; set; } = "";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<CastTargetInfo> Targets { get; set; } = new();
}

public static class CastTargetsFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Write(string path, CastTargetsDocument document)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(document, Json), new UTF8Encoding(false));
        try
        {
            File.Move(temp, full, true);
        }
        catch (IOException)
        {
            // The module might be reading the file right now. Replace it on the next peers update.
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    public static CastTargetsDocument? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<CastTargetsDocument>(stream, Json);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Description of a file exposed over HTTP for the TV player.</summary>
public sealed record CastVideoSource(
    string FileName,
    string ContentType,
    long Length,
    Func<long, Task<Stream>> OpenAtAsync);

/// <summary>
/// Minimal HTTP/1.1 file server with Range support. It avoids HttpListener (which needs
/// a URL ACL on Windows) and works the same way on Android.
/// </summary>
public sealed class LocalVideoServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationTokenRegistration _lifetimeRegistration;
    private readonly CastVideoSource _source;
    private readonly string _tokenId;
    private readonly string _fileName;
    private Task? _acceptLoop;
    private bool _disposed;

    public string Url { get; }
    public int Port { get; }
    public string HostIp { get; }

    private LocalVideoServer(
        TcpListener listener,
        CastVideoSource source,
        string tokenId,
        string hostIp,
        CancellationToken lifetime)
    {
        _listener = listener;
        _source = source;
        _tokenId = tokenId;
        _fileName = string.IsNullOrWhiteSpace(source.FileName) ? "video" : source.FileName;
        _lifetimeRegistration = lifetime.Register(static state =>
        {
            try
            {
                ((LocalVideoServer)state!)._cts.Cancel();
            }
            catch
            {
            }
        }, this);
        HostIp = hostIp;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var encodedName = Uri.EscapeDataString(_fileName);
        Url = $"http://{hostIp}:{Port}/video/{tokenId}/{encodedName}";
    }

    public static Task<LocalVideoServer> StartAsync(CastVideoSource source, CancellationToken token = default)
    {
        if (source.Length <= 0)
        {
            throw new ArgumentException("Пустой видеофайл невозможно воспроизвести.", nameof(source));
        }

        var hostIp = NetworkInfo.GetPrimaryLocalIpv4();
        if (string.IsNullOrWhiteSpace(hostIp))
        {
            throw new InvalidOperationException("Не удалось определить адрес компьютера в локальной сети.");
        }

        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start(16);
        var tokenId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var server = new LocalVideoServer(listener, source, tokenId, hostIp, token);
        server._acceptLoop = Task.Run(() => server.AcceptLoopAsync(server._cts.Token));
        return Task.FromResult(server);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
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

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, token));
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                try
                {
                    client.SendBufferSize = 1024 * 1024;
                }
                catch (SocketException)
                {
                }

                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                var (method, path, range) = request.Value;
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteStatusAsync(stream, 405, "Method Not Allowed", token).ConfigureAwait(false);
                    return;
                }

                var prefix = "/video/" + _tokenId + "/";
                if (!path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    await WriteStatusAsync(stream, 404, "Not Found", token).ConfigureAwait(false);
                    return;
                }

                long start = 0;
                long end = _source.Length - 1;
                var partial = false;
                if (!string.IsNullOrWhiteSpace(range))
                {
                    if (!TryParseRange(range!, _source.Length, out start, out end))
                    {
                        await WriteStatusAsync(stream, 416, "Range Not Satisfiable", token, _source.Length)
                            .ConfigureAwait(false);
                        return;
                    }

                    partial = true;
                }

                var length = end - start + 1;
                var header = new StringBuilder();
                header.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                header.Append("Content-Type: ").Append(_source.ContentType).Append("\r\n");
                header.Append("Accept-Ranges: bytes\r\n");
                header.Append("Content-Length: ").Append(length).Append("\r\n");
                if (partial)
                {
                    header.Append("Content-Range: bytes ").Append(start).Append('-').Append(end)
                        .Append('/').Append(_source.Length).Append("\r\n");
                }

                header.Append("Connection: close\r\nCache-Control: no-store\r\n\r\n");
                var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
                await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
                if (method == "HEAD")
                {
                    return;
                }

                await using var sourceStream = await _source.OpenAtAsync(start).ConfigureAwait(false);
                var buffer = new byte[256 * 1024];
                var remaining = length;
                while (remaining > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length, remaining);
                    var read = await sourceStream.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    remaining -= read;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static async Task<(string Method, string Path, string? Range)?> ReadRequestAsync(
        Stream stream,
        CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(requestLine))
        {
            return null;
        }

        var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        string? range = null;
        var headerCount = 0;
        while (true)
        {
            var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line is null || line.Length == 0)
            {
                break;
            }

            if (++headerCount > 64)
            {
                return null;
            }

            if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
            {
                range = line["Range:".Length..].Trim();
            }
        }

        var path = parts[1];
        var query = path.IndexOf('?');
        if (query >= 0)
        {
            path = path[..query];
        }

        return (parts[0].ToUpperInvariant(), path, range);
    }

    private static bool TryParseRange(string header, long total, out long start, out long end)
    {
        start = 0;
        end = total - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = header["bytes=".Length..].Trim();
        if (value.Contains(','))
        {
            return false;
        }

        var dash = value.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var left = value[..dash].Trim();
        var right = value[(dash + 1)..].Trim();
        if (left.Length == 0)
        {
            // Suffix range: last N bytes.
            if (!long.TryParse(right, out var suffix) || suffix <= 0)
            {
                return false;
            }

            start = Math.Max(0, total - suffix);
            end = total - 1;
            return true;
        }

        if (!long.TryParse(left, out start) || start < 0 || start >= total)
        {
            return false;
        }

        if (right.Length == 0)
        {
            end = total - 1;
            return true;
        }

        if (!long.TryParse(right, out end) || end < start)
        {
            return false;
        }

        end = Math.Min(end, total - 1);
        return true;
    }

    private static async Task WriteStatusAsync(
        Stream stream,
        int code,
        string reason,
        CancellationToken token,
        long? totalLength = null)
    {
        var text = $"HTTP/1.1 {code} {reason}\r\nConnection: close\r\n";
        if (totalLength is not null)
        {
            text += $"Content-Range: bytes */{totalLength}\r\n";
        }

        text += "Content-Length: 0\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
        }

        _lifetimeRegistration.Dispose();
        _cts.Dispose();
    }
}
