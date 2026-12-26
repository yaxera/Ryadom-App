using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ryadom.Core;

public sealed record UpdateAssetInfo(string Name, string DownloadUrl, long Size, string? Digest);

public sealed record UpdateRelease(
    Version Version,
    string TagName,
    string Title,
    string HtmlUrl,
    string Body,
    IReadOnlyList<UpdateAssetInfo> Assets)
{
    public string DisplayVersion => UpdateService.FormatVersion(Version);

    public UpdateAssetInfo? FindAsset(string name) =>
        Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double Percent
    {
        get
        {
            if (TotalBytes is not > 0)
            {
                return 0;
            }

            return Math.Round(Math.Clamp((double)BytesReceived / TotalBytes.Value * 100, 0, 100), 1);
        }
    }
}

public sealed class UpdateCheckException : Exception
{
    public UpdateCheckException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class UpdateService
{
    public const string DefaultOwner = "yaxera";
    public const string DefaultRepository = "Ryadom-App";
    public const long MaxUpdateBytes = 512L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Version _currentVersion;
    private readonly Uri _apiBaseUri;
    private readonly string _owner;
    private readonly string _repository;
    private readonly string _userAgent;

    public UpdateService(
        HttpClient httpClient,
        Version currentVersion,
        Uri? apiBaseUri = null,
        string owner = DefaultOwner,
        string repository = DefaultRepository)
    {
        _http = httpClient;
        _currentVersion = NormalizeVersion(currentVersion);
        _apiBaseUri = EnsureTrailingSlash(apiBaseUri ?? new Uri("https://api.github.com/"));
        _owner = owner;
        _repository = repository;
        _userAgent = $"Ryadom-App/{FormatVersion(_currentVersion)}";
    }

    /// <summary>
    /// Checks the releases list (including pre-release/beta builds) and returns the
    /// highest version newer than the current one. Used only when the user opted in
    /// to beta updates; the normal stable channel keeps using releases/latest.
    /// </summary>
    public async Task<UpdateRelease?> CheckLatestIncludingPrereleasesAsync(CancellationToken token = default)
    {
        try
        {
            var endpoint = new Uri(
                _apiBaseUri,
                $"repos/{_owner}/{_repository}/releases?per_page=100");
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddCommonHeaders(request);

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new UpdateCheckException(
                    "Релизы не найдены: репозиторий обновлений недоступен или в нём ещё нет опубликованных версий.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                if (code is 403 or 429)
                {
                    throw new UpdateCheckException("GitHub временно ограничил проверку обновлений. Попробуйте позже.");
                }

                throw new UpdateCheckException($"GitHub вернул ошибку {code} при проверке обновлений.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new UpdateCheckException("GitHub вернул ответ неизвестного формата.");
            }

            UpdateRelease? best = null;
            foreach (var root in document.RootElement.EnumerateArray())
            {
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
                var version = ParseVersion(tag);
                if (version is null || CompareVersions(version, _currentVersion) <= 0)
                {
                    continue;
                }

                var title = root.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString() ?? $"Рядом {version}"
                    : $"Рядом {version}";
                var htmlUrl = root.TryGetProperty("html_url", out var htmlElement)
                    ? htmlElement.GetString() ?? ""
                    : "";
                var body = root.TryGetProperty("body", out var bodyElement)
                    ? bodyElement.GetString() ?? ""
                    : "";
                var assets = new List<UpdateAssetInfo>();
                if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var assetElement in assetsElement.EnumerateArray())
                    {
                        var assetName = assetElement.TryGetProperty("name", out var an) ? an.GetString() : null;
                        var downloadUrl = assetElement.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                        if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                        {
                            continue;
                        }

                        var size = assetElement.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var parsedSize)
                            ? parsedSize
                            : 0;
                        var digest = assetElement.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
                        assets.Add(new UpdateAssetInfo(assetName, downloadUrl, size, digest));
                    }
                }

                var candidate = new UpdateRelease(version, tag ?? $"v{version}", title, htmlUrl, body, assets);
                if (best is null || CompareVersions(candidate.Version, best.Version) > 0)
                {
                    best = candidate;
                }
            }

            return best;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new UpdateCheckException("GitHub не ответил вовремя. Попробуйте проверить обновления позже.", ex);
        }
        catch (UpdateCheckException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            throw new UpdateCheckException(
                "Не удалось связаться с GitHub. Проверьте подключение к интернету и попробуйте ещё раз.",
                ex);
        }
    }

    public Version CurrentVersion => _currentVersion;

    /// <summary>Returns the latest release only when it is newer than the running version.</summary>
    public async Task<UpdateRelease?> CheckLatestAsync(CancellationToken token = default)
    {
        try
        {
            var endpoint = new Uri(
                _apiBaseUri,
                $"repos/{_owner}/{_repository}/releases/latest");
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddCommonHeaders(request);

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new UpdateCheckException(
                    "Релизы не найдены: репозиторий обновлений недоступен или в нём ещё нет опубликованных версий.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                if (code is 403 or 429)
                {
                    throw new UpdateCheckException("GitHub временно ограничил проверку обновлений. Попробуйте позже.");
                }

                throw new UpdateCheckException($"GitHub вернул ошибку {code} при проверке обновлений.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new UpdateCheckException("GitHub вернул ответ неизвестного формата.");
            }

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            var version = ParseVersion(tag);
            if (version is null)
            {
                throw new UpdateCheckException("В последнем релизе указан некорректный номер версии.");
            }

            if (CompareVersions(version, _currentVersion) <= 0)
            {
                return null;
            }

            var title = root.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? $"Рядом {version}"
                : $"Рядом {version}";
            var htmlUrl = root.TryGetProperty("html_url", out var htmlElement)
                ? htmlElement.GetString() ?? ""
                : "";
            var body = root.TryGetProperty("body", out var bodyElement)
                ? bodyElement.GetString() ?? ""
                : "";
            var assets = new List<UpdateAssetInfo>();
            if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var assetElement in assetsElement.EnumerateArray())
                {
                    var assetName = assetElement.TryGetProperty("name", out var an) ? an.GetString() : null;
                    var downloadUrl = assetElement.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        continue;
                    }

                    var size = assetElement.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var parsedSize)
                        ? parsedSize
                        : 0;
                    var digest = assetElement.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
                    assets.Add(new UpdateAssetInfo(assetName, downloadUrl, size, digest));
                }
            }

            return new UpdateRelease(version, tag ?? $"v{version}", title, htmlUrl, body, assets);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new UpdateCheckException("GitHub не ответил вовремя. Попробуйте проверить обновления позже.", ex);
        }
        catch (UpdateCheckException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            throw new UpdateCheckException(
                "Не удалось связаться с GitHub. Проверьте подключение к интернету и попробуйте ещё раз.",
                ex);
        }
    }

    /// <summary>
    /// Downloads Ryadom.exe, verifies its SHA-256 and returns the path of the verified executable.
    /// </summary>
    public async Task<string> DownloadVerifiedExecutableAsync(
        UpdateRelease release,
        string destinationDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken token = default)
    {
        var asset = release.FindAsset("Ryadom.exe")
            ?? throw new InvalidOperationException("В релизе нет файла Ryadom.exe, автоматическое обновление невозможно.");
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var assetUri))
        {
            throw new InvalidOperationException("В релизе указана некорректная ссылка на Ryadom.exe.");
        }

        Directory.CreateDirectory(destinationDirectory);
        var finalPath = Path.Combine(destinationDirectory, $"Ryadom-{release.DisplayVersion}.exe");
        var tempPath = finalPath + ".download";
        string? expectedHash;
        try
        {
            expectedHash = ExtractSha256(asset.Digest) ?? await FetchChecksumAsync(release, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(expectedHash))
            {
                throw new InvalidOperationException(
                    "В релизе не найден SHA-256 для Ryadom.exe. Автоматическое обновление отменено.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, assetUri);
            AddCommonHeaders(request);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateCheckException(
                    $"Не удалось скачать обновление: GitHub вернул ошибку {(int)response.StatusCode}.");
            }

            var totalBytes = response.Content.Headers.ContentLength is > 0
                ? response.Content.Headers.ContentLength
                : asset.Size > 0 ? asset.Size : (long?)null;
            if (totalBytes is > MaxUpdateBytes || asset.Size > MaxUpdateBytes)
            {
                throw new InvalidOperationException("Файл обновления слишком большой.");
            }

            long received = 0;
            string actualHash;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            var lastReport = DateTime.UtcNow;
            progress?.Report(new UpdateDownloadProgress(0, totalBytes));
            await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var destination = new FileStream(
                             tempPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             128 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    received += read;
                    if (received > MaxUpdateBytes || (asset.Size > 0 && received > asset.Size))
                    {
                        throw new InvalidDataException(
                            "Размер загруженного обновления не совпадает с заявленным в релизе.");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);
                    var now = DateTime.UtcNow;
                    if ((now - lastReport).TotalMilliseconds >= 100)
                    {
                        progress?.Report(new UpdateDownloadProgress(received, totalBytes));
                        lastReport = now;
                    }
                }

                await destination.FlushAsync(token).ConfigureAwait(false);
            }

            if (asset.Size > 0 && received != asset.Size)
            {
                throw new InvalidDataException("Размер загруженного обновления не совпадает с заявленным в релизе.");
            }

            actualHash = Convert.ToHexString(hasher.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(actualHash),
                    Encoding.ASCII.GetBytes(expectedHash.ToUpperInvariant())))
            {
                throw new InvalidDataException(
                    "Контрольная сумма загруженного обновления не совпала. Файл не будет установлен.");
            }

            progress?.Report(new UpdateDownloadProgress(received, totalBytes ?? received));
            File.Move(tempPath, finalPath, true);
            return finalPath;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (TaskCanceledException ex)
        {
            TryDeleteFile(tempPath);
            throw new UpdateCheckException("Загрузка обновления заняла слишком много времени. Попробуйте ещё раз.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
        {
            TryDeleteFile(tempPath);
            if (ex is InvalidDataException)
            {
                throw;
            }

            throw new UpdateCheckException(
                "Не удалось скачать обновление. Проверьте подключение к интернету и попробуйте ещё раз.",
                ex);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private async Task<string?> FetchChecksumAsync(UpdateRelease release, CancellationToken token)
    {
        var sumsAsset = release.FindAsset("SHA256SUMS.txt");
        if (sumsAsset is null || !Uri.TryCreate(sumsAsset.DownloadUrl, UriKind.Absolute, out var sumsUri))
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, sumsUri);
        AddCommonHeaders(request);
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Не удалось получить контрольные суммы обновления.");
        }

        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (text.Length > 200_000)
        {
            throw new InvalidDataException("Файл контрольных сумм имеет неожиданно большой размер.");
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 66)
            {
                continue;
            }

            var hash = line[..64];
            if (!IsHexSha256(hash))
            {
                continue;
            }

            var fileName = line[64..].TrimStart();
            if (fileName.StartsWith('*'))
            {
                fileName = fileName[1..];
            }

            if (string.Equals(fileName, "Ryadom.exe", StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    private void AddCommonHeaders(HttpRequestMessage request)
    {
        request.Headers.UserAgent.ParseAdd(_userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
    }

    private static string? ExtractSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        var value = digest.Trim();
        if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[7..];
        }

        return IsHexSha256(value) ? value.ToLowerInvariant() : null;
    }

    private static bool IsHexSha256(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var text = tag.Trim().TrimStart('v', 'V');
        var suffix = text.IndexOfAny(new[] { '-', '+' });
        if (suffix >= 0)
        {
            text = text[..suffix];
        }

        if (!Version.TryParse(text, out var parsed))
        {
            return null;
        }

        return new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
    }

    public static Version NormalizeVersion(Version version) =>
        new(Math.Max(version.Major, 0), Math.Max(version.Minor, 0), Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    public static int CompareVersions(Version left, Version right) =>
        NormalizeVersion(left).CompareTo(NormalizeVersion(right));

    /// <summary>
    /// Stable releases use two components (1.6); beta releases use three or four
    /// components (1.6.1, 1.5.8.2). Build == 0 and Revision == 0 means a stable release.
    /// </summary>
    public static string FormatVersion(Version version)
    {
        var normalized = NormalizeVersion(version);
        if (normalized.Revision > 0)
        {
            return normalized.ToString(4);
        }

        return normalized.Build > 0 ? normalized.ToString(3) : normalized.ToString(2);
    }

    private static Uri EnsureTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/");

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}

public static class UpdateInstaller
{
    public static bool CanWriteToDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".ryadom-write-test-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe))
            {
            }

            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Copies the verified executable next to the target and atomically replaces it.
    /// The caller must ensure the target process has already exited.
    /// </summary>
    public static void ReplaceExecutable(string downloadedExe, string targetExe)
    {
        var target = Path.GetFullPath(targetExe);
        var targetDirectory = Path.GetDirectoryName(target)
            ?? throw new IOException("Не удалось определить папку приложения.");
        var staging = Path.Combine(
            targetDirectory,
            $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.new");
        File.Copy(downloadedExe, staging, true);
        try
        {
            Exception? lastError = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                try
                {
                    File.Move(staging, target, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastError = ex;
                    Thread.Sleep(200);
                }
            }

            throw new IOException("Не удалось заменить файл приложения: он занят или защищён от записи.", lastError);
        }
        finally
        {
            try
            {
                if (File.Exists(staging))
                {
                    File.Delete(staging);
                }
            }
            catch
            {
            }
        }
    }
}
