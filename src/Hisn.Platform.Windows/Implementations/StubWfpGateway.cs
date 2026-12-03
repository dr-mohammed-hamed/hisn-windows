using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubWfpGateway : ISafeWfpGateway
{
    private readonly object _syncRoot = new();
    private bool _isRegistered;
    private NetworkShieldConfig? _lastConfig;
    private string[] _lastIpv4 = [];
    private string[] _lastIpv6 = [];

    public Task<ShieldResult> RegisterFamilyDnsFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedIpv4DnsIps);
        ArgumentNullException.ThrowIfNull(allowedIpv6DnsIps);
        ArgumentNullException.ThrowIfNull(allowedDohIps);
        ArgumentNullException.ThrowIfNull(networkConfig);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _isRegistered = true;
            _lastConfig = networkConfig;
            _lastIpv4 = [.. allowedIpv4DnsIps];
            _lastIpv6 = [.. allowedIpv6DnsIps];
        }

        return Task.FromResult(ShieldResult.Ok("WFP-Outbound-Dns-Restrictor-Stub"));
    }

    public Task<ShieldResult> RemoveFamilyDnsFiltersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _isRegistered = false;
            _lastConfig = null;
            _lastIpv4 = [];
            _lastIpv6 = [];
        }

        return Task.FromResult(ShieldResult.Ok("WFP-Outbound-Dns-Restrictor-Stub"));
    }

    public Task<bool> AreFiltersRegisteredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            return Task.FromResult(_isRegistered);
        }
    }

    public Task<bool> VerifyPolicyFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedIpv4DnsIps);
        ArgumentNullException.ThrowIfNull(allowedIpv6DnsIps);
        ArgumentNullException.ThrowIfNull(allowedDohIps);
        ArgumentNullException.ThrowIfNull(networkConfig);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            var matches = _isRegistered
                && Equals(_lastConfig, networkConfig)
                && _lastIpv4.SequenceEqual(allowedIpv4DnsIps, StringComparer.OrdinalIgnoreCase)
                && _lastIpv6.SequenceEqual(allowedIpv6DnsIps, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(matches);
        }
    }
}
