using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Channels;
using Microsoft.Win32;
using Ryadom.Core;

namespace Ryadom.Cast;

public sealed class CastWindow : Window
{
    private readonly string _targetsFile;
    private readonly DispatcherTimer _timer;
    private readonly StackPanel _targetsPanel;
    private readonly TextBlock _statusText;
    private readonly Button _screenButton;
    private readonly Button _videoButton;
    private readonly Button _stopButton;
    private CastTargetsDocument? _document;
    private CastTargetInfo? _selectedTarget;
    private string? _preferredId;
    private string _lastSignature = "";
    private string _mode = "";
    private bool _busy;
    private CancellationTokenSource? _sessionCts;
    private CastSenderClient? _sessionClient;
    private LocalVideoServer? _videoServer;

    public CastWindow(string targetsFile, string? preferredTargetId)
    {
        _targetsFile = targetsFile;
        _preferredId = preferredTargetId;
        Title = "Рядом — Трансляция на ТВ";
        Width = 900;
        Height = 700;
        MinWidth = 720;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        if (Application.Current?.TryFindResource("TextFont") is FontFamily font)
        {
            FontFamily = font;
        }

        Background = FindBrush("BgBrush", "#F4F2EC");

        var root = new Grid { Margin = new Thickness(26, 20, 26, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = "Трансляция на ТВ",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = FindBrush("InkBrush", "#19231D")
        });
        header.Children.Add(new TextBlock
        {
            Text = "Покажите экран компьютера или включите видео с компьютера на телевизоре с приложением «Ryadom.Cast».",
            FontSize = 12.5,
            Foreground = FindBrush("MutedBrush", "#68756D"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var targetArea = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        targetArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        targetArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var targetLabel = new TextBlock
        {
            Text = "Телевизоры в сети",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = FindBrush("InkBrush", "#19231D"),
            Margin = new Thickness(2, 0, 0, 7)
        };
        Grid.SetRow(targetLabel, 0);
        targetArea.Children.Add(targetLabel);

        _targetsPanel = new StackPanel { Margin = new Thickness(2, 2, 2, 2) };
        var scroll = new ScrollViewer
        {
            Content = _targetsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
        var card = new Border
        {
            Background = FindBrush("SurfaceBrush", "#FFFFFF"),
            BorderBrush = FindBrush("LineStrongBrush", "#D7DAD3"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 12, 18, 12),
            Child = scroll
        };
        Grid.SetRow(card, 1);
        targetArea.Children.Add(card);
        Grid.SetRow(targetArea, 1);
        root.Children.Add(targetArea);

        var statusBorder = new Border
        {
            Background = FindBrush("AccentSoftBrush", "#E3F1E9"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 14, 0, 0)
        };
        _statusText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = FindBrush("AccentBrush", "#17644C"),
            TextWrapping = TextWrapping.Wrap
        };
        statusBorder.Child = _statusText;
        Grid.SetRow(statusBorder, 2);
        root.Children.Add(statusBorder);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        _screenButton = MakeButton("Показать экран", "PrimaryButton", ScreenButton_Click);
        _videoButton = MakeButton("Воспроизвести видео", "GhostButton", VideoButton_Click);
        _stopButton = MakeButton("Остановить", "GhostButton", StopButton_Click);
        var closeButton = MakeButton("Закрыть", "GhostButton", (_, _) => Close());
        _stopButton.IsEnabled = false;
        buttons.Children.Add(_screenButton);
        buttons.Children.Add(_videoButton);
        buttons.Children.Add(_stopButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;
        SetStatus("Выберите телевизор и нажмите «Показать экран» или «Воспроизвести видео».");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => ReloadTargets(false);
        Loaded += (_, _) =>
        {
            ReloadNow();
            _timer.Start();
        };
        Closed += (_, _) => CleanupOnClose();
    }

    public void ReloadNow() => ReloadTargets(true);

    public void SelectTarget(string id)
    {
        _preferredId = id;
        var radio = _targetsPanel.Children
            .OfType<RadioButton>()
            .FirstOrDefault(r => r.Tag is CastTargetInfo target &&
                                 string.Equals(target.Id, id, StringComparison.OrdinalIgnoreCase));
        if (radio is not null)
        {
            radio.IsChecked = true;
        }
    }

    private void ReloadTargets(bool force)
    {
        if (_busy)
        {
            return;
        }

        var document = CastTargetsFile.Read(_targetsFile);
        if (document is null)
        {
            if (_document is null)
            {
                ShowNoTargets("Ожидаем список телевизоров от основного приложения…");
            }

            return;
        }

        var signature = document.SenderId + "|" + document.SenderName + "|" +
                        string.Join(";", document.Targets
                            .OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
                            .Select(t => $"{t.Id},{t.Name},{t.IpAddress},{t.CastPort}"));
        if (!force && signature == _lastSignature)
        {
            return;
        }

        _document = document;
        _lastSignature = signature;
        RebuildTargets();
    }

    private void RebuildTargets()
    {
        var previousId = _selectedTarget?.Id;
        var desiredId = _preferredId ?? previousId;
        _targetsPanel.Children.Clear();
        _selectedTarget = null;

        var targets = _document?.Targets ?? new List<CastTargetInfo>();
        if (targets.Count == 0)
        {
            _preferredId ??= desiredId;
            ShowNoTargets("Включите приложение «Ryadom.Cast» на телевизоре в этой же сети — он появится здесь автоматически.");
            UpdateUi();
            if (!_busy)
            {
                SetStatus("Телевизор не найден. Проверьте, что телевизор и компьютер в одной сети и «Ryadom.Cast» открыто.");
            }

            return;
        }

        RadioButton? first = null;
        RadioButton? match = null;
        foreach (var target in targets.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = target.Name,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = FindBrush("InkBrush", "#19231D")
            });
            content.Children.Add(new TextBlock
            {
                Text = $"{target.IpAddress}:{target.CastPort}",
                FontSize = 11.5,
                Foreground = FindBrush("MutedBrush", "#68756D")
            });
            var radio = new RadioButton
            {
                GroupName = "RyadomCastTargets",
                Content = content,
                Tag = target,
                Margin = new Thickness(0, 7, 0, 7),
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = FindBrush("InkBrush", "#19231D")
            };
            radio.Checked += (_, _) =>
            {
                if (radio.Tag is not CastTargetInfo selected)
                {
                    return;
                }

                _selectedTarget = selected;
                UpdateUi();
                if (!_busy)
                {
                    SetStatus($"Выбран телевизор «{selected.Name}». Нажмите «Показать экран» или «Воспроизвести видео».");
                }
            };
            _targetsPanel.Children.Add(radio);
            first ??= radio;
            if (match is null && desiredId is not null &&
                string.Equals(target.Id, desiredId, StringComparison.OrdinalIgnoreCase))
            {
                match = radio;
            }
        }

        var selectedRadio = match ?? first;
        if (selectedRadio is not null)
        {
            selectedRadio.IsChecked = true;
            _selectedTarget = selectedRadio.Tag as CastTargetInfo;
            _preferredId = null;
        }

        UpdateUi();
    }

    private void ShowNoTargets(string message)
    {
        _targetsPanel.Children.Clear();
        _targetsPanel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            Foreground = FindBrush("MutedBrush", "#68756D"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 8)
        });
    }

