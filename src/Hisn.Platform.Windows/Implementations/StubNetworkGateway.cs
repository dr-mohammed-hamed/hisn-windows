using System.Net;
using System.Net.Sockets;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubNetworkGateway : ISafeNetworkGateway
{
    private readonly object _syncRoot = new();
    private string[] _appliedIpv4 = [];
    private string[] _appliedIpv6 = [];

    public Task<ShieldResult> SetAdapterDnsServersAsync(
        IReadOnlyList<string> primaryIpv4,
        IReadOnlyList<string> primaryIpv6,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryIpv4);
        ArgumentNullException.ThrowIfNull(primaryIpv6);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryValidateAddresses(primaryIpv4, AddressFamily.InterNetwork, out var ipv4Error))
        {
            return Task.FromResult(ShieldResult.Fail("Network-Adapter-Dns-Lock-Stub", ipv4Error));
        }

        if (!TryValidateAddresses(primaryIpv6, AddressFamily.InterNetworkV6, out var ipv6Error))
        {
            return Task.FromResult(ShieldResult.Fail("Network-Adapter-Dns-Lock-Stub", ipv6Error));
        }

        lock (_syncRoot)
        {
            _appliedIpv4 = [.. primaryIpv4];
            _appliedIpv6 = [.. primaryIpv6];
        }

        return Task.FromResult(ShieldResult.Ok("Network-Adapter-Dns-Lock-Stub"));
    }

    public Task<ShieldResult> ResetAdapterDnsToDhcpAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _appliedIpv4 = [];
            _appliedIpv6 = [];
        }

        return Task.FromResult(ShieldResult.Ok("Network-Adapter-Dns-Lock-Stub"));
    }

    public Task<IReadOnlyList<string>> GetCurrentDnsAddressesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            string[] snapshot = [.. _appliedIpv4, .. _appliedIpv6];
            return Task.FromResult<IReadOnlyList<string>>(snapshot);
        }
    }

    public Task<bool> IsLockedToExpectedDnsAsync(
        IReadOnlyList<string> expectedIpv4,
        IReadOnlyList<string> expectedIpv6,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedIpv4);
        ArgumentNullException.ThrowIfNull(expectedIpv6);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            if (_appliedIpv4.Length == 0 || expectedIpv4.Count == 0)
            {
                return Task.FromResult(false);
            }

            var allowedV4 = new HashSet<string>(expectedIpv4, StringComparer.OrdinalIgnoreCase);
            if (!_appliedIpv4.All(allowedV4.Contains))
            {
                return Task.FromResult(false);
            }

            if (expectedIpv6.Count > 0)
            {
                if (_appliedIpv6.Length == 0)
                {
                    return Task.FromResult(false);
                }

                var allowedV6 = new HashSet<string>(expectedIpv6, StringComparer.OrdinalIgnoreCase);
                if (!_appliedIpv6.All(allowedV6.Contains))
                {
                    return Task.FromResult(false);
                }
            }

            return Task.FromResult(true);
        }
    }

    public Task<bool> IsCleanStateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            return Task.FromResult(_appliedIpv4.Length == 0 && _appliedIpv6.Length == 0);
        }
    }

    public Task FlushDnsCacheAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private static bool TryValidateAddresses(
        IReadOnlyList<string> addresses,
        AddressFamily expectedFamily,
        out string errorMessage)
    {
        foreach (var raw in addresses)
        {
            if (!IPAddress.TryParse(raw, out var parsed) || parsed.AddressFamily != expectedFamily)
            {
                errorMessage = $"Invalid {expectedFamily} DNS address '{raw}'.";
                return false;
            }
        }

        errorMessage = string.Empty;
        return true;
    }
}
