namespace Ryadom.App;

/// <summary>Optional Windows module that publishes the SMB network folder.</summary>
internal static class SmbModuleService
{
    private const string ModuleId = "smb";
    private const string DllName = "Ryadom.Smb.dll";
    private const string PackageName = "Ryadom-Smb.zip";
    private const string EnvironmentVariable = "RYADOM_SMB_MODULE_URL";

    public static string InstallDirectory => OptionalModuleService.InstallDirectory(ModuleId);

    public static string InstalledDllPath => OptionalModuleService.InstalledDllPath(ModuleId, DllName);

    public static bool IsInstalled => OptionalModuleService.IsInstalled(ModuleId, DllName);

    public static string LocalPackagePath => OptionalModuleService.LocalPackagePath(PackageName);

    public static Task DownloadAndInstallAsync(
        IProgress<double>? progress = null,
        CancellationToken token = default) =>
        OptionalModuleService.DownloadAndInstallAsync(
            ModuleId, DllName, PackageName, EnvironmentVariable, progress, token);

    public static Task InstallFromFileAsync(string zipPath, CancellationToken token = default) =>
        OptionalModuleService.InstallFromFileAsync(zipPath, ModuleId, DllName, token);

    public static void Uninstall() => OptionalModuleService.Uninstall(ModuleId);
}
