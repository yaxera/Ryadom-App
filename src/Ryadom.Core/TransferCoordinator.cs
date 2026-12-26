using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ryadom.Core;

public sealed class TransferCoordinator : IDisposable
{
    private const string TempFolderName = ".ryadom-temp";
    private const int ChunkSize = 128 * 1024;

    private sealed class TransferState
    {
        public string Id { get; init; } = "";
        public TransferDirection Direction { get; init; }
        public string PeerId { get; init; } = "";
        public string PeerName { get; init; } = "";
        public IReadOnlyList<TransferFile> Files { get; init; } = Array.Empty<TransferFile>();
        public long TotalBytes { get; init; }
        public long BytesTransferred { get; set; }
        public TransferStatus Status { get; set; }
        public string? Message { get; set; }
        public string? SavedFolder { get; set; }
        public IReadOnlyList<string> LocalFilePaths { get; set; } = Array.Empty<string>();
        public DateTimeOffset StartedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }

    private sealed class ActiveTransfer
    {
        public CancellationTokenSource Cts { get; init; } = null!;
        public TcpClient? Client { get; set; }
    }

    private sealed record ConsentDecision(bool Accept, bool Remember, bool TimedOut);
    private sealed record FinalFrame(string Type, string? Message, string? SavedFolder);
    private sealed record CommitResult(string SavedFolder, IReadOnlyList<string> SavedFiles);

    private sealed class IntegrityException : IOException
    {
        public IntegrityException(string message) : base(message)
        {
        }
    }

    private sealed class FileChangedException : IOException
    {
        public FileChangedException(string message) : base(message)
        {
        }
    }

    private readonly ConfigStore _store;
    private readonly CoordinatorOptions _options;
    private readonly object _sync = new();
    private readonly object _destinationLock = new();
    private readonly Dictionary<string, TransferState> _transfers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ActiveTransfer> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TaskCompletionSource<ConsentDecision>> _pendingConsents = new(StringComparer.OrdinalIgnoreCase);
    private readonly AppConfig _config;
    private readonly string _publicKeyBase64;
    private readonly CancellationTokenSource _lifetime = new();
    private TcpListener? _listener;
    private DiscoveryService? _discovery;
    private Task? _acceptLoop;
    private int _tcpPort;
    private int _udpPort;
    private string _localIpAddress = "";
    private bool _started;
    private bool _disposed;

    public event Action<IReadOnlyList<PeerInfo>>? PeersChanged;
    public event Action<TransferSnapshot>? TransfersChanged;
    public event Action<OfferRequest>? OfferReceived;
    public event Action? ConfigChanged;

    public TransferCoordinator(ConfigStore store, CoordinatorOptions? options = null)
    {
        _store = store;
        _options = options ?? new CoordinatorOptions();
        _config = _store.LoadOrCreate();
        _tcpPort = _options.TcpPortOverride ?? _config.TcpPort;
        _udpPort = _options.UdpPortOverride ?? _config.UdpPort;
        _publicKeyBase64 = IdentityCrypto.GetPublicKeyBase64(_config.PrivateKey);
    }

