using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace Ryadom.App;

/// <summary>
/// Optional "Cast to TV" module: a small WPF DLL downloaded and loaded on demand.
/// The main application stays fully functional without it.
/// </summary>
internal static class CastModuleService
{
    private const string ModuleId = "cast";
    private const string DllName = "Ryadom.Cast.dll";
    private const string PackageName = "Ryadom-Cast.zip";
    private const string EnvironmentVariable = "RYADOM_CAST_MODULE_URL";

    public const string DefaultDownloadUrl =
        "https://github.com/yaxera/Ryadom-App/releases/latest/download/Ryadom-Cast.zip";

    private static readonly object ProbeGate = new();
    private static readonly HashSet<string> ProbeDirectories = new(StringComparer.OrdinalIgnoreCase);

    static CastModuleService()
    {
        AssemblyLoadContext.Default.Resolving += ResolveDependency;
    }

    public static string InstallDirectory => OptionalModuleService.InstallDirectory(ModuleId);

    public static string InstalledDllPath => OptionalModuleService.InstalledDllPath(ModuleId, DllName);

    public static bool IsInstalled => OptionalModuleService.IsInstalled(ModuleId, DllName);

    public static string TargetsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ryadom",
        "cast-targets.json");

    public static string LocalPackagePath => OptionalModuleService.LocalPackagePath(PackageName);

    public static string DownloadUrl => OptionalModuleService.DownloadUrl(PackageName, EnvironmentVariable);

    public static Task DownloadAndInstallAsync(
        IProgress<double>? progress = null,
        CancellationToken token = default) =>
        OptionalModuleService.DownloadAndInstallAsync(
            ModuleId, DllName, PackageName, EnvironmentVariable, progress, token);

    public static Task InstallFromFileAsync(string zipPath, CancellationToken token = default) =>
        OptionalModuleService.InstallFromFileAsync(zipPath, ModuleId, DllName, token);

    public static Assembly LoadInstalledAssembly()
    {
        var dllPath = InstalledDllPath;
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException("Модуль трансляции не установлен.", dllPath);
        }

        var directory = Path.GetDirectoryName(dllPath)!;
        lock (ProbeGate)
        {
            ProbeDirectories.Add(directory);
        }

        return Assembly.LoadFrom(dllPath);
    }

    private static Assembly? ResolveDependency(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrWhiteSpace(name.Name))
        {
            return null;
        }

        string[] directories;
        lock (ProbeGate)
        {
            directories = ProbeDirectories.ToArray();
        }

        foreach (var directory in directories)
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                return context.LoadFromAssemblyPath(candidate);
            }
        }

        return null;
    }

    public static void Uninstall() => OptionalModuleService.Uninstall(ModuleId);
}
