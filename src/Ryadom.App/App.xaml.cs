using System.Diagnostics;
using System.Globalization;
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
    private PhoneUploadServer? _phoneServer;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private Thread? _showThread;
    private bool _restarting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WaitForRestartPredecessor();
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
            var store = new ConfigStore(profile);
            var initialConfig = store.LoadOrCreate();
            var assemblyVersion = typeof(App).Assembly.GetName().Version ?? new Version(1, 5, 0);
            var currentVersion = UpdateService.FormatVersion(assemblyVersion);
            var previousVersion = initialConfig.LastSeenVersion ?? "";
            var shouldShowWhatsNew = false;
            if (!string.Equals(previousVersion, currentVersion, StringComparison.Ordinal))
            {
                // Existing profiles upgrading for the first time (before LastSeenVersion
                // existed) have LanguageChosen set; brand-new profiles do not show it.
                shouldShowWhatsNew = !string.IsNullOrWhiteSpace(previousVersion) || initialConfig.LanguageChosen;
                initialConfig.LastSeenVersion = currentVersion;
                try
                {
                    store.Save(initialConfig);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Could not save last seen version: {ex}");
                }
            }

            Loc.Initialize(initialConfig.Language);
            LocalizationManager.Enable();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToLowerInvariant())))[..20];
            _instanceMutex = new Mutex(true, $"Local\\Ryadom-{hash}", out var isNewInstance);
            if (!isNewInstance)
            {
                if (!SignalExistingInstance(hash))
                {
                    MessageBox.Show(
                        Loc.T("«Рядом» уже запущен на этом компьютере. Откройте его окно через значок в трее."),
                        Loc.T("Рядом"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                Shutdown(0);
                return;
            }

            _coordinator = new TransferCoordinator(
                store,
                options.ToCoordinatorOptions(currentVersion, DeviceKinds.Current()));
            _coordinator.Start();
            _phoneServer = new PhoneUploadServer(_coordinator);
            _updateManager = new UpdateManager(_coordinator, profile);
            var window = new MainWindow(_coordinator, _updateManager, _phoneServer);
            MainWindow = window;
            window.Show();
            _updateManager.Start();
            StartShowRequestListener(hash);
            if (!_coordinator.LanguageChosen)
            {
                ShowFirstRunLanguageChoice(window);
            }

            if (!_restarting && !_coordinator.OnboardingCompleted)
            {
                var onboarding = new OnboardingWindow(_coordinator) { Owner = window };
                onboarding.ShowDialog();
            }

            if (shouldShowWhatsNew)
            {
                var whatsNew = new WhatsNewWindow(currentVersion) { Owner = window };
                whatsNew.ShowDialog();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Loc.T("Не удалось запустить «Рядом».\n\n") + ex.Message,
                Loc.T("Рядом"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ShowFirstRunLanguageChoice(MainWindow owner)
    {
        if (_coordinator is null)
        {
            return;
        }

        var dialog = new LanguageChoiceWindow(_coordinator.Language) { Owner = owner };
        dialog.ShowDialog();
        if (dialog.SelectedLanguage is not { } language)
        {
            return;
        }

        try
        {
            _coordinator.SetLanguage(language);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Loc.T("Не удалось сохранить язык: ") + ex.Message,
                Loc.T("Рядом"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        if (language != Loc.Current)
        {
            RestartForLanguage();
        }
    }

    public void RestartForLanguage()
    {
        if (_restarting)
        {
            return;
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            ShowRestartError(null);
            return;
        }

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                WorkingDirectory = Environment.CurrentDirectory
            };
            foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
            {
                info.ArgumentList.Add(argument);
            }

            info.Environment["RYADOM_RESTART_WAIT_PID"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            Process.Start(info);
            _restarting = true;
            Shutdown(0);
        }
        catch (Exception ex)
        {
            ShowRestartError(ex);
        }
    }

    private void ShowRestartError(Exception? ex)
    {
        var message = Loc.T("Не удалось перезапустить приложение. Закройте и откройте его вручную.");
        if (ex is not null)
        {
            message += "\n\n" + ex.Message;
        }

        MessageBox.Show(message, Loc.T("Рядом"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static void WaitForRestartPredecessor()
    {
        var value = Environment.GetEnvironmentVariable("RYADOM_RESTART_WAIT_PID");
        Environment.SetEnvironmentVariable("RYADOM_RESTART_WAIT_PID", null);
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId) ||
            processId == Environment.ProcessId)
        {
            return;
        }

        try
        {
            using var previous = Process.GetProcessById(processId);
            previous.WaitForExit(8000);
        }
        catch
        {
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
        _phoneServer?.Dispose();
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
