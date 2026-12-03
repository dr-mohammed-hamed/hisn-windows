using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Hisn.Platform.Windows.Helpers;

public static class WfpAddressHelper
{
    public static uint ToWfpIpv4HostOrder(IPAddress ipv4)
    {
        ArgumentNullException.ThrowIfNull(ipv4);
        if (ipv4.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException($"Expected IPv4 address, got {ipv4.AddressFamily}.", nameof(ipv4));
        }

        Span<byte> bytes = stackalloc byte[4];
        if (!ipv4.TryWriteBytes(bytes, out var written) || written != 4)
        {
            throw new ArgumentException("Failed to extract 4 IPv4 address bytes.", nameof(ipv4));
        }

        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    public static byte[] ToWfpIpv6NetworkBytes(IPAddress ipv6)
    {
        ArgumentNullException.ThrowIfNull(ipv6);
        if (ipv6.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw new ArgumentException($"Expected IPv6 address, got {ipv6.AddressFamily}.", nameof(ipv6));
        }

        return ipv6.GetAddressBytes();
    }

    public static (uint Addr, uint Mask) ParseIpv4Cidr(string cidr)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cidr);

        var slashIndex = cidr.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex <= 0 || slashIndex == cidr.Length - 1)
        {
            throw new FormatException($"Invalid IPv4 CIDR notation: '{cidr}'.");
        }

        var ipPart = cidr[..slashIndex];
        var prefixPart = cidr[(slashIndex + 1)..];

        if (!IPAddress.TryParse(ipPart, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new FormatException($"Invalid IPv4 address in CIDR: '{cidr}'.");
        }

        if (!int.TryParse(prefixPart, out var prefixLength) || prefixLength < 0 || prefixLength > 32)
        {
            throw new FormatException($"Invalid IPv4 prefix length in CIDR: '{cidr}'.");
        }

        var addr = ToWfpIpv4HostOrder(ip);
        var mask = prefixLength == 0 ? 0u : 0xFFFFFFFFu << (32 - prefixLength);
        return (addr & mask, mask);
    }
}
