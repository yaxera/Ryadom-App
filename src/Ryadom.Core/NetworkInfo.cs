using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ryadom.Core;

internal static class NetworkInfo
{
    public static string GetPrimaryLocalIpv4()
    {
        try
        {
            var candidates = new List<(IPAddress Address, int Priority)>();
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

                var hasGateway = properties.GatewayAddresses.Any(
                    g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var unicast in properties.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(address) ||
                        address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var priority = 0;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    {
                        priority += 20;
                    }

                    if (!hasGateway)
                    {
                        priority += 5;
                    }

                    var text = address.ToString();
                    if (text.StartsWith("192.168.", StringComparison.Ordinal) ||
                        text.StartsWith("10.", StringComparison.Ordinal) ||
                        IsPrivate172(text))
                    {
                        priority -= 2;
                    }

                    candidates.Add((address, priority));
                }
            }

            var best = candidates.OrderBy(c => c.Priority).FirstOrDefault();
            if (best.Address is not null)
            {
                return best.Address.ToString();
            }
        }
        catch
        {
        }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            return ((IPEndPoint)socket.LocalEndPoint!).Address.ToString();
        }
        catch
        {
            return "";
        }
    }

    private static bool IsPrivate172(string address)
    {
        var parts = address.Split('.');
        return parts.Length == 4 &&
               int.TryParse(parts[0], out var first) &&
               int.TryParse(parts[1], out var second) &&
               first == 172 && second is >= 16 and <= 31;
    }
}
