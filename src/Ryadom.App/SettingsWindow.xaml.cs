using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Ryadom.Core;

namespace Ryadom.App;

public partial class SettingsWindow : Window
{
    private readonly TransferCoordinator _coordinator;
    private readonly UpdateManager _updateManager;
    private readonly PhoneUploadServer? _phoneServer;
    private readonly ObservableCollection<PeerSettingsVm> _rows = new();
    private bool _closed;
    private bool _loading = true;
    private bool _updateUiLoading;
    private bool _castModuleBusy;
    private bool _smbModuleBusy;

    public SettingsWindow(TransferCoordinator coordinator, UpdateManager updateManager, PhoneUploadServer? phoneServer = null)
    {
        _coordinator = coordinator;
        _updateManager = updateManager;
        _phoneServer = phoneServer;
        InitializeComponent();
        TrustedList.ItemsSource = _rows;

        NameBox.Text = coordinator.DisplayName;
        RefreshFolderText();
        RebuildRows(coordinator.GetPeers());
        UpdateTrustedSummary();
        RefreshTraySetting();
        RefreshSoundSetting();
        RefreshLanguageSetting();
        RefreshUpdateSettings();
        RefreshPhoneServerUi();
        RefreshUpdateIntervalSetting();
        RefreshPortsSettings();
        RefreshBetaUpdatesSetting();
        RefreshAdvancedFeaturesSetting();
        RefreshAllowDiscoverySetting();
        RefreshDeviceKeyFingerprint();
        RefreshCastModuleUi();
        RefreshSmbModuleUi();
        _loading = false;

        coordinator.PeersChanged += Coordinator_PeersChanged;
        coordinator.ConfigChanged += Coordinator_ConfigChanged;
        updateManager.StateChanged += UpdateManager_StateChanged;
        if (_phoneServer is not null)
        {
            _phoneServer.StateChanged += PhoneServer_StateChanged;
        }
        Closed += SettingsWindow_Closed;
    }