    private void UpdateUi()
    {
        var ready = !_busy && _selectedTarget is not null;
        _screenButton.IsEnabled = ready;
        _videoButton.IsEnabled = ready;
        _stopButton.IsEnabled = _busy;
        _targetsPanel.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        if (status is not null)
        {
            SetStatus(status);
        }

        UpdateUi();
    }

    private void SetStatus(string status)
    {
        _statusText.Text = status;
    }

    private void ScreenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTarget is { } target)
        {
            _ = StartScreenAsync(target);
        }
    }

    private void VideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTarget is { } target)
        {
            _ = StartVideoAsync(target);
        }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e) =>
        await EndSessionAsync("Трансляция остановлена.");

    private CastHelloFrame BuildHello(
        string mode,
        string? title,
        string? videoUrl,
        CastAudioFormat? audioFormat = null)
    {
        var senderName = _document?.SenderName;
        if (string.IsNullOrWhiteSpace(senderName))
        {
            senderName = Environment.MachineName;
        }

        return new CastHelloFrame
        {
            SenderId = _document?.SenderId ?? "",
            SenderName = senderName,
            Mode = mode,
            Title = title,
            VideoUrl = videoUrl,
            FrameVersion = CastProtocol.FrameVersion,
            Features = audioFormat is null ? null : CastProtocol.FeatureScreenAudio,
            AudioSampleRate = audioFormat?.SampleRate ?? 0,
            AudioChannels = audioFormat?.Channels ?? 0,
            AudioBits = audioFormat?.Bits ?? 0,
            AudioEncoding = audioFormat?.Encoding
        };
    }

    private async Task StartScreenAsync(CastTargetInfo target)
    {
        if (_busy)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        _mode = CastProtocol.ModeScreen;
        SetBusy(true, $"Подключаемся к «{target.Name}»…");
        CastSenderClient? client = null;
        LoopbackAudioCapture? audio = null;
        try
        {
            try
            {
                audio = new LoopbackAudioCapture();
                if (!audio.IsSupported)
                {
                    audio.Dispose();
                    audio = null;
                }
            }
            catch
            {
                audio = null;
            }

            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(45));
            SetStatus($"Ожидаем подтверждение на телевизоре «{target.Name}»…");
            client = await CastSenderClient.ConnectAsync(
                target.IpAddress,
                target.CastPort,
                BuildHello(CastProtocol.ModeScreen, null, null, audio?.AudioFormat),
                handshake.Token);
            if (cts.IsCancellationRequested)
            {
                client.Dispose();
                audio?.Dispose();
                await EndSessionAsync("Трансляция отменена.");
                return;
            }

            _sessionClient = client;
            var withAudio = audio is not null && client.SupportsScreenAudio;
            if (withAudio)
            {
                var capture = audio!;
                audio = null;
                _ = Task.Run(() => RunAudioLoopAsync(capture, client, cts.Token));
                SetStatus($"Экран и звук транслируются на «{target.Name}».");
            }
            else
            {
                audio?.Dispose();
                audio = null;
                SetStatus(client.SupportsScreenAudio
                    ? $"Экран транслируется на «{target.Name}». Системный звук сейчас недоступен."
                    : $"Экран транслируется на «{target.Name}». Для звука обновите приложение на телевизоре.");
            }

            _ = Task.Run(() => RunScreenLoopAsync(client, cts.Token));
            _ = Task.Run(() => WatchControlAsync(client, cts.Token));
        }
        catch (OperationCanceledException)
        {
            client?.Dispose();
            audio?.Dispose();
            var message = cts.IsCancellationRequested
                ? "Трансляция отменена."
                : $"Телевизор «{target.Name}» не ответил. Проверьте, что он в сети и приложение «Ryadom.Cast» открыто.";
            await EndSessionAsync(message);
        }
        catch (Exception ex)
        {
            client?.Dispose();
            audio?.Dispose();
            await EndSessionAsync("Не удалось начать трансляцию: " + ex.Message);
        }
    }

    private async Task StartVideoAsync(CastTargetInfo target)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Выберите видео для воспроизведения на телевизоре",
            Multiselect = false,
            CheckFileExists = true,
            Filter = "Видео|*.mp4;*.m4v;*.mkv;*.webm;*.mov;*.avi;*.ts;*.m2ts;*.mpg;*.mpeg;*.wmv|Все файлы|*.*"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var path = dialog.FileName;
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0)
            {
                SetStatus("Видеофайл не найден или пуст.");
                return;
            }
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось открыть видеофайл: " + ex.Message);
            return;
        }

        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        _mode = CastProtocol.ModeVideo;
        SetBusy(true, "Готовим видео…");
        CastSenderClient? client = null;
        try
        {
            var source = new CastVideoSource(
                info.Name,
                MimeForFile(info.Name),
                info.Length,
                offset =>
                {
                    var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, 64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    stream.Position = offset;
                    return Task.FromResult<Stream>(stream);
                });
            _videoServer = await LocalVideoServer.StartAsync(source, cts.Token);
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(45));
            SetStatus($"Ожидаем подтверждение на телевизоре «{target.Name}»…");
            client = await CastSenderClient.ConnectAsync(
                target.IpAddress,
                target.CastPort,
                BuildHello(CastProtocol.ModeVideo, info.Name, _videoServer.Url),
                handshake.Token);
            if (cts.IsCancellationRequested)
            {
                client.Dispose();
                await EndSessionAsync("Трансляция отменена.");
                return;
            }

            _sessionClient = client;
            SetStatus($"Видео «{info.Name}» воспроизводится на «{target.Name}».");
            _ = Task.Run(() => WatchControlAsync(client, cts.Token));
        }
        catch (OperationCanceledException)
        {
            client?.Dispose();
            var message = cts.IsCancellationRequested
                ? "Трансляция отменена."
                : $"Телевизор «{target.Name}» не ответил. Проверьте, что он в сети и приложение «Ryadom.Cast» открыто.";
            await EndSessionAsync(message);
        }
        catch (Exception ex)
        {
            client?.Dispose();
            await EndSessionAsync("Не удалось начать воспроизведение: " + ex.Message);
        }
    }

    private async Task RunScreenLoopAsync(CastSenderClient client, CancellationToken token)
    {
        const int intervalMs = 60;
        try
        {
            using var capture = new ScreenCapturer();
            var stopwatch = Stopwatch.StartNew();
            while (!token.IsCancellationRequested)
            {
                var jpeg = capture.CaptureJpeg(1920, 1080, 72);
                await client.SendScreenFrameAsync(jpeg, token).ConfigureAwait(false);
                var delay = intervalMs - (int)stopwatch.ElapsedMilliseconds;
                stopwatch.Restart();
                if (delay > 0)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            RequestEndSession("Трансляция экрана остановлена: " + ex.Message);
        }
    }

    private static async Task RunAudioLoopAsync(
        LoopbackAudioCapture audio,
        CastSenderClient client,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            audio.Start();
            await foreach (var packet in audio.PcmReader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await client.SendAudioFrameAsync(packet, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
        catch (Exception)
        {
            // Screen mirroring stays usable when loopback capture is unavailable.
        }
        finally
        {
            try
            {
                audio.Dispose();
            }
            catch
            {
            }
        }
    }

    private async Task WatchControlAsync(CastSenderClient client, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var control = await client.ReadControlAsync(token).ConfigureAwait(false);
                if (control is null)
                {
                    break;
                }

                if (control.Type == CastProtocol.StopType)
                {
                    RequestEndSession("Телевизор завершил трансляцию.");
                    return;
                }
            }

            if (!token.IsCancellationRequested)
            {
                RequestEndSession("Телевизор закрыл соединение.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                RequestEndSession("Соединение с телевизором прервано.");
            }
        }
    }

    private void RequestEndSession(string? status)
    {
        _ = Dispatcher.InvokeAsync(() => EndSessionAsync(status));
    }

    private async Task EndSessionAsync(string? status)
    {
        var cts = _sessionCts;
        var client = _sessionClient;
        var server = _videoServer;
        var mode = _mode;
        _sessionCts = null;
        _sessionClient = null;
        _videoServer = null;

        var hadSession = cts is not null || client is not null || server is not null || _busy;
        if (!hadSession)
        {
            if (status is not null)
            {
                SetStatus(status);
            }

            return;
        }

        try { cts?.Cancel(); } catch { }
        if (client is not null && mode == CastProtocol.ModeVideo)
        {
            try
            {
                using var timeout = new CancellationTokenSource(500);
                await client.SendControlAsync(CastProtocol.StopType, null, timeout.Token);
            }
            catch
            {
            }
        }

        client?.Dispose();
        if (server is not null)
        {
            try
            {
                await server.DisposeAsync();
            }
            catch
            {
            }
        }

        cts?.Dispose();
        _mode = "";
        SetBusy(false, status);
        UpdateUi();
    }

    private void CleanupOnClose()
    {
        _timer.Stop();
        try { _sessionCts?.Cancel(); } catch { }
        _sessionClient?.Dispose();
        _sessionClient = null;
        var server = _videoServer;
        _videoServer = null;
        if (server is not null)
        {
            _ = server.DisposeAsync();
        }

        _sessionCts?.Dispose();
        _sessionCts = null;
    }

    private static string MimeForFile(string name) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".avi" => "video/x-msvideo",
            ".ts" or ".m2ts" => "video/mp2t",
            ".mpg" or ".mpeg" => "video/mpeg",
            ".wmv" => "video/x-ms-wmv",
            _ => "video/mp4"
        };

    private static Button MakeButton(string content, string styleKey, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = content,
            Height = 40,
            MinWidth = 118,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(14, 6, 14, 6),
            FontSize = 13
        };
        if (Application.Current?.TryFindResource(styleKey) is Style style)
        {
            button.Style = style;
        }

        button.Click += handler;
        return button;
    }

    private static Brush FindBrush(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }

        return (Brush)new BrushConverter().ConvertFromString(fallback)!;
    }
}
