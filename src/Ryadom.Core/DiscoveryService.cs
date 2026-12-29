using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace Ryadom.Core;

public sealed class DiscoveryService : IDisposable
{
    private sealed class PeerState
    {
        public string Id { get; init; } = "";
        public string Name { get; set; } = "";
        public string IpAddress { get; set; } = "";
        public int TcpPort { get; set; }
        public string PublicKey { get; set; } = "";
        public string DeviceType { get; set; } = "desktop";
        public string AppVersion { get; set; } = "";
        public bool ClipboardAvailable { get; set; }
        public int CastPort { get; set; }
        public DateTimeOffset LastSeenUtc { get; set; }
        public bool IsOnline { get; set; }
    }

    private readonly object _gate = new();
    private readonly object _notifyGate = new();
    private readonly Dictionary<string, PeerState> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<IPEndPoint> _extraTargets;
    private readonly bool _enableSubnetProbes;
    private readonly TimeSpan _announceInterval;
    private readonly TimeSpan _peerTimeout;
    private readonly int _udpPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private UdpClient? _udp;
    private Task? _receiveTask;
    private Task? _announceTask;
    private string _selfId;
    private string _selfName;
    private string _selfPublicKey;
    private int _selfTcpPort;
    private string _selfDeviceType;
    private string _selfAppVersion;
    private bool _selfClipboardAvailable;
    private int _selfCastPort;
    private bool _selfDiscoverable;
    private bool _disposed;
    private bool _started;
    private int _announceCount;
    private int _tcpScanRunning;
    private long _lastTcpScanUtcTicks;
    private const int TcpDiscoveryPort = 47821;

    public event Action<IReadOnlyList<PeerInfo>>? PeersChanged;

