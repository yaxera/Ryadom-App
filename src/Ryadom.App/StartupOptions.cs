using System.Net;
using Ryadom.Core;

namespace Ryadom.App;

internal sealed class StartupOptions
{
    public string? ProfileDirectory { get; private set; }
    public int? TcpPort { get; private set; }
    public int? UdpPort { get; private set; }
    public List<IPEndPoint> ExtraPeers { get; } = new();

    public static StartupOptions Parse(string[] args)
    {
        var options = new StartupOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? NextValue()
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"После параметра {arg} не указано значение.");
                }

                return args[++i];
            }

            switch (arg.ToLowerInvariant())
            {
                case "--profile":
                    options.ProfileDirectory = Path.GetFullPath(NextValue()!);
                    break;
                case "--tcp-port":
                    options.TcpPort = ParsePort(NextValue(), arg);
                    break;
                case "--udp-port":
                    options.UdpPort = ParsePort(NextValue(), arg);
                    break;
                case "--peer":
                    foreach (var raw in NextValue()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        options.ExtraPeers.Add(ParseEndpoint(raw));
                    }

                    break;
            }
        }

        return options;
    }

    public CoordinatorOptions ToCoordinatorOptions(string appVersion = "", string deviceType = "") => new()
    {
        TcpPortOverride = TcpPort,
        UdpPortOverride = UdpPort,
        ExtraDiscoveryTargets = ExtraPeers.ToArray(),
        AppVersion = appVersion,
        DeviceType = deviceType
    };

    private static int ParsePort(string? text, string arg)
    {
        if (!int.TryParse(text, out var port) || port is < 0 or > 65535)
        {
            throw new ArgumentException($"Некорректный порт для {arg}: {text}");
        }

        return port;
    }

    private static IPEndPoint ParseEndpoint(string value)
    {
        var parts = value.LastIndexOf(':');
        if (parts <= 0 || !int.TryParse(value[(parts + 1)..], out var port) || port is <= 0 or > 65535)
        {
            throw new ArgumentException($"Некорректный адрес для --peer: {value}. Пример: 192.168.1.5:47820");
        }

        var host = value[..parts].Trim('[', ']');
        if (!IPAddress.TryParse(host, out var address))
        {
            var resolved = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (resolved is null)
            {
                throw new ArgumentException($"Не удалось определить IPv4-адрес: {host}");
            }

            address = resolved;
        }

        return new IPEndPoint(address, port);
    }
}
