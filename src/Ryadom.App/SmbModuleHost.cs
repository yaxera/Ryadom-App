using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace Ryadom.App;

/// <summary>
/// UI and reflection bridge for the optional SMB module. The actual share setup
/// lives in Ryadom.Smb.dll and is loaded only when the module is installed.
/// </summary>
internal static class SmbModuleHost
{
    public const string ShareName = "Ryadom";

    public static string DefaultShareFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), ShareName);

    public static string UncPath => $@"\\{Environment.MachineName}\{ShareName}";

    public static bool IsInstalled => SmbModuleService.IsInstalled;

    public static string GetShareFolder(string? configuredFolder) =>
        string.IsNullOrWhiteSpace(configuredFolder) ? DefaultShareFolder : configuredFolder;

    public static bool TryChooseFolder(Window owner, string? currentFolder, out string folder)
    {
        folder = "";
        var defaultFolder = DefaultShareFolder;
        var message = Loc.T(
            "Оставить стандартную папку для сетевой папки SMB?\n\n" +
            defaultFolder + "\n\n" +
            "«Да» — оставить стандартную\n" +
            "«Нет» — выбрать другую папку\n" +
            "«Отмена» — не включать сетевую папку");
        var choice = MessageBox.Show(
            owner,
            message,
            Loc.T("Сетевая папка SMB"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (choice == MessageBoxResult.Yes)
        {
            folder = defaultFolder;
            return true;
        }

        if (choice != MessageBoxResult.No)
        {
            return false;
        }

        var initial = !string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder)
            ? currentFolder
            : Directory.Exists(defaultFolder)
                ? defaultFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dialog = new OpenFolderDialog
        {
            Title = Loc.T("Выберите папку для сетевой папки SMB"),
            Multiselect = false,
            InitialDirectory = initial
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }

        folder = dialog.FolderName;
        return true;
    }

    public static void SetEnabled(bool enabled, string? folder = null)
    {
        if (!IsInstalled)
        {
            throw new InvalidOperationException(
                "Модуль сетевой папки SMB не установлен. Установите его в меню «Модули».");
        }

        try
        {
            var assembly = Assembly.LoadFrom(SmbModuleService.InstalledDllPath);
            var type = assembly.GetType("Ryadom.Smb.SmbModule", throwOnError: false);
            var method = type?.GetMethod("SetEnabled", BindingFlags.Public | BindingFlags.Static);
            if (method is null)
            {
                throw new InvalidOperationException(
                    "Модуль сетевой папки SMB повреждён. Переустановите его в меню «Модули».");
            }

            method.Invoke(null, new object?[] { enabled, GetShareFolder(folder) });
        }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException(ex.InnerException?.Message ?? ex.Message, ex.InnerException);
        }
    }
}
