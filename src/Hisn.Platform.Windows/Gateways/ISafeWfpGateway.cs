using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeWfpGateway
{
    Task<ShieldResult> RegisterFamilyDnsFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> RemoveFamilyDnsFiltersAsync(CancellationToken cancellationToken = default);

    Task<bool> AreFiltersRegisteredAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyPolicyFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default);
}
