using System.Net.Http;
using Ryadom.Core;

namespace Ryadom.App;

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Ready,
    DownloadFailed,
    CheckFailed,
    Applying
}

/// <summary>
/// Application-level update state machine shared by the main window and settings.
/// The core UpdateService only talks to GitHub; this class decides when to check/download.
/// </summary>
public sealed class UpdateManager : IDisposable
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);

    private readonly TransferCoordinator _coordinator;
    private readonly HttpClient _http;
    private readonly UpdateService _service;
    private readonly string _updatesDirectory;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly SemaphoreSlim _rescheduleSignal = new(0, 1);
    private UpdateState _state = UpdateState.Idle;
    private UpdateRelease? _release;
    private string? _errorMessage;
    private string? _downloadedExePath;
    private double _progressPercent;
    private long _bytesReceived;
    private long? _bytesTotal;
    private DateTimeOffset? _lastCheckedUtc;
    private CancellationTokenSource? _downloadCts;
    private bool _started;
    private bool _disposed;
    private int _lastIntervalMinutes;
    private UpdateInstallMode _lastMode;
    private bool _lastIncludeBeta;

    public event Action? StateChanged;

    public UpdateManager(TransferCoordinator coordinator, string profileDirectory)
    {
        _coordinator = coordinator;
        _lastIntervalMinutes = coordinator.UpdateCheckIntervalMinutes;
        _lastMode = coordinator.UpdateMode;
        _lastIncludeBeta = coordinator.IncludeBetaUpdates;
        _updatesDirectory = Path.Combine(profileDirectory, "updates");
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(UpdateManager).Assembly.GetName().Version ?? new Version(1, 0, 0);
        Uri? apiBase = null;
        var overrideText = Environment.GetEnvironmentVariable("RYADOM_UPDATE_API_BASE");
        if (!string.IsNullOrWhiteSpace(overrideText) && Uri.TryCreate(overrideText, UriKind.Absolute, out var parsed))
        {
            apiBase = parsed;
        }

        _service = new UpdateService(_http, version, apiBase);
        _coordinator.ConfigChanged += Coordinator_ConfigChanged;
    }

    public UpdateState State { get { lock (_gate) { return _state; } } }
    public UpdateRelease? Release { get { lock (_gate) { return _release; } } }
    public string? ErrorMessage { get { lock (_gate) { return _errorMessage; } } }
    public string? DownloadedExePath { get { lock (_gate) { return _downloadedExePath; } } }
    public double ProgressPercent { get { lock (_gate) { return _progressPercent; } } }
    public long BytesReceived { get { lock (_gate) { return _bytesReceived; } } }
    public long? BytesTotal { get { lock (_gate) { return _bytesTotal; } } }
    public DateTimeOffset? LastCheckedUtc { get { lock (_gate) { return _lastCheckedUtc; } } }
    public string CurrentVersionText => UpdateService.FormatVersion(_service.CurrentVersion);
    public bool IsAutomatic => _coordinator.UpdateMode == UpdateInstallMode.Automatic;
    public bool AutoDownload => _coordinator.UpdateMode != UpdateInstallMode.Manual;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        _ = RunCheckLoopAsync();
    }

    private async Task RunCheckLoopAsync()
    {
        var token = _lifetime.Token;
        try
        {
            await Task.Delay(InitialDelay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!token.IsCancellationRequested)
        {
            await CheckAsync(false).ConfigureAwait(false);
            try
            {
                var minutes = Math.Clamp(_coordinator.UpdateCheckIntervalMinutes, 1, 10080);
                await WaitForNextCheckAsync(TimeSpan.FromMinutes(minutes), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var signalTask = _rescheduleSignal.WaitAsync(linked.Token);
        var delayTask = Task.Delay(interval, linked.Token);
        await Task.WhenAny(signalTask, delayTask).ConfigureAwait(false);
        linked.Cancel();
        try
        {
            await Task.WhenAll(signalTask, delayTask).ConfigureAwait(false);
        }
        catch
        {
        }

        token.ThrowIfCancellationRequested();
    }

    private void SignalReschedule()
    {
        try
        {
            if (_rescheduleSignal.CurrentCount == 0)
            {
                _rescheduleSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Checks GitHub Releases for a newer version. Never throws.</summary>
    public async Task CheckAsync(bool userInitiated)
    {
        var lifetime = _lifetime.Token;
        try
        {
            await _checkGate.WaitAsync(lifetime).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                // Don't lose an already found update or an in-flight download because of
                // a manual "check again" click.
                if (_state is not (UpdateState.Idle or UpdateState.UpToDate or UpdateState.CheckFailed))
                {
                    return;
                }

                _state = UpdateState.Checking;
                _errorMessage = null;
            }

            RaiseStateChanged();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                timeout.CancelAfter(CheckTimeout);
                var release = _coordinator.IncludeBetaUpdates
                    ? await _service.CheckLatestIncludingPrereleasesAsync(timeout.Token).ConfigureAwait(false)
                    : await _service.CheckLatestAsync(timeout.Token).ConfigureAwait(false);
                var startDownload = false;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _lastCheckedUtc = DateTimeOffset.UtcNow;
                    if (release is null)
                    {
                        _release = null;
                        _downloadedExePath = null;
                        _state = UpdateState.UpToDate;
                    }
                    else
                    {
                        _release = release;
                        _downloadedExePath = null;
                        _progressPercent = 0;
                        _bytesReceived = 0;
                        _bytesTotal = null;
                        _state = UpdateState.Available;
                        startDownload = _coordinator.UpdateMode != UpdateInstallMode.Manual;
                    }
                }

                RaiseStateChanged();
                if (startDownload)
                {
                    _ = DownloadAsync();
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _lastCheckedUtc = DateTimeOffset.UtcNow;
                    _errorMessage = FriendlyCheckError(ex);
                    _state = UpdateState.CheckFailed;
                }

                RaiseStateChanged();
            }
        }
        finally
        {
            _checkGate.Release();
        }
    }

    /// <summary>Starts (or retries) downloading and verifying the available update. Never throws.</summary>
    public async Task DownloadAsync()
    {
        if (_disposed || !_downloadGate.Wait(0))
        {
            return;
        }

        CancellationTokenSource? cts = null;
        try
        {
            UpdateRelease? release;
            lock (_gate)
            {
                if (_disposed || _release is null ||
                    _state is not (UpdateState.Available or UpdateState.DownloadFailed or UpdateState.CheckFailed))
                {
                    return;
                }

                release = _release;
                _errorMessage = null;
                _downloadedExePath = null;
                _progressPercent = 0;
                _bytesReceived = 0;
                _bytesTotal = null;
                _state = UpdateState.Downloading;
                cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _downloadCts = cts;
            }

            RaiseStateChanged();
            try
            {
                Directory.CreateDirectory(_updatesDirectory);
                CleanupOldDownloads(release.DisplayVersion);
                var progress = new Progress<UpdateDownloadProgress>(p => UpdateDownloadProgress(release, p));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                timeout.CancelAfter(DownloadTimeout);
                var path = await _service
                    .DownloadVerifiedExecutableAsync(release, _updatesDirectory, progress, timeout.Token)
                    .ConfigureAwait(false);
                lock (_gate)
                {
                    if (_disposed || !ReferenceEquals(_release, release))
                    {
                        return;
                    }

                    _downloadedExePath = path;
                    _progressPercent = 100;
                    _bytesReceived = new FileInfo(path).Length;
                    _bytesTotal = _bytesReceived;
                    _state = UpdateState.Ready;
                }

                RaiseStateChanged();
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_state == UpdateState.Downloading)
                    {
                        if (_coordinator.UpdateMode != UpdateInstallMode.Manual)
                        {
                            _state = UpdateState.DownloadFailed;
                            _errorMessage = "Загрузка обновления отменена.";
                        }
                        else
                        {
                            _state = UpdateState.Available;
                        }

                        _progressPercent = 0;
                    }
                }

                RaiseStateChanged();
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_state == UpdateState.Downloading)
                    {
                        _state = UpdateState.DownloadFailed;
                        _errorMessage = FriendlyDownloadError(ex);
                        _progressPercent = 0;
                    }
                }

                RaiseStateChanged();
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_downloadCts, cts))
                {
                    _downloadCts = null;
                }
            }

            cts?.Dispose();
            _downloadGate.Release();
        }
    }

    public void MarkApplying()
    {
        lock (_gate)
        {
            if (_state == UpdateState.Ready)
            {
                _state = UpdateState.Applying;
            }
        }

        RaiseStateChanged();
    }

    private void Coordinator_ConfigChanged()
    {
        var startDownload = false;
        var reschedule = false;
        CancellationTokenSource? cancelDownload = null;
        var modeChanged = false;
        var resetReadyToAvailable = false;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var mode = _coordinator.UpdateMode;
            var autoDownload = mode != UpdateInstallMode.Manual;
            modeChanged = _lastMode != mode;
            _lastMode = mode;
            var intervalMinutes = _coordinator.UpdateCheckIntervalMinutes;
            if (_lastIntervalMinutes != intervalMinutes)
            {
                _lastIntervalMinutes = intervalMinutes;
                reschedule = _started;
            }

            var includeBeta = _coordinator.IncludeBetaUpdates;
            if (_lastIncludeBeta != includeBeta)
            {
                _lastIncludeBeta = includeBeta;
                reschedule = _started;
            }

            if (autoDownload && _state == UpdateState.Available && _release is not null)
            {
                startDownload = true;
            }

            if (mode == UpdateInstallMode.Manual && _state == UpdateState.Downloading)
            {
                cancelDownload = _downloadCts;
            }
            else if (mode == UpdateInstallMode.Manual &&
                     _state is UpdateState.Ready or UpdateState.DownloadFailed)
            {
                _state = UpdateState.Available;
                _downloadedExePath = null;
                _progressPercent = 0;
                _bytesReceived = 0;
                _bytesTotal = null;
                _errorMessage = null;
                resetReadyToAvailable = true;
            }
        }

        if (cancelDownload is not null)
        {
            try
            {
                cancelDownload.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (startDownload)
        {
            _ = DownloadAsync();
        }

        if (reschedule)
        {
            SignalReschedule();
        }

        if (modeChanged || resetReadyToAvailable)
        {
            RaiseStateChanged();
        }
    }

    private void UpdateDownloadProgress(UpdateRelease release, UpdateDownloadProgress progress)
    {
        var changed = false;
        lock (_gate)
        {
            if (_state != UpdateState.Downloading || !ReferenceEquals(_release, release))
            {
                return;
            }

            var percent = progress.Percent;
            if (Math.Abs(percent - _progressPercent) >= 0.05 ||
                progress.BytesReceived != _bytesReceived)
            {
                _progressPercent = percent;
                _bytesReceived = progress.BytesReceived;
                _bytesTotal = progress.TotalBytes;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    private void CleanupOldDownloads(string keepVersion)
    {
        try
        {
            if (!Directory.Exists(_updatesDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(_updatesDirectory))
            {
                var name = Path.GetFileName(file);
                var isKeep = name.StartsWith($"Ryadom-{keepVersion}", StringComparison.OrdinalIgnoreCase) &&
                             name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                if (!isKeep)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static string FriendlyCheckError(Exception ex) => ex switch
    {
        UpdateCheckException => ex.Message,
        HttpRequestException => "Не удалось связаться с GitHub. Проверьте подключение к интернету.",
        _ => "Не удалось проверить обновления. Попробуйте ещё раз позже."
    };

    private static string FriendlyDownloadError(Exception ex) => ex switch
    {
        UpdateCheckException => ex.Message,
        InvalidDataException => ex.Message,
        InvalidOperationException => ex.Message,
        HttpRequestException => "Не удалось скачать обновление. Проверьте подключение к интернету.",
        UnauthorizedAccessException => "Нет доступа для сохранения обновления на диск.",
        IOException => "Не удалось сохранить обновление на диск.",
        _ => "Не удалось скачать обновление. Попробуйте ещё раз."
    };

    private void RaiseStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? downloadCts;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            downloadCts = _downloadCts;
        }

        _coordinator.ConfigChanged -= Coordinator_ConfigChanged;
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
        }

        try
        {
            downloadCts?.Cancel();
        }
        catch
        {
        }

        _http.Dispose();
    }
}
