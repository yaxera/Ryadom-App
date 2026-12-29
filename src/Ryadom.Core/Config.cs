using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ryadom.Core;

public sealed class AppConfig
{
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;
    public string DeviceId { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ReceiveFolder { get; set; } = "";
    public int TcpPort { get; set; } = 47821;
    public int UdpPort { get; set; } = 47820;
    public int PhoneServerPort { get; set; } = 47830;
    public int UpdateCheckIntervalMinutes { get; set; } = 360;
    public bool IncludeBetaUpdates { get; set; }
    public List<TrustedDevice> TrustedDevices { get; set; } = new();
    public UpdateInstallMode UpdateMode { get; set; } = UpdateInstallMode.Manual;
    public bool AlwaysMinimizeToTray { get; set; }
    public bool PlayNotificationSounds { get; set; } = true;
    public AppLanguage Language { get; set; } = AppLanguage.English;
    public bool LanguageChosen { get; set; }
    public string LastSeenVersion { get; set; } = "";
    public bool ClipboardSyncEnabled { get; set; }
    public bool BroadcastEnabled { get; set; }
    /// <summary>Android sender: show the "Cast to TV" feature. Off by default.</summary>
    public bool TvCastEnabled { get; set; }
    /// <summary>Windows: the downloaded cast module is enabled and its button is shown.</summary>
    public bool CastModuleEnabled { get; set; } = true;
    public bool SmbEnabled { get; set; }
    public string SmbFolder { get; set; } = "";
    public bool AllowDiscovery { get; set; } = true;
    public bool OnboardingCompleted { get; set; }
    public List<TransferHistoryEntry> TransferHistory { get; set; } = new();
}

public sealed class CoordinatorOptions
{
    public int? TcpPortOverride { get; init; }
    public int? UdpPortOverride { get; init; }
    /// <summary>TCP port of the cast receiver hosted by this device (TV), 0 if none.</summary>
    public int CastPort { get; init; }
    public IReadOnlyList<IPEndPoint> ExtraDiscoveryTargets { get; init; } = Array.Empty<IPEndPoint>();
    public bool EnableSubnetProbes { get; init; }
    public TimeSpan AnnounceInterval { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan PeerTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan ConsentTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public string AppVersion { get; init; } = "";
    public string DeviceType { get; init; } = "";
}

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string ConfigDirectory { get; }
    public string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public ConfigStore(string configDirectory)
    {
        ConfigDirectory = Path.GetFullPath(configDirectory);
    }

    public AppConfig LoadOrCreate()
    {
        Directory.CreateDirectory(ConfigDirectory);
        var hadConfig = File.Exists(ConfigPath);
        AppConfig? config = null;

        if (File.Exists(ConfigPath))
        {
            try
            {
                config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath, Encoding.UTF8), JsonOptions);
            }
            catch (JsonException)
            {
                ArchiveCorruptConfig();
            }
        }

        config ??= new AppConfig();
        var changed = false;

        if (config.Version < AppConfig.CurrentVersion)
        {
            // Existing profiles were already configured by the user; only brand-new
            // profiles should see the first-run wizard.
            if (hadConfig)
            {
                config.OnboardingCompleted = true;
            }

            config.Version = AppConfig.CurrentVersion;
            changed = true;
        }

        if (!IdentityCrypto.IsValidIdentity(config.DeviceId, config.PrivateKey))
        {
            var identity = IdentityCrypto.Create();
            config.DeviceId = identity.DeviceId;
            config.PrivateKey = identity.PrivateKey;
            changed = true;
            // A new identity must not inherit trust decisions made for the lost one.
            config.TrustedDevices = new List<TrustedDevice>();
        }

        var originalName = config.DisplayName;
        config.DisplayName = SanitizeDisplayName(originalName, Environment.MachineName);
        if (config.DisplayName.Length == 0)
        {
            config.DisplayName = "Компьютер";
        }

        if (!string.Equals(config.DisplayName, originalName, StringComparison.Ordinal))
        {
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(config.ReceiveFolder))
        {
            config.ReceiveFolder = GetDefaultReceiveFolder();
            changed = true;
        }
        else if (TryMigrateLegacyReceiveFolder(config.ReceiveFolder, out var migratedFolder))
        {
            config.ReceiveFolder = migratedFolder;
            changed = true;
        }