    public DiscoveryService(
        string selfId,
        string selfName,
        string selfPublicKey,
        int selfTcpPort,
        int udpPort,
        IReadOnlyList<IPEndPoint>? extraTargets = null,
        TimeSpan? announceInterval = null,
        TimeSpan? peerTimeout = null,
        bool enableSubnetProbes = false,
        string? appVersion = null,
        string? deviceType = null,
        bool clipboardAvailable = false,
        bool discoverable = true,
        int castPort = 0)
    {
        _selfId = selfId;
        _selfName = selfName;
        _selfPublicKey = selfPublicKey;
        _selfTcpPort = selfTcpPort;
        _selfDeviceType = DeviceKinds.Normalize(deviceType ?? DeviceKinds.Current());
        _selfAppVersion = appVersion ?? "";
        _selfClipboardAvailable = clipboardAvailable;
        _selfCastPort = castPort is > 0 and <= 65535 ? castPort : 0;
        _selfDiscoverable = discoverable;
        _udpPort = udpPort;
        _extraTargets = extraTargets ?? Array.Empty<IPEndPoint>();
        _enableSubnetProbes = enableSubnetProbes;
        _announceInterval = announceInterval ?? TimeSpan.FromSeconds(2);
        _peerTimeout = peerTimeout ?? TimeSpan.FromSeconds(8);
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        try
        {
            _udp = new UdpClient(AddressFamily.InterNetwork);
            if (OperatingSystem.IsWindows())
            {
                // SO_EXCLUSIVEADDRUSE is Windows-specific and throws on Android.
                // One Android session owns a single UdpClient, so it is not needed there.
                _udp.Client.ExclusiveAddressUse = true;
            }
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _udpPort));
            _udp.EnableBroadcast = true;
            _started = true;
            _receiveTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
            _announceTask = Task.Run(() => AnnounceLoopAsync(_cts.Token));
        }
        catch
        {
            _udp?.Dispose();
            _udp = null;
            throw;
        }
    }

    public void UpdateSelf(string name, int tcpPort)
    {
        UpdateSelfState(name, tcpPort, null, null, null, null);
    }

    public void UpdateSelfState(
        string? name = null,
        int? tcpPort = null,
        string? deviceType = null,
        string? appVersion = null,
        bool? clipboardAvailable = null,
        bool? discoverable = null,
        int? castPort = null)
    {
        var announce = false;
        lock (_gate)
        {
            if (name is not null)
            {
                _selfName = name;
                announce = true;
            }

            if (tcpPort is > 0)
            {
                _selfTcpPort = tcpPort.Value;
                announce = true;
            }

            if (deviceType is not null)
            {
                var normalized = DeviceKinds.Normalize(deviceType);
                if (_selfDeviceType != normalized)
                {
                    _selfDeviceType = normalized;
                    announce = true;
                }
            }

            if (appVersion is not null)
            {
                _selfAppVersion = appVersion;
            }

            if (clipboardAvailable is bool clipboard && _selfClipboardAvailable != clipboard)
            {
                _selfClipboardAvailable = clipboard;
                announce = true;
            }

            if (castPort is int port && port != _selfCastPort)
            {
                _selfCastPort = port is > 0 and <= 65535 ? port : 0;
                announce = true;
            }

            if (discoverable is bool isDiscoverable && _selfDiscoverable != isDiscoverable)
            {
                _selfDiscoverable = isDiscoverable;
                announce = true;
            }
        }

        if (announce && _started && !_disposed)
        {
            _ = AnnounceNowAsync();
        }
    }

    public void AnnounceNow()
    {
        if (_started && !_disposed)
        {
            _ = AnnounceNowAsync(forceSubnetProbes: true);
        }
    }

    public IReadOnlyList<PeerInfo> GetPeersSnapshot()
    {
        lock (_gate)
        {
            return _peers.Values
                .Select(ToInfo)
                .OrderByDescending(p => p.IsOnline)
                .ThenByDescending(p => p.LastSeenUtc)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public bool TryGetPeer(string id, out PeerInfo? peer)
    {
        lock (_gate)
        {
            if (_peers.TryGetValue(id, out var state))
            {
                peer = ToInfo(state);
                return true;
            }
        }

        peer = null;
        return false;
    }

    private static PeerInfo ToInfo(PeerState state) => new(
        state.Id,
        state.Name,
        state.IpAddress,
        state.TcpPort,
        state.IsOnline,
        state.LastSeenUtc,
        state.PublicKey,
        state.DeviceType,
        state.AppVersion,
        state.ClipboardAvailable,
        state.CastPort);

    private async Task AnnounceLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await AnnounceNowAsync().ConfigureAwait(false);
                }
                catch
                {
                    // A transient network error must not stop discovery.
                }

                try
                {
                    await Task.Delay(_announceInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                PruneOffline();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AnnounceNowAsync(bool forceSubnetProbes = false)
    {
        if (_disposed || !_started)
        {
            return;
        }

        string id;
        string name;
        string publicKey;
        int tcpPort;
        string deviceType;
        string appVersion;
        bool clipboardAvailable;
        int castPort;
        bool discoverable;
        lock (_gate)
        {
            id = _selfId;
            name = _selfName;
            publicKey = _selfPublicKey;
            tcpPort = _selfTcpPort;
            deviceType = _selfDeviceType;
            appVersion = _selfAppVersion;
            clipboardAvailable = _selfClipboardAvailable;
            castPort = _selfCastPort;
            discoverable = _selfDiscoverable;
        }

        if (!discoverable)
        {
            // Stay visible to ourselves, but do not reveal this device to peers.
            if (_enableSubnetProbes && ShouldRunTcpFallback(forceSubnetProbes))
            {
                _ = Task.Run(ScanSubnetTcpAsync);
            }

            return;
        }

        var hello = new HelloFrame
        {
            Kind = "hello",
            Id = id,
            Name = name,
            PublicKey = publicKey,
            TcpPort = tcpPort,
            DeviceType = deviceType,
            AppVersion = appVersion,
            ClipboardAvailable = clipboardAvailable,
            CastPort = castPort
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(hello, Wire.Json);

        await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            foreach (var endpoint in BuildDiscoveryTargets())
            {
                if (_disposed || _udp is null)
                {
                    break;
                }

                try
                {
                    await _udp.SendAsync(bytes, bytes.Length, endpoint).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    // Some adapters (VPN, disconnected Ethernet) reject broadcasts. Try the rest.
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }

            if (_enableSubnetProbes &&
                (forceSubnetProbes || (Interlocked.Increment(ref _announceCount) - 1) % 3 == 0))
            {
                // Some Android Wi-Fi drivers do not deliver limited or directed UDP broadcasts.
                // A light unicast hello sweep of the phone's /24 also lets Windows peers reply
                // directly and works as a fallback when broadcasts are filtered.
                foreach (var endpoint in BuildSubnetProbeTargets())
                {
                    if (_disposed || _udp is null)
                    {
                        break;
                    }

                    try
                    {
                        await _udp.SendAsync(bytes, bytes.Length, endpoint).ConfigureAwait(false);
                    }
                    catch (SocketException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }

                if (ShouldRunTcpFallback(forceSubnetProbes))
                {
                    _ = Task.Run(ScanSubnetTcpAsync);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private IEnumerable<IPEndPoint> BuildSubnetProbeTargets()
    {
        return BuildSubnetProbeAddresses().Select(address => new IPEndPoint(address, _udpPort)).ToList();
    }

    private List<IPAddress> BuildSubnetProbeAddresses()
    {
        var probes = new List<IPAddress>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var interfaceName = nic.Name ?? "";
                var isWifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                             interfaceName.StartsWith("wlan", StringComparison.OrdinalIgnoreCase) ||
                             interfaceName.StartsWith("wifi", StringComparison.OrdinalIgnoreCase);
                if (!isWifi)
                {
                    continue;
                }

                IPInterfaceProperties properties;
                try
                {
                    properties = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(unicast.Address))
                    {
                        continue;
                    }

                    var b = unicast.Address.GetAddressBytes();
                    var isPrivate = b[0] == 10 ||
                                    (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                                    (b[0] == 192 && b[1] == 168);
                    if (!isPrivate || (b[0] == 169 && b[1] == 254))
                    {
                        continue;
                    }

                    for (var host = 1; host <= 254; host++)
                    {
                        if (host == b[3])
                        {
                            continue;
                        }

                        var candidate = new IPAddress(new[] { b[0], b[1], b[2], (byte)host });
                        if (seen.Add(candidate.ToString()))
                        {
                            probes.Add(candidate);
                        }
                    }
                }
            }
        }
        catch
        {
        }

        return probes;
    }

    private bool ShouldRunTcpFallback(bool force)
    {
        if (Interlocked.CompareExchange(ref _tcpScanRunning, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            var hasOnline = false;
            lock (_gate)
            {
                hasOnline = _peers.Values.Any(peer => peer.IsOnline);
            }

            if (hasOnline && !force)
            {
                Interlocked.Exchange(ref _tcpScanRunning, 0);
                return false;
            }

            var now = DateTimeOffset.UtcNow.UtcDateTime.Ticks;
            var last = Interlocked.Read(ref _lastTcpScanUtcTicks);
            if (!force && now - last < TimeSpan.FromSeconds(4).Ticks)
            {
                Interlocked.Exchange(ref _tcpScanRunning, 0);
                return false;
            }

            Interlocked.Exchange(ref _lastTcpScanUtcTicks, now);
            return true;
        }
        catch
        {
            Interlocked.Exchange(ref _tcpScanRunning, 0);
            throw;
        }
    }

    private async Task ScanSubnetTcpAsync()
    {
        try
        {
            var addresses = BuildSubnetProbeAddresses();
            if (addresses.Count == 0)
            {
                return;
            }

            using var limit = new SemaphoreSlim(24, 24);
            var tasks = new List<Task>();
            foreach (var address in addresses)
            {
                if (_cts.IsCancellationRequested)
                {
                    break;
                }

                await limit.WaitAsync(_cts.Token).ConfigureAwait(false);
                var target = address;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        await ProbeTcpPeerAsync(target, _cts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        limit.Release();
                    }
                }));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _tcpScanRunning, 0);
        }
    }

    private async Task ProbeTcpPeerAsync(IPAddress address, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(600);
            using var client = new TcpClient();
            await client.ConnectAsync(address, TcpDiscoveryPort, timeout.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            await Wire.WriteAsync(stream, new
            {
                type = "discover",
                app = "ryadom",
                protocol = Wire.Version
            }, timeout.Token).ConfigureAwait(false);

            using var doc = await Wire.ReadAsync(stream, 64 * 1024, timeout.Token).ConfigureAwait(false);
            var root = doc.RootElement;
            if (Wire.MessageType(root) != "discover-reply" ||
                Wire.OptionalString(root, "app") != "ryadom" ||
                !root.TryGetProperty("protocol", out var protocolElement) ||
                !protocolElement.TryGetInt32(out var protocol) ||
                protocol != Wire.Version)
            {
                return;
            }

            var id = Wire.OptionalString(root, "id");
            var name = Wire.OptionalString(root, "name");
            var publicKey = Wire.OptionalString(root, "publicKey");
            var deviceType = Wire.OptionalString(root, "deviceType") ?? "desktop";
            var appVersion = Wire.OptionalString(root, "appVersion") ?? "";
            var clipboardAvailable = root.TryGetProperty("clipboardAvailable", out var clipboardElement) &&
                                     clipboardElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                                     clipboardElement.GetBoolean();
            var castPort = root.TryGetProperty("castPort", out var castPortElement) &&
                           castPortElement.TryGetInt32(out var parsedCastPort) &&
                           parsedCastPort is > 0 and <= 65535
                ? parsedCastPort
                : 0;
            if (id is null || name is null || publicKey is null ||
                !root.TryGetProperty("tcpPort", out var portElement) ||
                !portElement.TryGetInt32(out var tcpPort) ||
                tcpPort is <= 0 or > 65535)
            {
                return;
            }

            UpsertDiscoveredPeer(id, name, publicKey, tcpPort, address.ToString(), deviceType, appVersion,
                clipboardAvailable, castPort);
        }
        catch
        {
            // Closed ports, timeouts and hosts that are not Ryadom are expected during a sweep.
        }
    }

    private void UpsertDiscoveredPeer(
        string id,
        string name,
        string publicKey,
        int tcpPort,
        string ipAddress,
        string deviceType,
        string appVersion = "",
        bool clipboardAvailable = false,
        int castPort = 0)
    {
        if (id.Length != 64 || string.IsNullOrWhiteSpace(publicKey) || publicKey.Length > 4096)
        {
            return;
        }

        string fingerprint;
        try
        {
            fingerprint = IdentityCrypto.Fingerprint(Convert.FromBase64String(publicKey));
        }
        catch (FormatException)
        {
            return;
        }

        if (!string.Equals(fingerprint, id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string selfId;
        lock (_gate)
        {
            selfId = _selfId;
        }

        if (string.Equals(id, selfId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cleanName = ConfigStore.SanitizeDisplayName(name, "Компьютер");
        if (cleanName.Length == 0)
        {
            cleanName = "Компьютер";
        }

        var normalizedType = DeviceKinds.Normalize(deviceType);
        var cleanAppVersion = appVersion.Length > 40 ? appVersion[..40] : appVersion;
        var normalizedId = id.ToLowerInvariant();
        var changed = false;
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (!_peers.TryGetValue(normalizedId, out var peer))
            {
                peer = new PeerState { Id = normalizedId };
                _peers[normalizedId] = peer;
                changed = true;
            }

            if (!peer.IsOnline ||
                peer.Name != cleanName ||
                peer.IpAddress != ipAddress ||
                peer.TcpPort != tcpPort ||
                peer.PublicKey != publicKey ||
                peer.DeviceType != normalizedType ||
                peer.AppVersion != cleanAppVersion ||
                peer.ClipboardAvailable != clipboardAvailable ||
                peer.CastPort != castPort)
            {
                changed = true;
            }

            peer.Name = cleanName;
            peer.IpAddress = ipAddress;
            peer.TcpPort = tcpPort;
            peer.PublicKey = publicKey;
            peer.DeviceType = normalizedType;
            peer.AppVersion = cleanAppVersion;
            peer.ClipboardAvailable = clipboardAvailable;
            peer.CastPort = castPort;
            peer.LastSeenUtc = now;
            peer.IsOnline = true;
        }

        if (changed)
        {
            RaisePeersChanged();
        }
    }

    private async Task SendReplyAsync(IPEndPoint endpoint)
    {
        if (_disposed || _udp is null)
        {
            return;
        }

        string id;
        string name;
        string publicKey;
        int tcpPort;
        string deviceType;
        string appVersion;
        bool clipboardAvailable;
        int castPort;
        bool discoverable;
        lock (_gate)
        {
            id = _selfId;
            name = _selfName;
            publicKey = _selfPublicKey;
            tcpPort = _selfTcpPort;
            deviceType = _selfDeviceType;
            appVersion = _selfAppVersion;
            clipboardAvailable = _selfClipboardAvailable;
            castPort = _selfCastPort;
            discoverable = _selfDiscoverable;
        }

        if (!discoverable)
        {
            return;
        }

        var hello = new HelloFrame
        {
            Kind = "here",
            Id = id,
            Name = name,
            PublicKey = publicKey,
            TcpPort = tcpPort,
            DeviceType = deviceType,
            AppVersion = appVersion,
            ClipboardAvailable = clipboardAvailable,
            CastPort = castPort
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(hello, Wire.Json);

        try
        {
            await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                await _udp.SendAsync(bytes, bytes.Length, endpoint).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private IEnumerable<IPEndPoint> BuildDiscoveryTargets()
    {
        var endpoints = new List<IPEndPoint>
        {
            new(IPAddress.Broadcast, _udpPort)
        };
        var seen = new HashSet<string>(StringComparer.Ordinal) { $"255.255.255.255:{_udpPort}" };

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                IPInterfaceProperties properties;
                try
                {
                    properties = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    var addressBytes = unicast.Address.GetAddressBytes();
                    var broadcastBytes = new byte[4];
                    IPAddress? mask = null;
                    try
                    {
                        mask = unicast.IPv4Mask;
                    }
                    catch
                    {
                        // Some Android builds do not expose a subnet mask through NetworkInterface.
                    }

                    if (mask is null)
                    {
                        if (!OperatingSystem.IsAndroid())
                        {
                            continue;
                        }

                        // Android may not expose the IPv4 mask. Home Wi-Fi networks are
                        // almost always /24; try that directed broadcast in addition to
                        // the limited 255.255.255.255 target added above.
                        broadcastBytes[0] = addressBytes[0];
                        broadcastBytes[1] = addressBytes[1];
                        broadcastBytes[2] = addressBytes[2];
                        broadcastBytes[3] = 255;
                    }
                    else
                    {
                        var maskBytes = mask.GetAddressBytes();
                        var allOnes = 0;
                        for (var i = 0; i < 4; i++)
                        {
                            broadcastBytes[i] = (byte)(addressBytes[i] | (byte)~maskBytes[i]);
                            if (maskBytes[i] == 255)
                            {
                                allOnes++;
                            }
                        }

                        if (allOnes == 4)
                        {
                            continue; // /32 point-to-point or VPN interface
                        }
                    }

                    var broadcast = new IPAddress(broadcastBytes);
                    if (broadcast.Equals(unicast.Address) || broadcast.Equals(IPAddress.Any))
                    {
                        continue;
                    }

                    var key = $"{broadcast}:{_udpPort}";
                    if (seen.Add(key))
                    {
                        endpoints.Add(new IPEndPoint(broadcast, _udpPort));
                    }
                }
            }
        }
        catch
        {
            // Fall back to limited broadcast and explicitly configured targets.
        }

        foreach (var target in _extraTargets)
        {
            endpoints.Add(target);
        }

        return endpoints;
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                // Use the non-token overload: it is the most reliable receive path across
                // Windows and Android runtimes. Disposal closes the socket to unblock it.
                result = await _udp!.ReceiveAsync().ConfigureAwait(false);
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

                // On Windows, an ICMP "port unreachable" from a previous unicast reply can
                // surface on the next receive. Keep listening.
                try
                {
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // Never let one unexpected platform-specific receive failure stop
                // discovery for the rest of the session.
                try
                {
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            HelloFrame? hello;
            try
            {
                hello = JsonSerializer.Deserialize<HelloFrame>(result.Buffer, Wire.Json);
            }
            catch (JsonException)
            {
                continue;
            }

            if (hello is null ||
                hello.App != "ryadom" ||
                hello.V != Wire.Version ||
                string.IsNullOrWhiteSpace(hello.Id) ||
                hello.Id.Length != 64 ||
                hello.TcpPort is <= 0 or > 65535 ||
                string.IsNullOrWhiteSpace(hello.PublicKey))
            {
                continue;
            }

            string fingerprint;
            try
            {
                fingerprint = IdentityCrypto.Fingerprint(Convert.FromBase64String(hello.PublicKey));
            }
            catch (FormatException)
            {
                continue;
            }

            if (!string.Equals(fingerprint, hello.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string selfId;
            lock (_gate)
            {
                selfId = _selfId;
            }

            if (string.Equals(hello.Id, selfId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remote = result.RemoteEndPoint;
            if (remote.Address.IsIPv4MappedToIPv6)
            {
                remote = new IPEndPoint(remote.Address.MapToIPv4(), remote.Port);
            }

            if (remote.AddressFamily != AddressFamily.InterNetwork || IPAddress.Any.Equals(remote.Address))
            {
                continue;
            }

            var name = ConfigStore.SanitizeDisplayName(hello.Name, "Компьютер");
            if (name.Length == 0)
            {
                name = "Компьютер";
            }

            var deviceType = DeviceKinds.Normalize(hello.DeviceType);
            var appVersion = hello.AppVersion ?? "";
            if (appVersion.Length > 40)
            {
                appVersion = appVersion[..40];
            }

            var clipboardAvailable = hello.ClipboardAvailable;
            var castPort = hello.CastPort is > 0 and <= 65535 ? hello.CastPort : 0;
            var changed = false;
            var now = DateTimeOffset.UtcNow;
            bool selfDiscoverable;
            lock (_gate)
            {
                selfDiscoverable = _selfDiscoverable;
                if (!_peers.TryGetValue(hello.Id, out var peer))
                {
                    peer = new PeerState { Id = hello.Id.ToLowerInvariant() };
                    _peers[peer.Id] = peer;
                    changed = true;
                }

                if (!peer.IsOnline ||
                    peer.Name != name ||
                    peer.IpAddress != remote.Address.ToString() ||
                    peer.TcpPort != hello.TcpPort ||
                    peer.PublicKey != hello.PublicKey ||
                    peer.DeviceType != deviceType ||
                    peer.AppVersion != appVersion ||
                    peer.ClipboardAvailable != clipboardAvailable ||
                    peer.CastPort != castPort)
                {
                    changed = true;
                }

                peer.Name = name;
                peer.IpAddress = remote.Address.ToString();
                peer.TcpPort = hello.TcpPort;
                peer.PublicKey = hello.PublicKey;
                peer.DeviceType = deviceType;
                peer.AppVersion = appVersion;
                peer.ClipboardAvailable = clipboardAvailable;
                peer.CastPort = castPort;
                peer.LastSeenUtc = now;
                peer.IsOnline = true;

                var offline = _peers.Values.Where(p => !p.IsOnline).OrderByDescending(p => p.LastSeenUtc).ToList();
                if (offline.Count > 20)
                {
                    foreach (var stale in offline.Skip(20))
                    {
                        _peers.Remove(stale.Id);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                RaisePeersChanged();
            }

            if (hello.Kind == "hello" && selfDiscoverable)
            {
                await SendReplyAsync(remote).ConfigureAwait(false);
            }
        }
    }

    private void PruneOffline()
    {
        var now = DateTimeOffset.UtcNow;
        var changed = false;
        lock (_gate)
        {
            foreach (var peer in _peers.Values)
            {
                if (peer.IsOnline && now - peer.LastSeenUtc > _peerTimeout)
                {
                    peer.IsOnline = false;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RaisePeersChanged();
        }
    }

    private void RaisePeersChanged()
    {
        lock (_notifyGate)
        {
            var snapshot = GetPeersSnapshot();
            try
            {
                PeersChanged?.Invoke(snapshot);
            }
            catch
            {
                // A UI subscriber must not break network discovery.
            }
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
            _cts.Cancel();
        }
        catch
        {
        }

        try
        {
            _udp?.Dispose();
        }
        catch
        {
        }

        _udp = null;
        // The CTS is shared with fire-and-forget announcement tasks. Cancel it, but let
        // the GC reclaim it once those tasks observe cancellation.
    }
}
