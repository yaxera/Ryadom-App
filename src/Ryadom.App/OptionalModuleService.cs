using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace Ryadom.App;

/// <summary>
/// Shared download/install storage for optional Windows modules. Each module is a
/// single DLL packed into a ZIP; the main app loads it from its own folder on demand.
/// </summary>
internal static class OptionalModuleService
{
    public static string ModulesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ryadom",
        "modules");

    public static string InstallDirectory(string moduleId) => Path.Combine(ModulesRoot, moduleId);

    public static string InstalledDllPath(string moduleId, string dllName) =>
        Path.Combine(InstallDirectory(moduleId), dllName);

    public static bool IsInstalled(string moduleId, string dllName) =>
        File.Exists(InstalledDllPath(moduleId, dllName));

    public static string LocalPackagePath(string packageName) =>
        Path.Combine(AppContext.BaseDirectory, packageName);

    public static string DownloadUrl(string packageName, string environmentVariable)
    {
        var overrideUrl = Environment.GetEnvironmentVariable(environmentVariable);
        return string.IsNullOrWhiteSpace(overrideUrl)
            ? $"https://github.com/yaxera/Ryadom-App/releases/latest/download/{packageName}"
            : overrideUrl.Trim();
    }

    public static async Task DownloadAndInstallAsync(
        string moduleId,
        string dllName,
        string packageName,
        string environmentVariable,
        IProgress<double>? progress = null,
        CancellationToken token = default)
    {
        var localPackage = LocalPackagePath(packageName);
        if (File.Exists(localPackage))
        {
            progress?.Report(1);
            await InstallFromFileAsync(localPackage, moduleId, dllName, token).ConfigureAwait(false);
            return;
        }

        var url = DownloadUrl(packageName, environmentVariable);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
        using var response = await http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Сервер вернул {(int)response.StatusCode}. Проверьте, что в релизе GitHub есть файл {packageName}.");
        }

        var total = response.Content.Headers.ContentLength ?? -1;
        var temp = Path.Combine(Path.GetTempPath(), "Ryadom-Module-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    received += read;
                    if (total > 0)
                    {
                        progress?.Report(Math.Clamp((double)received / total, 0, 1));
                    }
                }

                await output.FlushAsync(token).ConfigureAwait(false);
            }

            progress?.Report(1);
            await InstallFromFileAsync(temp, moduleId, dllName, token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch
            {
            }
        }
    }

    public static Task InstallFromFileAsync(
        string zipPath,
        string moduleId,
        string dllName,
        CancellationToken token = default) =>
        Task.Run(() => InstallFromZip(zipPath, moduleId, dllName, token), token);

    private static void InstallFromZip(string zipPath, string moduleId, string dllName, CancellationToken token)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("Архив модуля не найден.", zipPath);
        }

        var staging = Path.Combine(Path.GetTempPath(), "Ryadom-Module-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Архив модуля содержит недопустимый путь.");
                    }

                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                        entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(destination);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, true);
                }
            }

            var dll = Directory.GetFiles(staging, dllName, SearchOption.AllDirectories).FirstOrDefault();
            if (dll is null)
            {
                throw new InvalidDataException($"В архиве модуля нет файла {dllName}.");
            }

            var installDirectory = InstallDirectory(moduleId);
            Directory.CreateDirectory(installDirectory);
            foreach (var file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(staging, file);
                var destination = Path.Combine(installDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, true);
            }
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                "Не удалось установить модуль. Закройте окно модуля и повторите попытку.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException(
                "Не удалось установить модуль. Закройте окно модуля и повторите попытку.", ex);
        }
        finally
        {
            try
            {
                Directory.Delete(staging, true);
            }
            catch
            {
            }
        }
    }

    public static void Uninstall(string moduleId)
    {
        try
        {
            var directory = InstallDirectory(moduleId);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                "Не удалось удалить модуль. Закройте окно модуля и повторите попытку.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException(
                "Не удалось удалить модуль. Закройте окно модуля и повторите попытку.", ex);
        }
    }
}
