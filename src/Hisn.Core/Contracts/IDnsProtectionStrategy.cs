using Hisn.Core.Models;

namespace Hisn.Core.Contracts;

/// <summary>
/// Abstraction for DNS protection strategies.
/// Phase 1 employs SystemAdapterDnsEngine (OS network adapter DNS locking + WFP user-mode filtering).
/// Phase 3 introduces LocalProxyDnsEngine (127.0.0.1:53 proxy with zero-allocation domain matching)
/// plugged seamlessly behind this exact same contract without service/UI code modifications.
/// </summary>
public interface IDnsProtectionStrategy
{
    string StrategyName { get; }

    Task<ShieldResult> ActivateDnsProtectionAsync(
        DnsEndpointConfig endpointConfig,
        DevicePolicyBundle policy,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> DeactivateDnsProtectionAsync(CancellationToken cancellationToken = default);

    Task<ShieldStatus> EvaluateHealthAsync(CancellationToken cancellationToken = default);
}
