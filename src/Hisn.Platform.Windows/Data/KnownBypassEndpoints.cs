using System.Net;
using System.Net.Sockets;

namespace Hisn.Platform.Windows.Data;

public static class KnownBypassEndpoints
{
    public static readonly IReadOnlyList<string> PublicDohIpv4 =
    [
        // Cloudflare Standard
        "1.1.1.1", "1.0.0.1", "1.1.1.2", "1.0.0.2",
        // Google Public DNS
        "8.8.8.8", "8.8.4.4",
        // Quad9
        "9.9.9.9", "149.112.112.112",
        // OpenDNS Standard
        "208.67.222.222", "208.67.220.220",
        // AdGuard Standard (Non-Family)
        "94.140.14.14", "94.140.15.15",
        // NextDNS Anycast
        "45.90.28.0", "45.90.30.0",
        // Control D Unfiltered
        "76.76.2.0", "76.76.10.0",
        // CleanBrowsing Security (Non-Family)
        "185.228.168.9", "185.228.169.9"
    ];

    public static readonly IReadOnlyList<string> PublicDohIpv6 =
    [
        // Cloudflare Standard
        "2606:4700:4700::1111", "2606:4700:4700::1001",
        // Google Public DNS
        "2001:4860:4860::8888", "2001:4860:4860::8844",
        // Quad9
        "2620:fe::fe", "2620:fe::9",
        // AdGuard Standard
        "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff",
        // OpenDNS
        "2620:119:35::35", "2620:119:53::53"
    ];

    public static readonly IReadOnlyList<(byte Protocol, ushort Port, string Label)> CommonVpnPorts =
    [
        (17, 1194, "OpenVPN-UDP"),
        (6, 1194, "OpenVPN-TCP"),
        (17, 51820, "WireGuard-UDP"),
        (17, 500, "IKEv2-UDP-500"),
        (17, 4500, "IKEv2-NAT-T-4500"),
        (6, 1723, "PPTP-TCP")
    ];

    public static IReadOnlyList<string> GetBlockedDohIpv4(IEnumerable<string> allowedIps)
    {
        ArgumentNullException.ThrowIfNull(allowedIps);
        return FilterAllowedIps(PublicDohIpv4, allowedIps, AddressFamily.InterNetwork);
    }

    public static IReadOnlyList<string> GetBlockedDohIpv6(IEnumerable<string> allowedIps)
    {
        ArgumentNullException.ThrowIfNull(allowedIps);
        return FilterAllowedIps(PublicDohIpv6, allowedIps, AddressFamily.InterNetworkV6);
    }

    private static List<string> FilterAllowedIps(
        IReadOnlyList<string> candidates,
        IEnumerable<string> allowedIps,
        AddressFamily family)
    {
        var allowedSet = new HashSet<IPAddress>();
        foreach (var raw in allowedIps)
        {
            if (IPAddress.TryParse(raw, out var parsed) && parsed.AddressFamily == family)
            {
                allowedSet.Add(parsed);
            }
        }

        var result = new List<string>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (IPAddress.TryParse(candidate, out var parsed) &&
                parsed.AddressFamily == family &&
                !allowedSet.Contains(parsed))
            {
                result.Add(parsed.ToString());
            }
        }

        return result;
    }
}
