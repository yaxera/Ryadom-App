using System.Diagnostics;
using Ryadom.Core;

namespace Ryadom.App;

/// <summary>
/// Hidden command-line mode: a temporary copy of Ryadom.exe waits for the old process,
/// replaces the executable and starts the updated app.
/// </summary>
internal static class UpdateApplier
{
    public const string ArgumentName = "--apply-update";

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        var index = Array.FindIndex(args, a => string.Equals(a, ArgumentName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        if (args.Length < index + 4 ||
            !int.TryParse(args[index + 3], out var parentPid) ||
            parentPid <= 0)
        {
            exitCode = 2;
            return true;
        }

        var targetExe = Path.GetFullPath(args[index + 1]);
        var downloadedExe = Path.GetFullPath(args[index + 2]);
        try
        {
            if (!File.Exists(downloadedExe))
            {
                throw new FileNotFoundException("Скачанный файл обновления не найден.", downloadedExe);
            }

            try
            {
                using var parent = Process.GetProcessById(parentPid);
                if (!parent.WaitForExit(30_000))
                {
                    throw new TimeoutException("Старый экземпляр приложения не завершился за 30 секунд.");
                }
            }
            catch (ArgumentException)
            {
                // The old process has already exited before the updater got here.
            }

            UpdateInstaller.ReplaceExecutable(downloadedExe, targetExe);
            var startInfo = new ProcessStartInfo
            {
                FileName = targetExe,
                WorkingDirectory = Path.GetDirectoryName(targetExe) ?? Environment.CurrentDirectory,
                UseShellExecute = true
            };
            Process.Start(startInfo);
            try
            {
                File.Delete(downloadedExe);
            }
            catch
            {
            }

            exitCode = 0;
        }
        catch (Exception ex)
        {
            TryLog(downloadedExe, ex);
            exitCode = 3;
        }

        return true;
    }

    private static void TryLog(string nearFile, Exception exception)
    {
        try
        {
            var directory = Path.GetDirectoryName(nearFile);
            if (!string.IsNullOrEmpty(directory))
            {
                File.AppendAllText(
                    Path.Combine(directory, "update-error.log"),
                    $"[{DateTimeOffset.Now:O}] {exception}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }
}
