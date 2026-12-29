using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Ryadom.Smb;

/// <summary>
/// Publishes a folder through the built-in Windows SMB server. Loaded on demand by
/// the main Ryadom app, so the SMB feature is an optional Windows module.
/// </summary>
public static class SmbModule
{
    public const string ShareName = "Ryadom";

    public static string DefaultShareFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), ShareName);

    public static string UncPath => $@"\\{Environment.MachineName}\{ShareName}";

    public static void SetEnabled(bool enabled, string? folder = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Сетевая папка SMB доступна только на Windows.");
        }

        var shareFolder = string.IsNullOrWhiteSpace(folder) ? DefaultShareFolder : folder;
        if (enabled)
        {
            Directory.CreateDirectory(shareFolder);
        }

        var escapedPath = shareFolder.Replace("'", "''");
        var script = enabled
            ? "$ErrorActionPreference='Stop'; " +
              "$sid=[System.Security.Principal.SecurityIdentifier]::new('S-1-1-0'); " +
              "$name=$sid.Translate([System.Security.Principal.NTAccount]).Value; " +
              $"if (Get-SmbShare -Name '{ShareName}' -ErrorAction SilentlyContinue) {{ Remove-SmbShare -Name '{ShareName}' -Force }}; " +
              $"New-SmbShare -Name '{ShareName}' -Path '{escapedPath}' -FullAccess $name | Out-Null; " +
              "if (-not (Get-NetFirewallRule -DisplayName 'Ryadom SMB' -ErrorAction SilentlyContinue)) { " +
              "New-NetFirewallRule -DisplayName 'Ryadom SMB' -Direction Inbound -Protocol TCP -LocalPort 445 -Action Allow -Profile Private | Out-Null }"
            : "$ErrorActionPreference='SilentlyContinue'; " +
              $"Remove-SmbShare -Name '{ShareName}' -Force | Out-Null; " +
              "Remove-NetFirewallRule -DisplayName 'Ryadom SMB' -ErrorAction SilentlyContinue | Out-Null";

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("Создание сетевой папки отменено пользователем.", ex);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Не удалось запустить настройку сетевой папки: " + ex.Message, ex);
        }

        if (process is null)
        {
            throw new InvalidOperationException("Не удалось запустить настройку сетевой папки.");
        }

        using (process)
        {
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "Не удалось изменить сетевую папку SMB. Проверьте права администратора и службу «Сервер».");
            }
        }
    }
}