        if (config.TcpPort is < 1024 or > 65535)
        {
            config.TcpPort = 47821;
            changed = true;
        }

        if (config.UdpPort is < 1024 or > 65535)
        {
            config.UdpPort = 47820;
            changed = true;
        }

        if (config.PhoneServerPort is < 1024 or > 65535 || config.PhoneServerPort == config.TcpPort)
        {
            config.PhoneServerPort = config.TcpPort == 47830 ? 47831 : 47830;
            changed = true;
        }

        if (config.UpdateCheckIntervalMinutes is < 1 or > 10080)
        {
            config.UpdateCheckIntervalMinutes = 360;
            changed = true;
        }

        config.TrustedDevices ??= new List<TrustedDevice>();
        config.TrustedDevices = config.TrustedDevices
            .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId))
            .GroupBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        config.TransferHistory ??= new List<TransferHistoryEntry>();
        config.TransferHistory = config.TransferHistory
            .Where(h => !string.IsNullOrWhiteSpace(h.Id))
            .GroupBy(h => h.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(h => h.UpdatedAtUtc).First())
            .OrderByDescending(h => h.UpdatedAtUtc)
            .Take(100)
            .ToList();
        foreach (var entry in config.TransferHistory)
        {
            entry.Files ??= new List<TransferFile>();
            entry.LocalFilePaths ??= new List<string>();
        }

        if (!Enum.IsDefined(typeof(UpdateInstallMode), config.UpdateMode))
        {
            config.UpdateMode = UpdateInstallMode.Manual;
            changed = true;
        }

        if (!Enum.IsDefined(typeof(AppLanguage), config.Language))
        {
            config.Language = AppLanguage.English;
            changed = true;
        }

        if (changed || !File.Exists(ConfigPath))
        {
            Save(config);
        }

        return config;
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var tempPath = ConfigPath + ".tmp";
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, ConfigPath, true);
    }

    private void ArchiveCorruptConfig()
    {
        try
        {
            var backup = Path.Combine(ConfigDirectory, $"config.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Move(ConfigPath, backup, true);
        }
        catch
        {
            // If the broken file can't be moved, a fresh config will replace it on save.
        }
    }

    public static string SanitizeDisplayName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            value = fallback;
        }

        var builder = new StringBuilder();
        foreach (var ch in value.Trim())
        {
            if (!char.IsControl(ch))
            {
                builder.Append(ch);
            }
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > 40)
        {
            cleaned = cleaned[..40].TrimEnd();
        }

        return cleaned;
    }

    public static string GetDefaultReceiveFolder()
    {
        if (OperatingSystem.IsAndroid())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Ryadom");
        }

        string downloads;
        try
        {
            downloads = KnownFolders.GetDownloads();
        }
        catch
        {
            downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        if (string.IsNullOrWhiteSpace(downloads))
        {
            downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Path.Combine(downloads, "Ryadom");
    }

    /// <summary>
    /// The app used to create its default receive folder with the Cyrillic name.
    /// Move that folder once so every path created by the app uses Latin letters.
    /// </summary>
    private static bool TryMigrateLegacyReceiveFolder(string currentFolder, out string migratedFolder)
    {
        migratedFolder = currentFolder;
        if (OperatingSystem.IsAndroid())
        {
            return false;
        }

        try
        {
            var defaultFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(GetDefaultReceiveFolder()));
            var downloads = Path.GetDirectoryName(defaultFolder) ?? "";
            var legacyFolder = Path.Combine(downloads, "Рядом");
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentFolder));
            if (!string.Equals(current, legacyFolder, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (Directory.Exists(legacyFolder) && !Directory.Exists(defaultFolder))
            {
                try
                {
                    Directory.Move(legacyFolder, defaultFolder);
                }
                catch
                {
                    // If the folder is in use, keep using it and try again on the next launch.
                    return false;
                }
            }

            migratedFolder = defaultFolder;
            return true;
        }
        catch
        {
            return false;
        }
    }
}

internal static class KnownFolders
{
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    public static string GetDownloads()
    {
        var result = SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out var pointer);
        try
        {
            if (result != 0 || pointer == IntPtr.Zero)
            {
                throw new InvalidOperationException("Не удалось определить папку загрузок.");
            }

            return Marshal.PtrToStringUni(pointer) ?? "";
        }
        finally
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }
    }
}
