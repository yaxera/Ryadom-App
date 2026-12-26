using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Ryadom.Core;

namespace Ryadom.PeerFixture;

/// <summary>
/// Headless peer used only for end-to-end UI checks during development.
/// It advertises on localhost, accepts incoming offers, and sends files when
/// a trigger.txt file appears in its profile directory.
/// </summary>
internal static class Program
{
    private static readonly ConcurrentDictionary<string, TransferStatus> LastStatuses = new();
    private static string _profile = "";
    private static string _modeFile = "";

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            options[args[i]] = args[i + 1];
        }

        if (!options.TryGetValue("--profile", out var profile))
        {
            Console.Error.WriteLine("Usage: --profile <dir> [--name <name>] [--tcp-port <port>] [--udp-port <port>] [--target-udp <port>]");
            return 2;
        }

        _profile = Path.GetFullPath(profile);
        Directory.CreateDirectory(_profile);
        _modeFile = Path.Combine(_profile, "mode.txt");
        if (!File.Exists(_modeFile))
        {
            File.WriteAllText(_modeFile, "accept");
        }

        var name = options.GetValueOrDefault("--name", "Мастерская-ПК");
        var tcpPort = int.Parse(options.GetValueOrDefault("--tcp-port", "0"));
        var udpPort = int.Parse(options.GetValueOrDefault("--udp-port", "49322"));
        var targetUdpPort = int.Parse(options.GetValueOrDefault("--target-udp", "47820"));
        var inbox = options.TryGetValue("--inbox", out var customInbox) ? customInbox : Path.Combine(_profile, "inbox");

        var coordinator = new TransferCoordinator(
            new ConfigStore(Path.Combine(_profile, "profile")),
            new CoordinatorOptions
            {
                TcpPortOverride = tcpPort,
                UdpPortOverride = udpPort,
                ExtraDiscoveryTargets = new[] { new IPEndPoint(IPAddress.Loopback, targetUdpPort) },
                AnnounceInterval = TimeSpan.FromMilliseconds(400),
                PeerTimeout = TimeSpan.FromMilliseconds(2200)
            });
        coordinator.UpdateDisplayName(name);
        coordinator.SetReceiveFolder(inbox);

        coordinator.OfferReceived += request =>
        {
            var mode = ReadMode();
            var accept = mode != "decline";
            var remember = mode == "remember";
            Console.WriteLine($"OFFER {request.TransferId} from=\"{request.SenderName}\" files={request.Files.Count} bytes={request.TotalBytes} mode={mode}");
            coordinator.RespondToOffer(request.TransferId, accept, remember);
        };
        coordinator.TransfersChanged += snapshot =>
        {
            lock (LastStatuses)
            {
                if (LastStatuses.TryGetValue(snapshot.Id, out var old) && old == snapshot.Status)
                {
                    return;
                }

                LastStatuses[snapshot.Id] = snapshot.Status;
            }

            Console.WriteLine($"TRANSFER {snapshot.Id} {snapshot.Direction} {snapshot.Status} {snapshot.BytesTransferred}/{snapshot.TotalBytes} peer=\"{snapshot.PeerName}\" message=\"{snapshot.Message}\"");
        };
        coordinator.PeersChanged += peers =>
        {
            foreach (var peer in peers.Where(p => p.IsOnline))
            {
                Console.WriteLine($"PEER-ONLINE {peer.Id[..8]} \"{peer.Name}\" {peer.IpAddress}:{peer.TcpPort}");
            }
        };

        try
        {
            coordinator.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FIXTURE-START-ERROR " + ex.Message);
            return 1;
        }

        Console.WriteLine($"READY name=\"{name}\" id={coordinator.DeviceId[..8]} tcp={coordinator.TcpPort} udp={coordinator.UdpPort} inbox=\"{coordinator.ReceiveFolder}\"");
        var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        var trigger = Path.Combine(_profile, "trigger.txt");
        var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                if (File.Exists(trigger))
                {
                    var raw = File.ReadAllText(trigger).Trim().Trim('"');
                    File.Delete(trigger);
                    if (!string.IsNullOrWhiteSpace(raw) && processed.Add(raw))
                    {
                        SendTriggered(coordinator, raw);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("TRIGGER-ERROR " + ex.Message);
            }

            try
            {
                await Task.Delay(180, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        coordinator.Dispose();
        return 0;
    }

    private static void SendTriggered(TransferCoordinator coordinator, string path)
    {
        var peer = coordinator.GetPeers().FirstOrDefault(p => p.IsOnline);
        if (peer is null)
        {
            Console.WriteLine("TRIGGER-NO-PEER");
            return;
        }

        var staged = Stager.StagePaths(new[] { path });
        if (staged.Warnings.Count > 0)
        {
            Console.WriteLine("TRIGGER-STAGE-WARNING " + string.Join(" ", staged.Warnings));
        }

        var sources = staged.Groups.SelectMany(g => g.Files).ToList();
        if (sources.Count == 0)
        {
            return;
        }

        try
        {
            var id = coordinator.BeginSend(peer.Id, sources);
            Console.WriteLine($"TRIGGER-SENT {id} to=\"{peer.Name}\" files={sources.Count} bytes={sources.Sum(s => s.Size)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("TRIGGER-SEND-ERROR " + ex.Message);
        }
    }

    private static string ReadMode()
    {
        try
        {
            return File.ReadAllText(_modeFile).Trim().ToLowerInvariant();
        }
        catch
        {
            return "accept";
        }
    }
}
