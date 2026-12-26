using Android.App;
using Android.Content;
using Android.Media;
using Android.Net.Wifi;
using Android.OS;
using Android.Provider;
using Android.Webkit;
using Ryadom.Core;
using System.Net;
using AUri = Android.Net.Uri;

namespace Ryadom.Android;

/// <summary>
/// Long-lived Android session: owns the shared transfer coordinator, sounds,
/// user-visible Downloads export and update checks. It is hosted by the
/// foreground service so transfers keep working while the activity is closed.
/// </summary>
public sealed class RyadomSession : IDisposable
{
    private static RyadomSession? _instance;
    public static RyadomSession Instance => _instance ??= new RyadomSession(Application.Context);
    public static RyadomSession? Existing => _instance;

    /// <summary>
    /// Optional extra discovery endpoint ("host:port"), supplied only by test tooling
    /// via the MainActivity intent before the session is created.
    /// </summary>
    public static string? ExtraPeer { get; set; }

    /// <summary>Optional TCP port override for automated tests.</summary>
    public static int? TestTcpPort { get; set; }

    private enum SoundCue
    {
        Request,
        Sent,
        Received
    }

    private readonly Context _context;
    private readonly ConfigStore _store;
    private readonly UpdateService _updateService;
    private readonly HttpClient _http;
    private readonly SoundPool _soundPool;
    private readonly Dictionary<SoundCue, int> _sounds = new();
    private readonly HashSet<string> _soundedTransfers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _exportedTransfers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pendingLock = new();
    private readonly List<OfferRequest> _pendingOffers = new();
    private readonly ISharedPreferences _preferences;
    private readonly object _destinationLock = new();
    private readonly Dictionary<string, (string Uri, string Name)> _transferDestinations = new();
    private WifiManager.MulticastLock? _multicastLock;
    private bool _started;
    private bool _disposed;
    private bool _checkingUpdates;
    private UpdateRelease? _availableUpdate;
    private string _updateStatus = "Проверим обновления при запуске…";

    public TransferCoordinator Coordinator { get; private set; } = null!;
    public string ReceiveFolder { get; }
    public string ProfileFolder { get; }
    public bool IsStarted => _started;
    public UpdateRelease? AvailableUpdate => _availableUpdate;
    public string UpdateStatus => _updateStatus;
    public bool IsCheckingUpdates => _checkingUpdates;
    public string? StartupError { get; private set; }
    public string? SavedReceiveTreeUri { get; private set; }
    public string SavedReceiveTreeName { get; private set; } = "";

    public event Action<IReadOnlyList<PeerInfo>>? PeersChanged;
    public event Action<TransferSnapshot>? TransferChanged;
    public event Action<TransferSnapshot>? TransferCompleted;
    public event Action<OfferRequest>? OfferArrived;
    public event Action? ConfigChanged;
    public event Action? UpdateStateChanged;
    public event Action<TransferSnapshot, string?, string?>? ExportFinished;

    private RyadomSession(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _preferences = _context.GetSharedPreferences("ryadom_destinations", FileCreationMode.Private)!;
        SavedReceiveTreeUri = _preferences.GetString("receive_tree_uri", null);
        SavedReceiveTreeName = _preferences.GetString("receive_tree_name", null) ?? "";
        var filesRoot = _context.FilesDir?.AbsolutePath ?? _context.CacheDir!.AbsolutePath;
        var externalRoot = _context.GetExternalFilesDir(null)?.AbsolutePath;
        ReceiveFolder = Path.Combine(string.IsNullOrWhiteSpace(externalRoot) ? filesRoot : externalRoot, "Ryadom");
        ProfileFolder = Path.Combine(filesRoot, "profile");
        Directory.CreateDirectory(ReceiveFolder);
        Directory.CreateDirectory(ProfileFolder);

        _store = new ConfigStore(ProfileFolder);
        EnsureInitialConfig();

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _updateService = new UpdateService(_http, new Version(1, 5, 1));
        _soundPool = BuildSoundPool();
        _sounds[SoundCue.Request] = _soundPool.Load(_context, Resource.Raw.request, 1);
        _sounds[SoundCue.Sent] = _soundPool.Load(_context, Resource.Raw.sent, 1);
        _sounds[SoundCue.Received] = _soundPool.Load(_context, Resource.Raw.received, 1);

        var extraTargets = new List<IPEndPoint>();
        if (!string.IsNullOrWhiteSpace(ExtraPeer))
        {
            var parts = ExtraPeer.Split(':');
            if (parts.Length == 2 && IPAddress.TryParse(parts[0], out var extraAddress) &&
                int.TryParse(parts[1], out var extraPort) && extraPort is > 0 and <= 65535)
            {
                extraTargets.Add(new IPEndPoint(extraAddress, extraPort));
            }
        }

        Coordinator = new TransferCoordinator(_store, new CoordinatorOptions
        {
            ExtraDiscoveryTargets = extraTargets
        });
        Coordinator.PeersChanged += peers => PeersChanged?.Invoke(peers);
        Coordinator.TransfersChanged += OnTransferChanged;
        Coordinator.OfferReceived += OnOfferReceived;
        Coordinator.ConfigChanged += () => ConfigChanged?.Invoke();
    }