    private void SettingsWindow_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _coordinator.PeersChanged -= Coordinator_PeersChanged;
        _coordinator.ConfigChanged -= Coordinator_ConfigChanged;
        _updateManager.StateChanged -= UpdateManager_StateChanged;
        if (_phoneServer is not null)
        {
            _phoneServer.StateChanged -= PhoneServer_StateChanged;
        }
    }

    private void PhoneServer_StateChanged() => Dispatch(RefreshPhoneServerUi);

    private void RefreshPhoneServerUi()
    {
        var running = _phoneServer?.IsRunning == true;
        var url = _phoneServer?.Url;
        PhoneServerStatusText.Text = running
            ? Loc.T("Сервер работает. Откройте ссылку на телефоне в этой же сети:")
            : Loc.T("Сервер остановлен");
        PhoneServerButton.Content = Loc.T(running ? "Остановить сервер" : "Запустить сервер");
        PhoneServerLinkPanel.Visibility = running && !string.IsNullOrWhiteSpace(url)
            ? Visibility.Visible
            : Visibility.Collapsed;
        PhoneServerUrlBox.Text = url ?? "";
    }

    private void PhoneServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_phoneServer is null)
        {
            return;
        }

        PhoneServerErrorText.Visibility = Visibility.Collapsed;
        var started = false;
        try
        {
            if (_phoneServer.IsRunning)
            {
                _phoneServer.Stop();
            }
            else
            {
                _phoneServer.Start();
                started = _phoneServer.IsRunning;
            }
        }
        catch (Exception ex)
        {
            PhoneServerErrorText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            PhoneServerErrorText.Text = Loc.T("Не удалось запустить сервер: ") + Loc.T(ex.Message);
            PhoneServerErrorText.Visibility = Visibility.Visible;
        }

        RefreshPhoneServerUi();
        if (started && _phoneServer.Url is { } url)
        {
            var window = new PhoneQrWindow(url) { Owner = this };
            window.ShowDialog();
        }
    }

    private void PhoneServerCopyButton_Click(object sender, RoutedEventArgs e)
    {
        var url = _phoneServer?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
            PhoneServerErrorText.Text = Loc.T("Ссылка скопирована.");
            PhoneServerErrorText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            PhoneServerErrorText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            PhoneServerErrorText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            PhoneServerErrorText.Text = Loc.T("Не удалось скопировать ссылку: ") + ex.Message;
            PhoneServerErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Dispatch(Action action)
    {
        if (_closed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void Coordinator_PeersChanged(IReadOnlyList<PeerInfo> peers) =>
        Dispatch(() => RebuildRows(peers));

    private void Coordinator_ConfigChanged() =>
        Dispatch(() =>
        {
            RefreshFolderText();
            UpdateTrustedSummary();
            RefreshTraySetting();
            RefreshSoundSetting();
            RefreshLanguageSetting();
            RefreshUpdateSettings();
            RefreshUpdateIntervalSetting();
            RefreshPortsSettings();
            RefreshBetaUpdatesSetting();
            RefreshAdvancedFeaturesSetting();
            RefreshAllowDiscoverySetting();
            RefreshDeviceKeyFingerprint();
        });

    private void UpdateManager_StateChanged() => Dispatch(RefreshUpdateSettings);

    private void RefreshTraySetting()
    {
        var previous = _loading;
        _loading = true;
        TrayAlwaysCheck.IsChecked = _coordinator.AlwaysMinimizeToTray;
        _loading = previous;
    }

    private void RefreshSoundSetting()
    {
        var previous = _loading;
        _loading = true;
        SoundsCheck.IsChecked = _coordinator.PlayNotificationSounds;
        _loading = previous;
    }

    private void RefreshLanguageSetting()
    {
        var previous = _loading;
        _loading = true;
        LanguageRussianRadio.IsChecked = _coordinator.Language == AppLanguage.Russian;
        LanguageEnglishRadio.IsChecked = _coordinator.Language == AppLanguage.English;
        _loading = previous;
    }

    private void RefreshUpdateSettings()
    {
        _updateUiLoading = true;
        var mode = _coordinator.UpdateMode;
        ManualUpdateRadio.IsChecked = mode == UpdateInstallMode.Manual;
        PromptUpdateRadio.IsChecked = mode == UpdateInstallMode.PromptToInstall;
        AutomaticUpdateRadio.IsChecked = mode == UpdateInstallMode.Automatic;
        _updateUiLoading = false;

        InstalledVersionText.Text = $"Установлена версия {_updateManager.CurrentVersionText}";
        var state = _updateManager.State;
        var version = _updateManager.Release?.DisplayVersion ?? "";
        var status = state switch
        {
            UpdateState.Idle => "Проверим обновления при запуске…",
            UpdateState.Checking => "Проверяем обновления на GitHub…",
            UpdateState.UpToDate => "Установлена последняя версия.",
            UpdateState.Available => $"Доступна версия {version}. Обновиться можно в главном окне.",
            UpdateState.Downloading => $"Загружаем версию {version}… {_updateManager.ProgressPercent:0}%",
            UpdateState.Ready => $"Версия {version} загружена и готова к установке.",
            UpdateState.DownloadFailed => _updateManager.ErrorMessage ?? "Не удалось загрузить обновление.",
            UpdateState.CheckFailed => _updateManager.ErrorMessage ?? "Не удалось проверить обновления.",
            UpdateState.Applying => "Перезапускаем приложение…",
            _ => ""
        };
        UpdateStatusText.Text = status;
        UpdateStatusText.Foreground = state is UpdateState.CheckFailed or UpdateState.DownloadFailed
            ? (System.Windows.Media.Brush)FindResource("DangerBrush")
            : (System.Windows.Media.Brush)FindResource("MutedBrush");
        CheckUpdatesButton.IsEnabled = state is UpdateState.Idle or UpdateState.UpToDate or UpdateState.CheckFailed;
        CheckUpdatesButton.Content = state == UpdateState.Checking ? "Проверяем…" : "Проверить обновления";
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        await _updateManager.CheckAsync(true);
        RefreshUpdateSettings();
    }

    private void UpdateMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _updateUiLoading)
        {
            return;
        }

        var desired = AutomaticUpdateRadio.IsChecked == true
            ? UpdateInstallMode.Automatic
            : PromptUpdateRadio.IsChecked == true
                ? UpdateInstallMode.PromptToInstall
                : UpdateInstallMode.Manual;
        if (_coordinator.UpdateMode == desired)
        {
            return;
        }

        try
        {
            _coordinator.SetUpdateMode(desired);
        }
        catch (Exception ex)
        {
            RefreshUpdateSettings();
            UpdateStatusText.Text = "Не удалось сохранить режим обновлений: " + ex.Message;
            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            return;
        }

        RefreshUpdateSettings();
    }

    private void RefreshUpdateIntervalSetting()
    {
        if (UpdateIntervalBox.IsKeyboardFocused)
        {
            return;
        }

        UpdateIntervalBox.Text = _coordinator.UpdateCheckIntervalMinutes.ToString(CultureInfo.InvariantCulture);
    }

    private void RefreshBetaUpdatesSetting()
    {
        var previous = _loading;
        _loading = true;
        BetaUpdatesCheck.IsChecked = _coordinator.IncludeBetaUpdates;
        _loading = previous;
    }

    private void RefreshAdvancedFeaturesSetting()
    {
        var previous = _loading;
        _loading = true;
        ClipboardCheck.IsChecked = _coordinator.ClipboardSyncEnabled;
        BroadcastCheck.IsChecked = _coordinator.BroadcastEnabled;
        _loading = previous;
    }

    private void RefreshAllowDiscoverySetting()
    {
        var previous = _loading;
        _loading = true;
        AllowDiscoveryCheck.IsChecked = _coordinator.AllowDiscovery;
        _loading = previous;
    }

    private void RefreshDeviceKeyFingerprint()
    {
        var id = _coordinator.DeviceId;
        if (id.Length >= 8)
        {
            DeviceKeyFingerprintText.Text =
                Loc.T("Отпечаток ключа") + $" {id[..4].ToUpperInvariant()} •••• {id[^4..].ToUpperInvariant()}";
        }
        else
        {
            DeviceKeyFingerprintText.Text = Loc.T("Отпечаток ключа недоступен");
        }

        DeviceKeyFingerprintText.ToolTip = id;
    }

    private void ShowAdvancedError(string message)
    {
        AdvancedFeaturesErrorText.Text = Loc.T(message);
        AdvancedFeaturesErrorText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        AdvancedFeaturesErrorText.Visibility = Visibility.Visible;
    }

    private void ShowAdvancedInfo(string message)
    {
        AdvancedFeaturesErrorText.Text = Loc.T(message);
        AdvancedFeaturesErrorText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        AdvancedFeaturesErrorText.Visibility = Visibility.Visible;
    }

    private void ApplyFeatureChange(Action apply, Action revert, string errorPrefix)
    {
        AdvancedFeaturesErrorText.Visibility = Visibility.Collapsed;
        try
        {
            apply();
        }
        catch (Exception ex)
        {
            revert();
            ShowAdvancedError(errorPrefix + ex.Message);
        }
    }

    private void Clipboard_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = ClipboardCheck.IsChecked == true;
        if (desired == _coordinator.ClipboardSyncEnabled)
        {
            return;
        }

        ApplyFeatureChange(
            () => _coordinator.SetClipboardSyncEnabled(desired),
            RefreshAdvancedFeaturesSetting,
            "Не удалось сохранить настройку буфера обмена: ");
    }

    private void Broadcast_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = BroadcastCheck.IsChecked == true;
        if (desired == _coordinator.BroadcastEnabled)
        {
            return;
        }

        ApplyFeatureChange(
            () => _coordinator.SetBroadcastEnabled(desired),
            RefreshAdvancedFeaturesSetting,
            "Не удалось сохранить настройку рассылки: ");
    }

    private void RefreshSmbModuleUi()
    {
        if (_closed)
        {
            return;
        }

        var installed = SmbModuleService.IsInstalled;
        SmbModuleStatusText.Text = Loc.T(installed
            ? _coordinator.SmbEnabled
                ? "Модуль установлен и включён. Управление — в главном окне → «Модули и функции»."
                : "Модуль установлен, выключен. Включите его в главном окне → «Модули и функции»."
            : "Модуль не установлен.");
        SmbModuleDownloadButton.Content = Loc.T(installed ? "Переустановить модуль" : "Скачать и установить");
        SmbModuleDownloadButton.IsEnabled = !_smbModuleBusy;
        SmbModuleInstallFileButton.IsEnabled = !_smbModuleBusy;
        SmbModuleRemoveButton.IsEnabled = installed && !_smbModuleBusy;
        if (_smbModuleBusy)
        {
            SmbModuleStatusText.Text = Loc.T("Загрузка модуля…");
        }
    }

    private async void SmbModuleDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_smbModuleBusy)
        {
            return;
        }

        _smbModuleBusy = true;
        RefreshSmbModuleUi();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (!_closed)
                {
                    SmbModuleStatusText.Text = Loc.T($"Загрузка… {value * 100:0}%");
                }
            });
            await SmbModuleService.DownloadAndInstallAsync(progress);
            if (!_closed)
            {
                ShowAdvancedInfo("Модуль сетевой папки SMB установлен. Включите его в главном окне → «Модули и функции».");
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                ShowAdvancedError("Не удалось установить модуль сетевой папки SMB: " + ex.Message);
            }
        }
        finally
        {
            _smbModuleBusy = false;
            RefreshSmbModuleUi();
        }
    }

    private async void SmbModuleInstallFile_Click(object sender, RoutedEventArgs e)
    {
        if (_smbModuleBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Выберите архив модуля сетевой папки SMB"),
            Multiselect = false,
            CheckFileExists = true,
            Filter = "Архив модуля (*.zip)|*.zip|Все файлы|*.*"
        };
        try
        {
            var local = SmbModuleService.LocalPackagePath;
            if (File.Exists(local))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(local);
                dialog.FileName = Path.GetFileName(local);
            }
        }
        catch
        {
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _smbModuleBusy = true;
        RefreshSmbModuleUi();
        try
        {
            await SmbModuleService.InstallFromFileAsync(dialog.FileName);
            if (!_closed)
            {
                ShowAdvancedInfo("Модуль сетевой папки SMB установлен. Включите его в главном окне → «Модули и функции».");
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                ShowAdvancedError("Не удалось установить модуль сетевой папки SMB: " + ex.Message);
            }
        }
        finally
        {
            _smbModuleBusy = false;
            RefreshSmbModuleUi();
        }
    }

    private void SmbModuleRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_smbModuleBusy)
        {
            return;
        }

        try
        {
            if (_coordinator.SmbEnabled)
            {
                SmbModuleHost.SetEnabled(false);
                _coordinator.SetSmbEnabled(false);
            }

            SmbModuleService.Uninstall();
            ShowAdvancedInfo("Модуль сетевой папки SMB удалён.");
        }
        catch (Exception ex)
        {
            ShowAdvancedError("Не удалось удалить модуль сетевой папки SMB: " + ex.Message);
        }

        RefreshSmbModuleUi();
    }

    private void RefreshCastModuleUi()
    {
        if (_closed)
        {
            return;
        }

        var installed = CastModuleService.IsInstalled;
        CastModuleStatusText.Text = Loc.T(installed
            ? _coordinator.CastModuleEnabled
                ? "Модуль установлен и включён. Кнопка «Трансляция на ТВ» доступна в главном окне."
                : "Модуль установлен, выключен. Включите его в главном окне → «Модули и функции»."
            : "Модуль не установлен.");
        CastModuleDownloadButton.Content = Loc.T(installed ? "Переустановить модуль" : "Скачать и установить");
        CastModuleDownloadButton.IsEnabled = !_castModuleBusy;
        CastModuleInstallFileButton.IsEnabled = !_castModuleBusy;
        CastModuleRemoveButton.IsEnabled = installed && !_castModuleBusy;
        if (_castModuleBusy)
        {
            CastModuleStatusText.Text = Loc.T("Загрузка модуля…");
        }
    }

    private async void CastModuleDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_castModuleBusy)
        {
            return;
        }

        _castModuleBusy = true;
        RefreshCastModuleUi();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (!_closed)
                {
                    CastModuleStatusText.Text = Loc.T($"Загрузка… {value * 100:0}%");
                }
            });
            await CastModuleService.DownloadAndInstallAsync(progress);
            if (!_closed)
            {
                _coordinator.SetCastModuleEnabled(true);
                ShowAdvancedInfo("Модуль трансляции установлен и включён. Кнопка «Трансляция на ТВ» появилась в главном окне.");
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                ShowAdvancedError("Не удалось установить модуль трансляции: " + ex.Message);
            }
        }
        finally
        {
            _castModuleBusy = false;
            RefreshCastModuleUi();
        }
    }

    private async void CastModuleInstallFile_Click(object sender, RoutedEventArgs e)
    {
        if (_castModuleBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Выберите архив модуля трансляции"),
            Multiselect = false,
            CheckFileExists = true,
            Filter = "Архив модуля (*.zip)|*.zip|Все файлы|*.*"
        };
        try
        {
            var local = CastModuleService.LocalPackagePath;
            if (File.Exists(local))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(local);
                dialog.FileName = Path.GetFileName(local);
            }
        }
        catch
        {
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _castModuleBusy = true;
        RefreshCastModuleUi();
        try
        {
            await CastModuleService.InstallFromFileAsync(dialog.FileName);
            if (!_closed)
            {
                _coordinator.SetCastModuleEnabled(true);
                ShowAdvancedInfo("Модуль трансляции установлен и включён. Кнопка «Трансляция на ТВ» появилась в главном окне.");
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                ShowAdvancedError("Не удалось установить модуль трансляции: " + ex.Message);
            }
        }
        finally
        {
            _castModuleBusy = false;
            RefreshCastModuleUi();
        }
    }

    private void CastModuleRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_castModuleBusy)
        {
            return;
        }

        try
        {
            _coordinator.SetCastModuleEnabled(false);
            CastModuleService.Uninstall();
            ShowAdvancedInfo("Модуль трансляции удалён.");
        }
        catch (Exception ex)
        {
            ShowAdvancedError("Не удалось удалить модуль трансляции: " + ex.Message);
        }

        RefreshCastModuleUi();
    }

    private void AllowDiscovery_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = AllowDiscoveryCheck.IsChecked == true;
        if (desired == _coordinator.AllowDiscovery)
        {
            return;
        }

        ShowAdvancedError("");
        AdvancedFeaturesErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _coordinator.SetAllowDiscovery(desired);
        }
        catch (Exception ex)
        {
            RefreshAllowDiscoverySetting();
            ShowAdvancedError("Не удалось сохранить видимость в сети: " + ex.Message);
        }
    }

    private void WhatsNewButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new WhatsNewWindow(_updateManager.CurrentVersionText) { Owner = this };
        window.ShowDialog();
    }

    private void BetaUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = BetaUpdatesCheck.IsChecked == true;
        if (desired == _coordinator.IncludeBetaUpdates)
        {
            return;
        }

        BetaUpdatesErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _coordinator.SetIncludeBetaUpdates(desired);
        }
        catch (Exception ex)
        {
            RefreshBetaUpdatesSetting();
            BetaUpdatesErrorText.Text = Loc.T("Не удалось сохранить настройку бета-версий: ") + Loc.T(ex.Message);
            BetaUpdatesErrorText.Visibility = Visibility.Visible;
        }
    }

    private void UpdateInterval_Save(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(UpdateIntervalBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            minutes is < 1 or > 10080)
        {
            UpdateIntervalStatusText.Text = Loc.T("Введите целое число минут от 1 до 10080.");
            UpdateIntervalStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            UpdateIntervalStatusText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            _coordinator.SetUpdateCheckIntervalMinutes(minutes);
            UpdateIntervalBox.Text = minutes.ToString(CultureInfo.InvariantCulture);
            UpdateIntervalStatusText.Text = Loc.T($"Интервал проверки обновлений сохранён: каждые {minutes} мин.");
            UpdateIntervalStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        }
        catch (Exception ex)
        {
            UpdateIntervalStatusText.Text = Loc.T("Не удалось сохранить интервал: ") + Loc.T(ex.Message);
            UpdateIntervalStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }

        UpdateIntervalStatusText.Visibility = Visibility.Visible;
    }

    private void RefreshPortsSettings()
    {
        if (UdpPortBox.IsKeyboardFocused || TcpPortBox.IsKeyboardFocused || PhonePortBox.IsKeyboardFocused)
        {
            return;
        }

        UdpPortBox.Text = _coordinator.ConfiguredUdpPort.ToString(CultureInfo.InvariantCulture);
        TcpPortBox.Text = _coordinator.ConfiguredTcpPort.ToString(CultureInfo.InvariantCulture);
        PhonePortBox.Text = _coordinator.PhoneServerPort.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryReadPort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
        port is >= 1024 and <= 65535;

    private void PortsSave_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadPort(UdpPortBox.Text, out var udpPort) ||
            !TryReadPort(TcpPortBox.Text, out var tcpPort) ||
            !TryReadPort(PhonePortBox.Text, out var phonePort))
        {
            PortsStatusText.Text = Loc.T("Введите порт от 1024 до 65535.");
            PortsStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            PortsStatusText.Visibility = Visibility.Visible;
            return;
        }

        if (phonePort == tcpPort)
        {
            PortsStatusText.Text = Loc.T("Порт сервера телефона не должен совпадать с портом передачи.");
            PortsStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            PortsStatusText.Visibility = Visibility.Visible;
            return;
        }

        var changed = udpPort != _coordinator.ConfiguredUdpPort ||
                      tcpPort != _coordinator.ConfiguredTcpPort ||
                      phonePort != _coordinator.PhoneServerPort;
        try
        {
            _coordinator.SetPorts(udpPort, tcpPort, phonePort);
        }
        catch (Exception ex)
        {
            PortsStatusText.Text = Loc.T("Не удалось сохранить порты: ") + Loc.T(ex.Message);
            PortsStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            PortsStatusText.Visibility = Visibility.Visible;
            return;
        }

        RefreshPortsSettings();
        if (changed)
        {
            PortsStatusText.Text = Loc.T("Порты сохранены. Перезапустите приложение, чтобы применить изменения.");
            PortsStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            PortsRestartButton.Visibility = Visibility.Visible;
        }
        else
        {
            PortsStatusText.Text = Loc.T("Порты не изменены.");
            PortsStatusText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            PortsRestartButton.Visibility = Visibility.Collapsed;
        }

        PortsStatusText.Visibility = Visibility.Visible;
    }

    private void PortsRestart_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
        {
            app.RestartForLanguage();
        }
    }

    private void TrayAlways_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = TrayAlwaysCheck.IsChecked == true;
        if (desired == _coordinator.AlwaysMinimizeToTray)
        {
            return;
        }

        TrayErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _coordinator.SetAlwaysMinimizeToTray(desired);
        }
        catch (Exception ex)
        {
            RefreshTraySetting();
            TrayErrorText.Text = "Не удалось сохранить настройку трея: " + ex.Message;
            TrayErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Sounds_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = SoundsCheck.IsChecked == true;
        if (desired == _coordinator.PlayNotificationSounds)
        {
            return;
        }

        SoundsErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _coordinator.SetPlayNotificationSounds(desired);
        }
        catch (Exception ex)
        {
            RefreshSoundSetting();
            SoundsErrorText.Text = "Не удалось сохранить настройку звуков: " + ex.Message;
            SoundsErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Language_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var desired = LanguageEnglishRadio.IsChecked == true ? AppLanguage.English : AppLanguage.Russian;
        if (desired == _coordinator.Language)
        {
            return;
        }

        try
        {
            _coordinator.SetLanguage(desired);
        }
        catch (Exception ex)
        {
            RefreshLanguageSetting();
            MessageBox.Show(
                this,
                Loc.T("Не удалось сохранить язык: ") + ex.Message,
                Loc.T("Рядом"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        Close();
        if (Application.Current is App app)
        {
            app.RestartForLanguage();
        }
    }

    private void RefreshFolderText()
    {
        var folder = _coordinator.ReceiveFolder;
        FolderPathText.Text = folder;
        FolderPathText.ToolTip = folder;
    }

    private void RebuildRows(IReadOnlyList<PeerInfo> peers)
    {
        var trusted = _coordinator.GetTrustedDevices()
            .ToDictionary(t => t.DeviceId, StringComparer.OrdinalIgnoreCase);
        var rows = new Dictionary<string, PeerSettingsVm>(StringComparer.OrdinalIgnoreCase);

        foreach (var peer in peers)
        {
            if (string.Equals(peer.Id, _coordinator.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = string.IsNullOrWhiteSpace(peer.Name) ? "Компьютер" : peer.Name;
            var details = peer.IsOnline ? $"в сети · {peer.IpAddress}" : "не в сети";
            rows[peer.Id] = new PeerSettingsVm(
                peer.Id, name, peer.IsOnline, details, trusted.ContainsKey(peer.Id), peer.DeviceType);
        }

        foreach (var device in trusted.Values)
        {
            if (!rows.ContainsKey(device.DeviceId))
            {
                rows[device.DeviceId] = new PeerSettingsVm(
                    device.DeviceId,
                    device.Name,
                    false,
                    "не в сети · сохранён в доверенных",
                    true,
                    device.DeviceType);
            }
        }

        var ordered = rows.Values
            .OrderByDescending(r => r.IsOnline)
            .ThenByDescending(r => r.IsTrusted)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _rows.Clear();
        foreach (var row in ordered)
        {
            _rows.Add(row);
        }

        NoPeersHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TrustedList.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateTrustedSummary();
    }

    private void UpdateTrustedSummary()
    {
        var count = _coordinator.GetTrustedDevices().Count;
        TrustedCountText.Text = count == 0
            ? "никого"
            : Loc.IsEnglish
                ? $"{count} {(count == 1 ? "computer" : "computers")}"
                : $"{count} {UiText.Plural(count, "компьютер", "компьютера", "компьютеров")}";
        TrustedCountBadge.Background = count > 0
            ? (System.Windows.Media.Brush)FindResource("AccentSoftBrush")
            : (System.Windows.Media.Brush)FindResource("QuietSurfaceBrush");
        TrustedCountText.Foreground = count > 0
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : (System.Windows.Media.Brush)FindResource("MutedBrush");
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TrySaveName();
        }
    }

    private void SaveName_Click(object sender, RoutedEventArgs e) => TrySaveName();

    private bool TrySaveName()
    {
        try
        {
            _coordinator.UpdateDisplayName(NameBox.Text);
            NameBox.Text = _coordinator.DisplayName;
            NameStatusText.Text = "Имя сохранено.";
            NameStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            NameStatusText.Visibility = Visibility.Visible;
            return true;
        }
        catch (Exception ex)
        {
            NameStatusText.Text = ex.Message;
            NameStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            NameStatusText.Visibility = Visibility.Visible;
            return false;
        }
    }

    private void TrustToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: PeerSettingsVm vm } box)
        {
            return;
        }

        var desired = box.IsChecked == true;
        if (desired == vm.IsTrusted)
        {
            return; // Initial binding, or the control is being restored after an error.
        }

        TrustErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _coordinator.SetTrusted(vm.Id, vm.Name, desired);
            vm.IsTrusted = desired;
            UpdateTrustedSummary();
        }
        catch (Exception ex)
        {
            box.IsChecked = vm.IsTrusted; // Checked/Unchecked fires again, but now equals the model.
            TrustErrorText.Text = "Не удалось сохранить настройку: " + ex.Message;
            TrustErrorText.Visibility = Visibility.Visible;
        }
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Куда сохранять входящие файлы",
            Multiselect = false,
            InitialDirectory = _coordinator.ReceiveFolder
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _coordinator.SetReceiveFolder(dialog.FolderName);
            RefreshFolderText();
            FolderStatusText.Text = "Новая папка приёма сохранена.";
            FolderStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            FolderStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            FolderStatusText.Text = ex.Message;
            FolderStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            FolderStatusText.Visibility = Visibility.Visible;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = _coordinator.ReceiveFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            FolderStatusText.Text = "Не удалось открыть папку: " + ex.Message;
            FolderStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            FolderStatusText.Visibility = Visibility.Visible;
        }
    }

    private void DoneButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySaveName())
        {
            return;
        }

        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
