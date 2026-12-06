using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeNetworkGateway
{
    Task<ShieldResult> SetAdapterDnsServersAsync(
        IReadOnlyList<string> primaryIpv4,
        IReadOnlyList<string> primaryIpv6,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> ResetAdapterDnsToDhcpAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetCurrentDnsAddressesAsync(CancellationToken cancellationToken = default);

    Task<bool> IsLockedToExpectedDnsAsync(
        IReadOnlyList<string> expectedIpv4,
        IReadOnlyList<string> expectedIpv6,
        CancellationToken cancellationToken = default);

    Task<bool> IsCleanStateAsync(CancellationToken cancellationToken = default);

    Task FlushDnsCacheAsync(CancellationToken cancellationToken = default);
}
