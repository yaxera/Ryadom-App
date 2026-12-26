using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Ryadom.Core;

namespace Ryadom.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private TransferCoordinator? _coordinator;
    private UpdateManager? _updateManager;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private Thread? _showThread;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (UpdateApplier.TryRun(e.Args, out var updateExitCode))
        {
            Shutdown(updateExitCode);
            return;
        }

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
                if (!SignalExistingInstance(hash))
                {
                    MessageBox.Show(
                        "«Рядом» уже запущен на этом компьютере. Откройте его окно через значок в трее.",
                        "Рядом",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                Shutdown(0);
                return;
            }

            _coordinator = new TransferCoordinator(new ConfigStore(profile), options.ToCoordinatorOptions());
            _coordinator.Start();
            _updateManager = new UpdateManager(_coordinator, profile);
            var window = new MainWindow(_coordinator, _updateManager);
            MainWindow = window;
            window.Show();
            _updateManager.Start();
            StartShowRequestListener(hash);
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
        try
        {
            _exitEvent?.Set();
            _showThread?.Join(500);
        }
        catch
        {
        }

        _showEvent?.Dispose();
        _exitEvent?.Dispose();
        _updateManager?.Dispose();
        _coordinator?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static string ShowEventName(string profileHash) => $"Local\\Ryadom-show-{profileHash}";
    private static string ExitEventName(string profileHash) => $"Local\\Ryadom-exit-{profileHash}";

    private static bool SignalExistingInstance(string profileHash)
    {
        for (var attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                using var handle = EventWaitHandle.OpenExisting(ShowEventName(profileHash));
                handle.Set();
                return true;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(100);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private void StartShowRequestListener(string profileHash)
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName(profileHash));
        _exitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ExitEventName(profileHash));
        _showThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _showEvent, _exitEvent };
            while (true)
            {
                int index;
                try
                {
                    index = WaitHandle.WaitAny(handles);
                }
                catch
                {
                    break;
                }

                if (index == 0)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (MainWindow is MainWindow window)
                        {
                            window.RevealFromTray();
                        }
                    }));
                }
                else
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "Ryadom show-window listener"
        };
        _showThread.Start();
    }
}