    public string DeviceId => _config.DeviceId;
    public string DisplayName { get { lock (_sync) { return _config.DisplayName; } } }
    public string ReceiveFolder { get { lock (_sync) { return _config.ReceiveFolder; } } }
    public UpdateInstallMode UpdateMode { get { lock (_sync) { return _config.UpdateMode; } } }
    public bool AlwaysMinimizeToTray { get { lock (_sync) { return _config.AlwaysMinimizeToTray; } } }
    public bool PlayNotificationSounds { get { lock (_sync) { return _config.PlayNotificationSounds; } } }
    public AppLanguage Language { get { lock (_sync) { return _config.Language; } } }
    public bool LanguageChosen { get { lock (_sync) { return _config.LanguageChosen; } } }
    public int TcpPort { get { lock (_sync) { return _tcpPort; } } }
    public int UdpPort { get { lock (_sync) { return _udpPort; } } }
    public int ConfiguredTcpPort { get { lock (_sync) { return _config.TcpPort; } } }
    public int ConfiguredUdpPort { get { lock (_sync) { return _config.UdpPort; } } }
    public int PhoneServerPort { get { lock (_sync) { return _config.PhoneServerPort; } } }
    public int UpdateCheckIntervalMinutes { get { lock (_sync) { return _config.UpdateCheckIntervalMinutes; } } }
    public bool IncludeBetaUpdates { get { lock (_sync) { return _config.IncludeBetaUpdates; } } }
    public string LocalIpAddress => _localIpAddress;

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TransferCoordinator));
            }

            if (_started)
            {
                return;
            }
        }

        try
        {
            var root = Path.GetFullPath(_config.ReceiveFolder);
            Directory.CreateDirectory(root);

            var desiredTcpPort = _options.TcpPortOverride ?? _config.TcpPort;
            var listener = new TcpListener(IPAddress.Any, desiredTcpPort);
            try
            {
                listener.Start(64);
            }
            catch (SocketException) when (desiredTcpPort != 0)
            {
                // Don't make the user configure ports: pick a free one and announce it via discovery.
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start(64);
            }

            _listener = listener;
            _tcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _udpPort = _options.UdpPortOverride ?? _config.UdpPort;
            _localIpAddress = NetworkInfo.GetPrimaryLocalIpv4();

            var discovery = new DiscoveryService(
                _config.DeviceId,
                _config.DisplayName,
                _publicKeyBase64,
                _tcpPort,
                _udpPort,
                _options.ExtraDiscoveryTargets,
                _options.AnnounceInterval,
                _options.PeerTimeout,
                _options.EnableSubnetProbes);
            discovery.PeersChanged += OnDiscoveryPeersChanged;
            _discovery = discovery;

            try
            {
                discovery.Start();
            }
            catch (Exception ex)
            {
                discovery.PeersChanged -= OnDiscoveryPeersChanged;
                discovery.Dispose();
                _discovery = null;
                listener.Stop();
                _listener = null;
                throw new InvalidOperationException(
                    $"Не удалось начать поиск компьютеров в сети (UDP-порт {_udpPort}). " +
                    "Возможно, порт занят другой программой.", ex);
            }

            _acceptLoop = Task.Run(() => AcceptLoopAsync(_lifetime.Token));
            lock (_sync)
            {
                _started = true;
            }
        }
        catch
        {
            _listener?.Stop();
            _listener = null;
            _discovery?.Dispose();
            _discovery = null;
            throw;
        }
    }

    public IReadOnlyList<PeerInfo> GetPeers() => _discovery?.GetPeersSnapshot() ?? Array.Empty<PeerInfo>();

    public bool TryGetPeer(string id, out PeerInfo? peer)
    {
        if (_discovery is not null)
        {
            return _discovery.TryGetPeer(id, out peer);
        }

        peer = null;
        return false;
    }

    public IReadOnlyList<TrustedDevice> GetTrustedDevices()
    {
        lock (_sync)
        {
            return _config.TrustedDevices
                .Select(d => new TrustedDevice
                {
                    DeviceId = d.DeviceId,
                    Name = d.Name,
                    AddedAtUtc = d.AddedAtUtc,
                    DeviceType = d.DeviceType
                })
                .ToList();
        }
    }

    public IReadOnlyList<TransferSnapshot> GetTransferSnapshots()
    {
        lock (_sync)
        {
            return _transfers.Values
                .OrderByDescending(t => t.StartedAtUtc)
                .Select(ToSnapshot)
                .ToList();
        }
    }

    public void AnnounceNow() => _discovery?.AnnounceNow();

    public void SetUpdateMode(UpdateInstallMode mode)
    {
        if (!Enum.IsDefined(typeof(UpdateInstallMode), mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        lock (_sync)
        {
            if (_config.UpdateMode == mode)
            {
                return;
            }

            var previous = _config.UpdateMode;
            _config.UpdateMode = mode;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.UpdateMode = previous;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetAlwaysMinimizeToTray(bool always)
    {
        lock (_sync)
        {
            if (_config.AlwaysMinimizeToTray == always)
            {
                return;
            }

            _config.AlwaysMinimizeToTray = always;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.AlwaysMinimizeToTray = !always;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetPlayNotificationSounds(bool playSounds)
    {
        lock (_sync)
        {
            if (_config.PlayNotificationSounds == playSounds)
            {
                return;
            }

            _config.PlayNotificationSounds = playSounds;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.PlayNotificationSounds = !playSounds;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetUpdateCheckIntervalMinutes(int minutes)
    {
        if (minutes is < 1 or > 10080)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes));
        }

        lock (_sync)
        {
            if (_config.UpdateCheckIntervalMinutes == minutes)
            {
                return;
            }

            var previous = _config.UpdateCheckIntervalMinutes;
            _config.UpdateCheckIntervalMinutes = minutes;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.UpdateCheckIntervalMinutes = previous;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetIncludeBetaUpdates(bool include)
    {
        lock (_sync)
        {
            if (_config.IncludeBetaUpdates == include)
            {
                return;
            }

            _config.IncludeBetaUpdates = include;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.IncludeBetaUpdates = !include;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetPorts(int udpPort, int tcpPort, int phoneServerPort)
    {
        if (udpPort is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(udpPort));
        }

        if (tcpPort is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(tcpPort));
        }

        if (phoneServerPort is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(phoneServerPort));
        }

        if (phoneServerPort == tcpPort)
        {
            throw new ArgumentException("Порт сервера телефона не должен совпадать с портом передачи.");
        }

        lock (_sync)
        {
            if (_config.UdpPort == udpPort &&
                _config.TcpPort == tcpPort &&
                _config.PhoneServerPort == phoneServerPort)
            {
                return;
            }

            var previousUdp = _config.UdpPort;
            var previousTcp = _config.TcpPort;
            var previousPhone = _config.PhoneServerPort;
            _config.UdpPort = udpPort;
            _config.TcpPort = tcpPort;
            _config.PhoneServerPort = phoneServerPort;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.UdpPort = previousUdp;
                _config.TcpPort = previousTcp;
                _config.PhoneServerPort = previousPhone;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetLanguage(AppLanguage language)
    {
        lock (_sync)
        {
            if (_config.Language == language && _config.LanguageChosen)
            {
                return;
            }

            var previousLanguage = _config.Language;
            var previousChosen = _config.LanguageChosen;
            _config.Language = language;
            _config.LanguageChosen = true;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.Language = previousLanguage;
                _config.LanguageChosen = previousChosen;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void SetTrusted(string peerId, string peerName, bool trusted)
    {
        if (!IsValidDeviceId(peerId))
        {
            throw new ArgumentException("Некорректный идентификатор компьютера.", nameof(peerId));
        }

        List<TrustedDevice> backup;
        var currentDeviceType = GetPeers()
            .FirstOrDefault(peer => string.Equals(peer.Id, peerId, StringComparison.OrdinalIgnoreCase))
            ?.DeviceType;
        lock (_sync)
        {
            backup = CloneTrusted(_config.TrustedDevices);
            var cleanName = ConfigStore.SanitizeDisplayName(peerName, "Компьютер");
            if (trusted)
            {
                var existing = _config.TrustedDevices.FirstOrDefault(
                    d => string.Equals(d.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    _config.TrustedDevices.Add(new TrustedDevice
                    {
                        DeviceId = peerId.ToLowerInvariant(),
                        Name = cleanName,
                        AddedAtUtc = DateTimeOffset.UtcNow,
                        DeviceType = currentDeviceType ?? "desktop"
                    });
                }
                else
                {
                    existing.Name = cleanName;
                    if (currentDeviceType is not null)
                    {
                        existing.DeviceType = currentDeviceType;
                    }
                }
            }
            else
            {
                _config.TrustedDevices.RemoveAll(
                    d => string.Equals(d.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
            }

            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.TrustedDevices = backup;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public void UpdateDisplayName(string name)
    {
        var cleaned = ConfigStore.SanitizeDisplayName(name, "");
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            throw new ArgumentException("Имя компьютера не может быть пустым.", nameof(name));
        }

        string oldName;
        lock (_sync)
        {
            oldName = _config.DisplayName;
            if (oldName == cleaned)
            {
                return;
            }

            _config.DisplayName = cleaned;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.DisplayName = oldName;
                throw;
            }

            _discovery?.UpdateSelf(cleaned, _tcpPort);
        }

        RaiseConfigChanged();
        _discovery?.AnnounceNow();
    }

    public void SetReceiveFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new ArgumentException("Выберите папку для сохранения файлов.", nameof(folder));
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(folder);
        }
        catch (Exception ex)
        {
            throw new ArgumentException("Некорректный путь к папке.", nameof(folder), ex);
        }

        Directory.CreateDirectory(fullPath);
        var probe = Path.Combine(fullPath, $".ryadom-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("В выбранную папку нельзя записывать файлы.", ex);
        }

        string oldFolder;
        lock (_sync)
        {
            oldFolder = _config.ReceiveFolder;
            if (string.Equals(Path.GetFullPath(oldFolder), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _config.ReceiveFolder = fullPath;
            try
            {
                _store.Save(_config);
            }
            catch
            {
                _config.ReceiveFolder = oldFolder;
                throw;
            }
        }

        RaiseConfigChanged();
    }

    public string BeginSend(string peerId, IReadOnlyList<SendSource> sources)
    {
        if (sources is null || sources.Count == 0)
        {
            throw new ArgumentException("Не выбрано ни одного файла.", nameof(sources));
        }

        if (sources.Count > Wire.MaxFiles)
        {
            throw new InvalidOperationException($"За одну передачу можно отправить не более {Wire.MaxFiles:N0} файлов.");
        }

        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TransferCoordinator));
            }

            if (!_started)
            {
                throw new InvalidOperationException("Приложение ещё не запущено.");
            }
        }

        if (_discovery is null || !_discovery.TryGetPeer(peerId, out var peer) || peer is null)
        {
            throw new InvalidOperationException("Компьютер не найден в сети.");
        }

        if (!peer.IsOnline)
        {
            throw new InvalidOperationException($"{peer.Name} сейчас не в сети.");
        }

        var files = new List<TransferFile>(sources.Count);
        long total = 0;
        try
        {
            foreach (var source in sources)
            {
                if (source.Size < 0)
                {
                    throw new InvalidDataException("Некорректный размер файла.");
                }

                var normalized = NormalizeRelativePath(source.RelativePath);
                if (string.IsNullOrWhiteSpace(source.SourcePath) || !File.Exists(source.SourcePath))
                {
                    throw new FileNotFoundException($"Файл «{Path.GetFileName(source.SourcePath)}» больше не найден.");
                }

                files.Add(new TransferFile { RelativePath = normalized, Size = source.Size });
                total = checked(total + source.Size);
            }
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("Слишком большой суммарный размер файлов.");
        }

        var id = Guid.NewGuid().ToString("N");
        string senderId;
        string senderName;
        string privateKey;
        lock (_sync)
        {
            senderId = _config.DeviceId;
            senderName = _config.DisplayName;
            privateKey = _config.PrivateKey;
        }

        var payload = IdentityCrypto.BuildOfferPayload(id, senderId, senderName, files);
        var signature = IdentityCrypto.Sign(privateKey, payload);
        var offer = new OfferFrame
        {
            Type = "offer",
            App = "ryadom",
            Protocol = Wire.Version,
            TransferId = id,
            SenderId = senderId,
            SenderName = senderName,
            SenderPublicKey = _publicKeyBase64,
            Files = files,
            TotalSize = total,
            Signature = signature
        };

        var now = DateTimeOffset.UtcNow;
        var sourcePaths = sources.Select(s => s.SourcePath).ToArray();
        var state = new TransferState
        {
            Id = id,
            Direction = TransferDirection.Outgoing,
            PeerId = peer.Id,
            PeerName = peer.Name,
            Files = files,
            LocalFilePaths = sourcePaths,
            TotalBytes = total,
            Status = TransferStatus.Waiting,
            StartedAtUtc = now,
            UpdatedAtUtc = now
        };
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        TransferSnapshot snapshot;
        lock (_sync)
        {
            _transfers[id] = state;
            _active[id] = new ActiveTransfer { Cts = cts };
            snapshot = ToSnapshot(state);
        }

        EmitTransfer(snapshot);

        _ = Task.Run(async () =>
        {
            try
            {
                await RunSendAsync(id, peer, files, sourcePaths, offer, cts).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                FinishTransfer(id, TransferStatus.Failed, FriendlySendError(ex));
                Debug.WriteLine($"Send failed: {ex}");
            }
            finally
            {
                UnregisterActive(id, cts);
            }
        });

        return id;
    }

    public void CancelTransfer(string transferId)
    {
        TransferSnapshot? snapshot = null;
        ActiveTransfer? active = null;
        lock (_sync)
        {
            if (!_transfers.TryGetValue(transferId, out var state) ||
                state.Status is not (TransferStatus.Waiting or TransferStatus.Active))
            {
                return;
            }

            if (state.Direction == TransferDirection.Incoming && state.Status == TransferStatus.Waiting)
            {
                return; // The consent dialog owns this decision.
            }

            state.Status = TransferStatus.Canceled;
            state.Message = state.Direction == TransferDirection.Outgoing
                ? "Передача отменена."
                : "Приём отменён.";
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            snapshot = ToSnapshot(state);
            _active.TryGetValue(transferId, out active);
        }

        if (active is not null)
        {
            try
            {
                active.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            var client = active.Client;
            if (client is not null)
            {
                // Give the peer handler a moment to send its cancel frame, then make sure
                // pending socket operations cannot hang.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    try
                    {
                        client.Close();
                    }
                    catch
                    {
                    }
                });
            }
        }

        EmitTransfer(snapshot);
    }

    public bool RespondToOffer(string transferId, bool accept, bool remember)
    {
        TaskCompletionSource<ConsentDecision>? completion;
        OfferRequest? request = null;
        lock (_sync)
        {
            if (!_pendingConsents.TryGetValue(transferId, out completion))
            {
                return false;
            }

            var state = _transfers.Values.FirstOrDefault(t => t.Id == transferId);
            if (state is not null)
            {
                request = new OfferRequest(
                    state.Id,
                    state.PeerId,
                    state.PeerName,
                    "",
                    state.Files,
                    state.TotalBytes,
                    state.StartedAtUtc);
            }
        }

        if (accept && remember && request is not null)
        {
            try
            {
                SetTrusted(request.SenderId, request.SenderName, true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not remember trusted device: {ex}");
            }
        }

        return completion.TrySetResult(new ConsentDecision(accept, remember && accept, false));
    }

    private async Task RunSendAsync(
        string id,
        PeerInfo peer,
        IReadOnlyList<TransferFile> files,
        IReadOnlyList<string> sourcePaths,
        OfferFrame offer,
        CancellationTokenSource cts)
    {
        TcpClient? client = null;
        Task? readerTask = null;
        CancellationTokenSource? readerCts = null;
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        var token = cts.Token;

        try
        {
            client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            SetActiveClient(id, cts, client);

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    await client.ConnectAsync(peer.IpAddress, peer.TcpPort, connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new IOException("Не удалось подключиться к получателю. Проверьте, что он в сети и разрешил «Рядом» в брандмауэре.");
                }
            }

            var stream = client.GetStream();
            await Wire.WriteAsync(stream, offer, token).ConfigureAwait(false);

            FinalFrame? reply;
            using (var response = await Wire.ReadAsync(stream, Wire.MaxControlBytes, token).ConfigureAwait(false))
            {
                var root = response.RootElement;
                var type = Wire.MessageType(root);
                reply = new FinalFrame(type ?? "", Wire.OptionalString(root, "message"), Wire.OptionalString(root, "savedFolder"));
            }

            if (reply.Type == "decline")
            {
                FinishTransfer(id, TransferStatus.Declined, reply.Message ?? "Получатель отклонил передачу.");
                return;
            }

            if (reply.Type == "error")
            {
                FinishTransfer(id, TransferStatus.Failed, reply.Message ?? "Получатель не смог принять файлы.");
                return;
            }

            if (reply.Type != "accept")
            {
                FinishTransfer(id, TransferStatus.Failed, "Неожиданный ответ получателя.");
                return;
            }

            ActivateTransfer(id);

            var finalTcs = new TaskCompletionSource<FinalFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            readerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            readerTask = ReadReceiverLoopAsync(stream, id, finalTcs, readerCts.Token);

            var hashes = new List<string>(files.Count);
            for (var i = 0; i < files.Count; i++)
            {
                FileStream fileStream;
                try
                {
                    fileStream = new FileStream(
                        sourcePaths[i],
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        ChunkSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
                catch (FileNotFoundException)
                {
                    throw new FileNotFoundException($"Файл «{Path.GetFileName(sourcePaths[i])}» больше не найден.", sourcePaths[i]);
                }
                catch (DirectoryNotFoundException)
                {
                    throw new FileNotFoundException($"Файл «{Path.GetFileName(sourcePaths[i])}» больше не найден.", sourcePaths[i]);
                }

                using (fileStream)
                {
                    if (fileStream.Length != files[i].Size)
                    {
                        throw new FileChangedException($"Файл «{Path.GetFileName(sourcePaths[i])}» изменился после добавления. Добавьте его заново.");
                    }

                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var remaining = files[i].Size;
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(buffer.Length, remaining);
                        var read = await fileStream.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            throw new FileChangedException($"Файл «{Path.GetFileName(sourcePaths[i])}» изменился во время передачи.");
                        }

                        await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, read);
                        remaining -= read;
                    }

                    hashes.Add(Convert.ToHexString(hasher.GetHashAndReset()));
                }
            }

            await Wire.WriteAsync(stream, new FinishFrame { Type = "finish", Hashes = hashes }, token).ConfigureAwait(false);

            FinalFrame finalFrame;
            try
            {
                finalFrame = await finalTcs.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (IOException) when (finalTcs.Task.IsCompletedSuccessfully)
            {
                finalFrame = finalTcs.Task.Result;
            }

            ApplyFinalFrame(id, finalFrame);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            FinishTransfer(id, TransferStatus.Canceled, "Передача отменена.");
        }
        catch (OperationCanceledException)
        {
            FinishTransfer(id, TransferStatus.Failed, "Истекло время ожидания.");
        }
        catch (FileChangedException ex)
        {
            FinishTransfer(id, TransferStatus.Failed, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            FinishTransfer(id, TransferStatus.Failed, ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            FinishTransfer(id, TransferStatus.Failed, "Нет доступа к одному из файлов.");
        }
        catch (IOException ex)
        {
            FinishTransfer(id, TransferStatus.Failed,
                "Связь с получателем прервалась. Проверьте, что компьютеры всё ещё в сети.");
            Debug.WriteLine($"Transfer I/O error: {ex}");
        }
        catch (SocketException ex)
        {
            FinishTransfer(id, TransferStatus.Failed,
                "Не удалось подключиться к получателю. Проверьте, что он в сети.");
            Debug.WriteLine($"Transfer socket error: {ex}");
        }
        finally
        {
            try
            {
                readerCts?.Cancel();
            }
            catch
            {
            }

            if (readerTask is not null)
            {
                try
                {
                    await readerTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            readerCts?.Dispose();
            try
            {
                client?.Dispose();
            }
            catch
            {
            }

            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ReadReceiverLoopAsync(
        NetworkStream stream,
        string transferId,
        TaskCompletionSource<FinalFrame> finalTcs,
        CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var doc = await Wire.ReadAsync(stream, Wire.MaxControlBytes, token).ConfigureAwait(false);
                var root = doc.RootElement;
                var type = Wire.MessageType(root);
                switch (type)
                {
                    case "progress":
                        if (root.TryGetProperty("bytes", out var bytesElement) &&
                            bytesElement.TryGetInt64(out var bytes))
                        {
                            UpdateProgress(transferId, bytes);
                        }

                        break;
                    case "complete":
                        finalTcs.TrySetResult(new FinalFrame(
                            "complete",
                            null,
                            Wire.OptionalString(root, "savedFolder")));
                        return;
                    case "error":
                        finalTcs.TrySetResult(new FinalFrame(
                            "error",
                            Wire.OptionalString(root, "message"),
                            null));
                        return;
                    case "decline":
                        finalTcs.TrySetResult(new FinalFrame(
                            "decline",
                            Wire.OptionalString(root, "message"),
                            null));
                        return;
                    case "cancel":
                        finalTcs.TrySetResult(new FinalFrame(
                            "cancel",
                            Wire.OptionalString(root, "message"),
                            null));
                        return;
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            finalTcs.TrySetCanceled(ex.CancellationToken);
        }
        catch (Exception ex)
        {
            finalTcs.TrySetException(ex);
        }
    }

    private void ApplyFinalFrame(string id, FinalFrame frame)
    {
        switch (frame.Type)
        {
            case "complete":
                FinishTransfer(id, TransferStatus.Completed, null, frame.SavedFolder ?? "");
                break;
            case "cancel":
                FinishTransfer(id, TransferStatus.Canceled, frame.Message ?? "Получатель отменил передачу.");
                break;
            case "decline":
                FinishTransfer(id, TransferStatus.Declined, frame.Message ?? "Получатель отклонил передачу.");
                break;
            case "error":
                FinishTransfer(id, TransferStatus.Failed, frame.Message ?? "Получатель не смог принять файлы.");
                break;
            default:
                FinishTransfer(id, TransferStatus.Failed, "Получатель прислал неожиданный ответ.");
                break;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(40, token).ConfigureAwait(false);
                continue;
            }

            client.NoDelay = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleIncomingAsync(client, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Incoming handler error: {ex}");
                }
                finally
                {
                    client.Dispose();
                }
            });
        }
    }

    private async Task HandleIncomingAsync(TcpClient client, CancellationToken lifetime)
    {
        using var stream = client.GetStream();
        string? transferId = null;
        string? tempDir = null;
        CancellationTokenSource? activeCts = null;
        try
        {
            OfferFrame offer;
            using (var doc = await Wire.ReadAsync(stream, Wire.MaxOfferBytes, lifetime).ConfigureAwait(false))
            {
                var root = doc.RootElement;
                var messageType = Wire.MessageType(root);
                if (messageType == "discover")
                {
                    await TrySendAsync(stream, new
                    {
                        type = "discover-reply",
                        app = "ryadom",
                        protocol = Wire.Version,
                        id = _config.DeviceId.ToLowerInvariant(),
                        name = _config.DisplayName,
                        publicKey = _publicKeyBase64,
                        tcpPort = _tcpPort,
                        deviceType = OperatingSystem.IsAndroid() ? "phone" : "desktop"
                    }, lifetime).ConfigureAwait(false);
                    return;
                }

                if (messageType != "offer")
                {
                    await TrySendAsync(stream, new { type = "error", message = "Ожидалось предложение передачи." }, lifetime).ConfigureAwait(false);
                    return;
                }

                offer = root.Deserialize<OfferFrame>(Wire.Json)
                    ?? throw new InvalidDataException("Пустое предложение передачи.");
            }

            if (offer.Type != "offer" ||
                offer.App != "ryadom" ||
                offer.Protocol != Wire.Version ||
                !Guid.TryParseExact(offer.TransferId, "N", out _) ||
                !IsValidDeviceId(offer.SenderId) ||
                string.IsNullOrWhiteSpace(offer.SenderPublicKey) ||
                string.IsNullOrWhiteSpace(offer.Signature) ||
                offer.Signature.Length > 4096 ||
                offer.SenderName is null ||
                offer.SenderName.Length > 200)
            {
                await TrySendAsync(stream, new { type = "error", message = "Некорректное предложение передачи." }, lifetime).ConfigureAwait(false);
                return;
            }

            transferId = offer.TransferId.ToLowerInvariant();
            offer.SenderId = offer.SenderId.ToLowerInvariant();
            offer.TransferId = transferId;

            if (string.Equals(offer.SenderId, _config.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                await TrySendAsync(stream, new { type = "error", message = "Нельзя отправить файлы самому себе." }, lifetime).ConfigureAwait(false);
                return;
            }

            string fingerprint;
            try
            {
                fingerprint = IdentityCrypto.Fingerprint(Convert.FromBase64String(offer.SenderPublicKey));
            }
            catch (FormatException)
            {
                await TrySendAsync(stream, new { type = "error", message = "Некорректный ключ отправителя." }, lifetime).ConfigureAwait(false);
                return;
            }

            if (!string.Equals(fingerprint, offer.SenderId, StringComparison.OrdinalIgnoreCase))
            {
                await TrySendAsync(stream, new { type = "error", message = "Ключ не соответствует отправителю." }, lifetime).ConfigureAwait(false);
                return;
            }

            List<TransferFile> files;
            long total = 0;
            try
            {
                files = ValidateFiles(offer.Files);
                foreach (var file in files)
                {
                    total = checked(total + file.Size);
                }
            }
            catch (InvalidDataException ex)
            {
                await TrySendAsync(stream, new { type = "error", message = ex.Message }, lifetime).ConfigureAwait(false);
                return;
            }
            catch (OverflowException)
            {
                await TrySendAsync(stream, new { type = "error", message = "Слишком большой размер передачи." }, lifetime).ConfigureAwait(false);
                return;
            }

            if (offer.TotalSize != total)
            {
                await TrySendAsync(stream, new { type = "error", message = "Размер передачи не совпадает со списком файлов." }, lifetime).ConfigureAwait(false);
                return;
            }

            var payload = IdentityCrypto.BuildOfferPayload(offer.TransferId, offer.SenderId, offer.SenderName, files);
            if (!IdentityCrypto.Verify(offer.SenderPublicKey, payload, offer.Signature))
            {
                await TrySendAsync(stream, new { type = "error", message = "Подпись предложения недействительна." }, lifetime).ConfigureAwait(false);
                return;
            }

            var senderName = ConfigStore.SanitizeDisplayName(offer.SenderName, "Компьютер");
            if (senderName.Length == 0)
            {
                senderName = "Компьютер";
            }

            var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (remoteAddress is not null && remoteAddress.IsIPv4MappedToIPv6)
            {
                remoteAddress = remoteAddress.MapToIPv4();
            }

            var request = new OfferRequest(
                offer.TransferId,
                offer.SenderId,
                senderName,
                remoteAddress?.ToString() ?? "",
                files,
                total,
                DateTimeOffset.UtcNow);

            bool trusted;
            bool duplicate;
            lock (_sync)
            {
                trusted = _config.TrustedDevices.Any(
                    d => string.Equals(d.DeviceId, request.SenderId, StringComparison.OrdinalIgnoreCase));
                duplicate = _transfers.ContainsKey(transferId) || _pendingConsents.ContainsKey(transferId);
            }

            if (duplicate)
            {
                await TrySendAsync(stream, new { type = "error", message = "Передача с таким идентификатором уже идёт." }, lifetime).ConfigureAwait(false);
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (!trusted)
            {
                var waiting = new TransferState
                {
                    Id = transferId,
                    Direction = TransferDirection.Incoming,
                    PeerId = request.SenderId,
                    PeerName = request.SenderName,
                    Files = files,
                    TotalBytes = total,
                    Status = TransferStatus.Waiting,
                    StartedAtUtc = now,
                    UpdatedAtUtc = now
                };

                TransferSnapshot waitingSnapshot;
                lock (_sync)
                {
                    _transfers[transferId] = waiting;
                    waitingSnapshot = ToSnapshot(waiting);
                }

                EmitTransfer(waitingSnapshot);

                var decision = await WaitForConsentAsync(request, lifetime).ConfigureAwait(false);
                if (!decision.Accept)
                {
                    await TrySendAsync(stream, new
                    {
                        type = "decline",
                        message = decision.TimedOut ? "Время ожидания истекло." : "Получатель отклонил передачу."
                    }, lifetime).ConfigureAwait(false);
                    FinishTransfer(
                        transferId,
                        TransferStatus.Declined,
                        decision.TimedOut ? "Время ожидания истекло." : "Получатель отклонил передачу.");
                    return;
                }
            }

            string rootFolder;
            try
            {
                lock (_sync)
                {
                    rootFolder = Path.GetFullPath(_config.ReceiveFolder);
                }

                Directory.CreateDirectory(rootFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await TrySendAsync(stream, new
                {
                    type = "error",
                    message = "Не удалось открыть папку приёма на компьютере получателя."
                }, lifetime).ConfigureAwait(false);
                FinishTransfer(transferId, TransferStatus.Failed, "Не удалось открыть папку приёма.");
                Debug.WriteLine($"Receive folder error: {ex}");
                return;
            }

            if (!HasEnoughFreeSpace(rootFolder, total))
            {
                const string message = "На компьютере получателя недостаточно свободного места.";
                await TrySendAsync(stream, new { type = "error", message }, lifetime).ConfigureAwait(false);
                FinishTransfer(transferId, TransferStatus.Failed, message);
                return;
            }

            try
            {
                var tempRoot = Path.Combine(rootFolder, TempFolderName);
                Directory.CreateDirectory(tempRoot);
                try
                {
                    File.SetAttributes(tempRoot, File.GetAttributes(tempRoot) | FileAttributes.Hidden);
                }
                catch
                {
                }

                tempDir = Path.Combine(tempRoot, transferId);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }

                Directory.CreateDirectory(tempDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await TrySendAsync(stream, new
                {
                    type = "error",
                    message = "На компьютере получателя не удалось подготовить место для файлов."
                }, lifetime).ConfigureAwait(false);
                FinishTransfer(transferId, TransferStatus.Failed, "Не удалось подготовить место для файлов.");
                Debug.WriteLine($"Temp folder error: {ex}");
                return;
            }

            activeCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            TransferSnapshot activeSnapshot;
            lock (_sync)
            {
                if (!trusted)
                {
                    var state = _transfers[transferId];
                    state.Status = TransferStatus.Active;
                    state.Message = null;
                    state.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    _active[transferId] = new ActiveTransfer { Cts = activeCts, Client = client };
                    activeSnapshot = ToSnapshot(state);
                }
                else
                {
                    var state = new TransferState
                    {
                        Id = transferId,
                        Direction = TransferDirection.Incoming,
                        PeerId = request.SenderId,
                        PeerName = request.SenderName,
                        Files = files,
                        TotalBytes = total,
                        Status = TransferStatus.Active,
                        StartedAtUtc = now,
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    };
                    _transfers[transferId] = state;
                    _active[transferId] = new ActiveTransfer { Cts = activeCts, Client = client };
                    activeSnapshot = ToSnapshot(state);
                }
            }

            EmitTransfer(activeSnapshot);

            var token = activeCts.Token;
            await Wire.WriteAsync(stream, new { type = "accept" }, token).ConfigureAwait(false);

            var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
            try
            {
                var received = 0L;
                var hashes = new string[files.Count];
                var progressWatch = Stopwatch.StartNew();
                for (var i = 0; i < files.Count; i++)
                {
                    var entry = files[i];
                    var partPath = Path.Combine(tempDir, $"{i:D6}.part");
                    using var fileStream = new FileStream(
                        partPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        ChunkSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var remaining = entry.Size;
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(buffer.Length, remaining);
                        var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            throw new EndOfStreamException("Отправитель закрыл соединение.");
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, read);
                        remaining -= read;
                        received += read;

                        if (progressWatch.ElapsedMilliseconds >= 120 || received == total)
                        {
                            UpdateProgress(transferId, received);
                            await Wire.WriteAsync(stream, new { type = "progress", bytes = received }, token).ConfigureAwait(false);
                            progressWatch.Restart();
                        }
                    }

                    await fileStream.FlushAsync(token).ConfigureAwait(false);
                    hashes[i] = Convert.ToHexString(hasher.GetHashAndReset());
                }

                using var finishDoc = await Wire.ReadAsync(stream, Wire.MaxControlBytes, token).ConfigureAwait(false);
                var finishRoot = finishDoc.RootElement;
                if (Wire.MessageType(finishRoot) != "finish")
                {
                    throw new InvalidDataException("Ожидалось подтверждение целостности файлов.");
                }

                var finish = finishRoot.Deserialize<FinishFrame>(Wire.Json);
                if (finish?.Hashes is null || finish.Hashes.Count != files.Count)
                {
                    throw new InvalidDataException("Некорректный список контрольных сумм.");
                }

                for (var i = 0; i < files.Count; i++)
                {
                    if (!string.Equals(hashes[i], finish.Hashes[i], StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IntegrityException("Контрольная сумма не совпала. Файлы не были сохранены.");
                    }
                }

                UpdateProgress(transferId, total);
                await Wire.WriteAsync(stream, new { type = "progress", bytes = total }, token).ConfigureAwait(false);

                var commit = CommitFiles(rootFolder, tempDir, files);
                FinishTransfer(transferId, TransferStatus.Completed, null, commit.SavedFolder, commit.SavedFiles);
                await TrySendAsync(stream, new { type = "complete", savedFolder = commit.SavedFolder }, token).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException)
        {
            if (transferId is not null)
            {
                FinishTransfer(transferId, TransferStatus.Canceled, "Приём отменён.");
                if (!lifetime.IsCancellationRequested)
                {
                    await TrySendAsync(stream, new
                    {
                        type = "cancel",
                        message = "Получатель отменил передачу."
                    }, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (EndOfStreamException)
        {
            if (transferId is not null)
            {
                FinishTransfer(transferId, TransferStatus.Failed, "Отправитель прервал передачу.");
            }
        }
        catch (IntegrityException ex)
        {
            if (transferId is not null)
            {
                await TrySendAsync(stream, new { type = "error", message = ex.Message }, CancellationToken.None).ConfigureAwait(false);
                FinishTransfer(transferId, TransferStatus.Failed, ex.Message);
            }
        }
        catch (InvalidDataException)
        {
            if (transferId is not null)
            {
                await TrySendAsync(stream, new
                {
                    type = "error",
                    message = "Передача повреждена или имеет неверный формат. Файлы не сохранены."
                }, CancellationToken.None).ConfigureAwait(false);
                FinishTransfer(transferId, TransferStatus.Failed, "Передача повреждена. Файлы не сохранены.");
            }
        }
        catch (IOException ex)
        {
            if (transferId is not null)
            {
                FinishTransfer(
                    transferId,
                    lifetime.IsCancellationRequested ? TransferStatus.Canceled : TransferStatus.Failed,
                    lifetime.IsCancellationRequested ? "Приём остановлен." : "Связь прервана. Файлы не были сохранены полностью.");
            }

            Debug.WriteLine($"Incoming I/O error: {ex}");
        }
        catch (Exception ex)
        {
            if (transferId is not null)
            {
                FinishTransfer(transferId, TransferStatus.Failed, "Не удалось сохранить файлы.");
                await TrySendAsync(stream, new
                {
                    type = "error",
                    message = "На компьютере получателя произошла ошибка при сохранении файлов."
                }, CancellationToken.None).ConfigureAwait(false);
            }

            Debug.WriteLine($"Incoming error: {ex}");
        }
        finally
        {
            if (transferId is not null && activeCts is not null)
            {
                UnregisterActive(transferId, activeCts);
            }

            if (tempDir is not null)
            {
                TryDeleteDirectory(tempDir);
                try
                {
                    var parent = Path.GetDirectoryName(tempDir);
                    if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                    {
                        Directory.Delete(parent);
                    }
                }
                catch
                {
                }
            }
        }
    }

    private async Task<ConsentDecision> WaitForConsentAsync(OfferRequest request, CancellationToken lifetime)
    {
        var completion = new TaskCompletionSource<ConsentDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _pendingConsents[request.TransferId] = completion;
        }

        try
        {
            try
            {
                OfferReceived?.Invoke(request);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OfferReceived handler error: {ex}");
            }

            return await completion.Task.WaitAsync(_options.ConsentTimeout, lifetime).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new ConsentDecision(false, false, true);
        }
        finally
        {
            lock (_sync)
            {
                _pendingConsents.Remove(request.TransferId);
            }
        }
    }

    private CommitResult CommitFiles(string rootFolder, string tempDir, IReadOnlyList<TransferFile> files)
    {
        lock (_destinationLock)
        {
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var moves = new List<(string TempPath, string Destination)>(files.Count);
            for (var i = 0; i < files.Count; i++)
            {
                var destination = ResolveDestination(rootFolder, files[i].RelativePath, reserved);
                moves.Add((Path.Combine(tempDir, $"{i:D6}.part"), destination));
            }

            var moved = new List<string>(moves.Count);
            try
            {
                foreach (var (tempPath, destination) in moves)
                {
                    var parent = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.Move(tempPath, destination);
                    moved.Add(destination);
                }
                return new CommitResult(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootFolder)),
                    moves.Select(m => m.Destination).ToList());
            }
            catch
            {
                foreach (var destination in moved)
                {
                    try
                    {
                        File.Delete(destination);
                    }
                    catch
                    {
                    }
                }

                throw;
            }
        }
    }

    private static string ResolveDestination(string rootFolder, string relativePath, HashSet<string> reserved)
    {
        var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var directoryRelative = Path.GetDirectoryName(relative) ?? "";
        var fileName = Path.GetFileName(relative);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        for (var attempt = 0; attempt < 100_000; attempt++)
        {
            var candidateName = attempt == 0 ? fileName : $"{baseName} ({attempt}){extension}";
            var candidateRelative = string.IsNullOrEmpty(directoryRelative)
                ? candidateName
                : Path.Combine(directoryRelative, candidateName);
            var destination = Path.GetFullPath(Path.Combine(rootFolder, candidateRelative));
            if (!IsUnderRoot(rootFolder, destination))
            {
                throw new InvalidDataException("Недопустимый путь файла.");
            }

            if (File.Exists(destination) || Directory.Exists(destination) || reserved.Contains(destination))
            {
                continue;
            }

            reserved.Add(destination);
            return destination;
        }

        throw new IOException("Не удалось подобрать свободное имя для файла.");
    }

    private static bool IsUnderRoot(string rootFolder, string fullPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootFolder)) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static List<TransferFile> ValidateFiles(List<TransferFile>? files)
    {
        if (files is null || files.Count == 0)
        {
            throw new InvalidDataException("Список файлов пуст.");
        }

        if (files.Count > Wire.MaxFiles)
        {
            throw new InvalidDataException($"Слишком много файлов в одной передаче (максимум {Wire.MaxFiles:N0}).");
        }

        var result = new List<TransferFile>(files.Count);
        foreach (var file in files)
        {
            if (file is null || file.Size < 0)
            {
                throw new InvalidDataException("Некорректный файл в списке передачи.");
            }

            result.Add(new TransferFile
            {
                RelativePath = NormalizeRelativePath(file.RelativePath),
                Size = file.Size
            });
        }

        return result;
    }

    public static string NormalizeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidDataException("Пустое имя файла.");
        }

        var normalized = path.Replace('\\', '/');
        if (normalized.Length > 900 || normalized.StartsWith('/') || normalized.EndsWith('/'))
        {
            throw new InvalidDataException("Недопустимый путь файла.");
        }

        var invalid = Path.GetInvalidFileNameChars();
        var parts = normalized.Split('/');
        if (parts.Length > 64)
        {
            throw new InvalidDataException("Слишком глубокая вложенность папок.");
        }

        foreach (var part in parts)
        {
            if (part.Length == 0 ||
                part.Length > 240 ||
                part is "." or ".." ||
                part.EndsWith(' ') ||
                part.EndsWith('.') ||
                part.IndexOfAny(invalid) >= 0)
            {
                throw new InvalidDataException("Недопустимое имя файла или папки.");
            }
        }

        return string.Join('/', parts);
    }

    private static bool IsValidDeviceId(string? id)
    {
        if (id is not { Length: 64 })
        {
            return false;
        }

        foreach (var ch in id)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasEnoughFreeSpace(string folder, long required)
    {
        if (OperatingSystem.IsAndroid())
        {
            // DriveInfo("/") reports the read-only system partition or zero free space on
            // Android, while the actual receive folder lives on shared storage. Let the
            // write itself decide instead of rejecting every transfer.
            return true;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root))
            {
                return true;
            }

            var info = new DriveInfo(root);
            return info.AvailableFreeSpace > required + 1024 * 1024;
        }
        catch
        {
            return true; // A UNC path or unusual drive: let the write itself decide.
        }
    }

    private static async Task TrySendAsync(Stream stream, object message, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await Wire.WriteAsync(stream, message, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }

    private static string FriendlySendError(Exception ex) => ex switch
    {
        FileNotFoundException => "Файл больше не найден на диске.",
        UnauthorizedAccessException => "Нет доступа к одному из файлов.",
        IOException => "Связь с получателем прервалась. Проверьте, что компьютеры всё ещё в сети.",
        SocketException => "Не удалось подключиться к получателю. Проверьте, что он в сети.",
        _ => "Не удалось отправить файлы."
    };

    private static List<TrustedDevice> CloneTrusted(IEnumerable<TrustedDevice> devices) =>
        devices.Select(d => new TrustedDevice
        {
            DeviceId = d.DeviceId,
            Name = d.Name,
            AddedAtUtc = d.AddedAtUtc,
            DeviceType = d.DeviceType
        }).ToList();

    private static TransferSnapshot ToSnapshot(TransferState state) => new(
        state.Id,
        state.Direction,
        state.PeerId,
        state.PeerName,
        state.Files,
        state.TotalBytes,
        state.BytesTransferred,
        state.Status,
        state.Message,
        state.SavedFolder,
        state.StartedAtUtc,
        state.UpdatedAtUtc,
        state.LocalFilePaths);

    private void EmitTransfer(TransferSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        try
        {
            TransfersChanged?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"TransfersChanged handler error: {ex}");
        }
    }

    private void ActivateTransfer(string id)
    {
        TransferSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_transfers.TryGetValue(id, out var state) && state.Status == TransferStatus.Waiting)
            {
                state.Status = TransferStatus.Active;
                state.Message = null;
                state.UpdatedAtUtc = DateTimeOffset.UtcNow;
                snapshot = ToSnapshot(state);
            }
        }

        EmitTransfer(snapshot);
    }

    private void UpdateProgress(string id, long bytes)
    {
        TransferSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_transfers.TryGetValue(id, out var state) && state.Status == TransferStatus.Active)
            {
                var normalized = Math.Clamp(bytes, state.BytesTransferred, state.TotalBytes);
                if (normalized != state.BytesTransferred)
                {
                    state.BytesTransferred = normalized;
                    state.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    snapshot = ToSnapshot(state);
                }
            }
        }

        EmitTransfer(snapshot);
    }

    private void FinishTransfer(
        string id,
        TransferStatus status,
        string? message = null,
        string? savedFolder = null,
        IReadOnlyList<string>? localFilePaths = null)
    {
        TransferSnapshot? snapshot = null;
        lock (_sync)
        {
            if (!_transfers.TryGetValue(id, out var state) || state.Status.IsTerminal())
            {
                return;
            }

            state.Status = status;
            state.Message = message;
            if (!string.IsNullOrEmpty(savedFolder))
            {
                state.SavedFolder = savedFolder;
            }

            if (localFilePaths is not null)
            {
                state.LocalFilePaths = localFilePaths;
            }

            if (status == TransferStatus.Completed)
            {
                state.BytesTransferred = state.TotalBytes;
            }

            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            snapshot = ToSnapshot(state);
        }

        EmitTransfer(snapshot);
    }

    private void SetActiveClient(string id, CancellationTokenSource cts, TcpClient client)
    {
        lock (_sync)
        {
            if (_active.TryGetValue(id, out var active) && ReferenceEquals(active.Cts, cts))
            {
                active.Client = client;
            }
        }
    }

    private void UnregisterActive(string id, CancellationTokenSource cts)
    {
        lock (_sync)
        {
            if (_active.TryGetValue(id, out var active) && ReferenceEquals(active.Cts, cts))
            {
                _active.Remove(id);
                active.Client = null;
            }
        }

        try
        {
            cts.Dispose();
        }
        catch
        {
        }
    }

    private void OnDiscoveryPeersChanged(IReadOnlyList<PeerInfo> peers)
    {
        try
        {
            PeersChanged?.Invoke(peers);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PeersChanged handler error: {ex}");
        }
    }

    private void RaiseConfigChanged()
    {
        try
        {
            ConfigChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ConfigChanged handler error: {ex}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
        }

        try
        {
            _discovery?.Dispose();
        }
        catch
        {
        }

        try
        {
            _listener?.Stop();
        }
        catch
        {
        }

        List<ActiveTransfer> active;
        lock (_sync)
        {
            active = _active.Values.ToList();
            _active.Clear();
        }

        foreach (var transfer in active)
        {
            try
            {
                transfer.Cts.Cancel();
            }
            catch
            {
            }

            try
            {
                transfer.Client?.Close();
            }
            catch
            {
            }
        }
    }
}
