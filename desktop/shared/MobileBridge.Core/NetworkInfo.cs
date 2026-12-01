using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MobileBridge.Core;

public sealed record InterfaceInfo(
    string Name, string Description, NetworkInterfaceType Type, bool IsWireless,
    IReadOnlyList<(IPAddress Address, int PrefixLength)> IPv4, IReadOnlyList<IPAddress> Gateways)
{
    /// <summary>Dirección de difusión dirigida de cada subred IPv4.</summary>
    public IEnumerable<IPAddress> BroadcastAddresses => IPv4.Select(a => NetworkInfo.Broadcast(a.Address, a.PrefixLength));
}

/// <summary>Información de interfaces activas y puertas de enlace (IPv4).</summary>
public static class NetworkInfo
{
    public static IReadOnlyList<InterfaceInfo> ActiveInterfaces()
    {
        var list = new List<InterfaceInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties p;
            try { p = ni.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            var v4 = p.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(u => (u.Address, u.PrefixLength)).ToList();
            if (v4.Count == 0) continue;
            var gws = p.GatewayAddresses.Select(g => g.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)).ToList();
            list.Add(new InterfaceInfo(ni.Name, ni.Description, ni.NetworkInterfaceType,
                ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, v4, gws));
        }
        return list;
    }

    public static IPAddress Broadcast(IPAddress addr, int prefix)
    {
        var b = addr.GetAddressBytes();
        uint ip = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        uint bc = ip | ~mask;
        return new IPAddress(new[] { (byte)(bc >> 24), (byte)(bc >> 16), (byte)(bc >> 8), (byte)bc });
    }
}
