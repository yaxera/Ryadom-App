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
    private bool _disposed;
    private bool _started;
    private int _announceCount;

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
        bool enableSubnetProbes = false)
    {
        _selfId = selfId;
        _selfName = selfName;
        _selfPublicKey = selfPublicKey;
        _selfTcpPort = selfTcpPort;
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
        lock (_gate)
        {
            _selfName = name;
            _selfTcpPort = tcpPort;
        }

        if (_started && !_disposed)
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
        state.PublicKey);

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
        lock (_gate)
        {
            id = _selfId;
            name = _selfName;
            publicKey = _selfPublicKey;
            tcpPort = _selfTcpPort;
        }

        var hello = new HelloFrame
        {
            Kind = "hello",
            Id = id,
            Name = name,
            PublicKey = publicKey,
            TcpPort = tcpPort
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
        var probes = new List<IPEndPoint>();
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
                            probes.Add(new IPEndPoint(candidate, _udpPort));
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
        lock (_gate)
        {
            id = _selfId;
            name = _selfName;
            publicKey = _selfPublicKey;
            tcpPort = _selfTcpPort;
        }

        var hello = new HelloFrame
        {
            Kind = "here",
            Id = id,
            Name = name,
            PublicKey = publicKey,
            TcpPort = tcpPort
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

            var changed = false;
            var now = DateTimeOffset.UtcNow;
            lock (_gate)
            {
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
                    peer.PublicKey != hello.PublicKey)
                {
                    changed = true;
                }

                peer.Name = name;
                peer.IpAddress = remote.Address.ToString();
                peer.TcpPort = hello.TcpPort;
                peer.PublicKey = hello.PublicKey;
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

            if (hello.Kind == "hello")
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