    private void EnsureInitialConfig()
    {
        if (File.Exists(_store.ConfigPath))
        {
            return;
        }

        var identity = IdentityCrypto.Create();
        var fallback = $"{Build.Manufacturer} {Build.Model}".Trim();
        var name = ConfigStore.SanitizeDisplayName(Build.Model, "Android");
        if (string.IsNullOrWhiteSpace(name))
        {
            name = ConfigStore.SanitizeDisplayName(fallback, "Android");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = "Android";
        }

        _store.Save(new AppConfig
        {
            DeviceId = identity.DeviceId,
            PrivateKey = identity.PrivateKey,
            DisplayName = name,
            ReceiveFolder = ReceiveFolder,
            PlayNotificationSounds = true,
            TcpPort = TestTcpPort is > 0 and <= 65535 ? TestTcpPort.Value : 47821
        });
    }

    private SoundPool BuildSoundPool()
    {
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Notification)
            .SetContentType(AudioContentType.Sonification)
            .Build();
        return new SoundPool.Builder()
            .SetMaxStreams(3)
            .SetAudioAttributes(attributes)
            .Build();
    }

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        var wifi = (WifiManager?)_context.GetSystemService(Context.WifiService);
        try
        {
            _multicastLock = wifi?.CreateMulticastLock("ryadom-discovery");
            if (_multicastLock is not null)
            {
                _multicastLock.SetReferenceCounted(false);
                _multicastLock.Acquire();
            }
        }
        catch
        {
            // Discovery can still work on networks that deliver broadcasts without a lock.
        }

        try
        {
            Coordinator.Start();
        }
        catch (Exception ex)
        {
            StartupError = ex.Message;
            throw;
        }

        _started = true;
        _ = CheckForUpdatesAsync();
    }

    private void OnOfferReceived(OfferRequest offer)
    {
        lock (_pendingLock)
        {
            _pendingOffers.Add(offer);
        }

        Play(SoundCue.Request);
        OfferArrived?.Invoke(offer);
    }

    public IReadOnlyList<OfferRequest> GetPendingOffers()
    {
        lock (_pendingLock)
        {
            return _pendingOffers.ToList();
        }
    }

    public void RemovePendingOffer(string transferId)
    {
        lock (_pendingLock)
        {
            _pendingOffers.RemoveAll(o => string.Equals(o.TransferId, transferId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Remembers an optional SAF folder chosen by the user for future incoming transfers.
    /// An empty value means the default public Downloads/Ryadom destination.
    /// </summary>
    public void SaveReceiveTree(string uri, string name)
    {
        SavedReceiveTreeUri = uri;
        SavedReceiveTreeName = string.IsNullOrWhiteSpace(name) ? "Выбранная папка" : name.Trim();
        var editor = _preferences.Edit()!;
        editor.PutString("receive_tree_uri", SavedReceiveTreeUri);
        editor.PutString("receive_tree_name", SavedReceiveTreeName);
        editor.Apply();
    }

    /// <summary>
    /// Accepts an incoming offer and binds this transfer to the selected SAF destination.
    /// Pass null to save via MediaStore into public Downloads/Ryadom.
    /// </summary>
    public bool AcceptOffer(string transferId, bool remember, string? destinationTreeUri = null, string? destinationTreeName = null)
    {
        lock (_destinationLock)
        {
            if (string.IsNullOrWhiteSpace(destinationTreeUri))
            {
                _transferDestinations.Remove(transferId);
            }
            else
            {
                _transferDestinations[transferId] = (
                    destinationTreeUri,
                    string.IsNullOrWhiteSpace(destinationTreeName) ? "Выбранная папка" : destinationTreeName);
            }
        }

        return Coordinator.RespondToOffer(transferId, true, remember);
    }

    private void OnTransferChanged(TransferSnapshot snapshot)
    {
        TransferChanged?.Invoke(snapshot);
        if (snapshot.Status != TransferStatus.Completed)
        {
            return;
        }

        if (_soundedTransfers.Add(snapshot.Id))
        {
            Play(snapshot.Direction == TransferDirection.Outgoing ? SoundCue.Sent : SoundCue.Received);
        }

        TransferCompleted?.Invoke(snapshot);
        if (snapshot.Direction == TransferDirection.Incoming &&
            snapshot.LocalFilePaths is { Count: > 0 } &&
            _exportedTransfers.Add(snapshot.Id))
        {
            _ = Task.Run(() => ExportIncomingFiles(snapshot));
        }
    }

    private void Play(SoundCue cue)
    {
        if (_disposed || !_started || !Coordinator.PlayNotificationSounds)
        {
            return;
        }

        try
        {
            if (_sounds.TryGetValue(cue, out var soundId) && soundId != 0)
            {
                _soundPool.Play(soundId, 0.9f, 0.9f, 1, 0, 1f);
            }
        }
        catch
        {
            // A busy/noisy audio route must never interrupt a transfer.
        }
    }

    private void ExportIncomingFiles(TransferSnapshot snapshot)
    {
        string? error = null;
        string destinationLabel = "Загрузки / Рядом";
        string? treeUri = null;
        string? treeName = null;
        lock (_destinationLock)
        {
            if (_transferDestinations.Remove(snapshot.Id, out var destination))
            {
                treeUri = destination.Uri;
                treeName = destination.Name;
            }
        }

        try
        {
            var paths = snapshot.LocalFilePaths ?? Array.Empty<string>();
            if (!string.IsNullOrWhiteSpace(treeUri))
            {
                destinationLabel = string.IsNullOrWhiteSpace(treeName) ? "Выбранная папка" : treeName;
                ExportToTree(snapshot, paths, AUri.Parse(treeUri));
            }
            else
            {
                ExportToMediaStore(snapshot, paths);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        ExportFinished?.Invoke(snapshot, error, destinationLabel);
    }

    private void ExportToMediaStore(TransferSnapshot snapshot, IReadOnlyList<string> paths)
    {
        var resolver = _context.ContentResolver!;
        for (var i = 0; i < snapshot.Files.Count && i < paths.Count; i++)
        {
            var sourcePath = paths[i];
            if (!File.Exists(sourcePath))
            {
                continue;
            }

            var relative = snapshot.Files[i].RelativePath.Replace('\\', '/');
            var subfolder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            subfolder = string.Join('/', subfolder.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part is not ("." or "..")));
            var relativePath = "Download/Ryadom";
            if (!string.IsNullOrEmpty(subfolder))
            {
                relativePath += "/" + subfolder;
            }

            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, Path.GetFileName(sourcePath));
            values.Put(MediaStore.IMediaColumns.MimeType, GetMimeType(sourcePath));
            values.Put(MediaStore.IMediaColumns.RelativePath, relativePath);
            var uri = resolver.Insert(MediaStore.Downloads.ExternalContentUri, values)
                ?? throw new IOException("Не удалось создать файл в папке «Загрузки».");

            try
            {
                using var output = resolver.OpenOutputStream(uri)
                    ?? throw new IOException("Не удалось открыть файл в папке «Загрузки» для записи.");
                using var input = File.OpenRead(sourcePath);
                input.CopyTo(output);
            }
            catch
            {
                try
                {
                    resolver.Delete(uri, null, null);
                }
                catch
                {
                }

                throw;
            }
        }
    }

    private void ExportToTree(TransferSnapshot snapshot, IReadOnlyList<string> paths, AUri treeUri)
    {
        var resolver = _context.ContentResolver!;
        var treeDocumentId = DocumentsContract.GetTreeDocumentId(treeUri);
        if (string.IsNullOrWhiteSpace(treeDocumentId))
        {
            throw new IOException("Не удалось открыть выбранную папку.");
        }

        for (var i = 0; i < snapshot.Files.Count && i < paths.Count; i++)
        {
            var sourcePath = paths[i];
            if (!File.Exists(sourcePath))
            {
                continue;
            }

            var parts = snapshot.Files[i].RelativePath
                .Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part is not ("." or ".."))
                .ToArray();
            if (parts.Length == 0)
            {
                continue;
            }

            var parentId = treeDocumentId;
            for (var partIndex = 0; partIndex < parts.Length - 1; partIndex++)
            {
                parentId = GetOrCreateDirectory(treeUri, parentId, parts[partIndex]);
            }

            var fileName = GetUniqueTreeFileName(treeUri, parentId, parts[^1]);
            var parentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, parentId)
                ?? throw new IOException("Не удалось открыть выбранную папку.");
            var created = DocumentsContract.CreateDocument(resolver, parentUri, GetMimeType(sourcePath), fileName)
                ?? throw new IOException($"Не удалось создать файл «{fileName}» в выбранной папке.");

            try
            {
                using var output = resolver.OpenOutputStream(created)
                    ?? throw new IOException($"Не удалось открыть файл «{fileName}» для записи.");
                using var input = File.OpenRead(sourcePath);
                input.CopyTo(output);
            }
            catch
            {
                try
                {
                    resolver.Delete(created, null, null);
                }
                catch
                {
                }

                throw;
            }
        }
    }

    private string GetOrCreateDirectory(AUri treeUri, string parentId, string name)
    {
        var resolver = _context.ContentResolver!;
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentId);
        if (childrenUri is not null)
        {
            var projection = new[]
            {
                DocumentsContract.Document.ColumnDocumentId,
                DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType
            };
            using var cursor = resolver.Query(childrenUri, projection, null, null, null);
            if (cursor is not null)
            {
                var idIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
                var nameIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
                var mimeIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);
                while (cursor.MoveToNext())
                {
                    if (idIndex < 0 || nameIndex < 0 || mimeIndex < 0)
                    {
                        break;
                    }

                    if (string.Equals(cursor.GetString(mimeIndex), DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal) &&
                        string.Equals(cursor.GetString(nameIndex), name, StringComparison.Ordinal))
                    {
                        var existingId = cursor.GetString(idIndex);
                        if (!string.IsNullOrWhiteSpace(existingId))
                        {
                            return existingId;
                        }
                    }
                }
            }
        }

        var parentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, parentId)
            ?? throw new IOException("Не удалось открыть выбранную папку.");
        var created = DocumentsContract.CreateDocument(resolver, parentUri, DocumentsContract.Document.MimeTypeDir, name)
            ?? throw new IOException($"Не удалось создать папку «{name}» в выбранной папке.");
        var documentId = DocumentsContract.GetDocumentId(created);
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new IOException($"Не удалось открыть созданную папку «{name}».");
        }

        return documentId;
    }

    private string GetUniqueTreeFileName(AUri treeUri, string parentId, string desiredName)
    {
        var resolver = _context.ContentResolver!;
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentId);
        if (childrenUri is not null)
        {
            using var cursor = resolver.Query(
                childrenUri, new[] { DocumentsContract.Document.ColumnDisplayName }, null, null, null);
            if (cursor is not null)
            {
                var nameIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
                if (nameIndex >= 0)
                {
                    while (cursor.MoveToNext())
                    {
                        var existingName = cursor.GetString(nameIndex);
                        if (!string.IsNullOrEmpty(existingName))
                        {
                            existing.Add(existingName);
                        }
                    }
                }
            }
        }

        if (!existing.Contains(desiredName))
        {
            return desiredName;
        }

        var baseName = Path.GetFileNameWithoutExtension(desiredName);
        var extension = Path.GetExtension(desiredName);
        for (var suffix = 1; suffix < 100_000; suffix++)
        {
            var candidate = $"{baseName} ({suffix}){extension}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"Не удалось подобрать свободное имя для файла «{desiredName}».");
    }

    public static string GetMimeType(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(extension))
        {
            return "application/octet-stream";
        }

        return MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension) ?? "application/octet-stream";
    }

    public async Task<bool> CheckForUpdatesAsync()
    {
        if (_checkingUpdates || _disposed)
        {
            return false;
        }

        _checkingUpdates = true;
        _updateStatus = "Проверяем обновления…";
        UpdateStateChanged?.Invoke();
        try
        {
            var release = await _updateService.CheckLatestAsync().ConfigureAwait(false);
            _availableUpdate = release;
            _updateStatus = release is null
                ? "Установлена последняя версия."
                : $"Доступна версия {release.DisplayVersion}.";
            return true;
        }
        catch (UpdateCheckException ex)
        {
            _updateStatus = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _updateStatus = "Не удалось проверить обновления. Проверьте подключение к интернету.";
            return false;
        }
        catch
        {
            _updateStatus = "Не удалось проверить обновления.";
            return false;
        }
        finally
        {
            _checkingUpdates = false;
            UpdateStateChanged?.Invoke();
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
            if (_started)
            {
                Coordinator.Dispose();
            }
        }
        catch
        {
        }

        try
        {
            _soundPool.Release();
        }
        catch
        {
        }

        try
        {
            _multicastLock?.Release();
        }
        catch
        {
        }

        _http.Dispose();
        if (ReferenceEquals(_instance, this))
        {
            _instance = null;
        }
    }
}
