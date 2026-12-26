using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Ryadom.Core;

namespace Ryadom.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private TransferCoordinator? _coordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var options = StartupOptions.Parse(e.Args);
            var profile = options.ProfileDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Ryadom");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToLowerInvariant())))[..20];
            _instanceMutex = new Mutex(true, $"Local\\Ryadom-{hash}", out var isNewInstance);
            if (!isNewInstance)
            {
                MessageBox.Show(
                    "«Рядом» уже запущен на этом компьютере. Откройте его окно на панели задач.",
                    "Рядом",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            _coordinator = new TransferCoordinator(new ConfigStore(profile), options.ToCoordinatorOptions());
            _coordinator.Start();
            var window = new MainWindow(_coordinator);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Не удалось запустить «Рядом».\n\n" + ex.Message,
                "Рядом",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
