using Hisn.Core.Contracts;
using Hisn.Core.Models;

namespace Hisn.Service.Shields;

public sealed class DnsProtectionShield : IProtectionShield
{
    private readonly IDnsProtectionStrategy _dnsStrategy;

    public DnsProtectionShield(IDnsProtectionStrategy dnsStrategy)
    {
        _dnsStrategy = dnsStrategy ?? throw new ArgumentNullException(nameof(dnsStrategy));
    }

    public string Name => _dnsStrategy.StrategyName;

    public Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.DnsProtectionMode == DnsProtectionMode.Off)
        {
            return _dnsStrategy.DeactivateDnsProtectionAsync(cancellationToken);
        }

        if (policy.DnsProtectionMode == DnsProtectionMode.Custom ||
            !DnsEndpointConfig.TryResolve(policy.FamilyDnsProvider, out var endpoint))
        {
            return Task.FromResult(ShieldResult.Fail(
                Name,
                $"Custom DNS provider '{policy.FamilyDnsProvider}' / mode '{policy.DnsProtectionMode}' is not supported in Phase 1."));
        }

        return _dnsStrategy.ActivateDnsProtectionAsync(endpoint, policy, cancellationToken);
    }

    public Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        return _dnsStrategy.EvaluateHealthAsync(cancellationToken);
    }

    public Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default)
    {
        return _dnsStrategy.DeactivateDnsProtectionAsync(cancellationToken);
    }
}
