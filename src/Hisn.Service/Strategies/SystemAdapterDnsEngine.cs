using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.Dns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Strategies;

/// <summary>
/// Phase 2 Primary Strategy: Combines embedded Local DNS Proxy (127.0.0.1:53 -> Family DoH)
/// with OS network adapter IPv4/IPv6 DNS locking, WFP Port 53 &amp; DoH outbound restriction,
/// and Enterprise Browser policies (with automatic fallback to direct Family DNS if port 53 is busy).
/// </summary>
public sealed class SystemAdapterDnsEngine : IDnsProtectionStrategy, IDisposable
{
    private sealed record AppliedSnapshot(
        DevicePolicyBundle Policy,
        DnsEndpointConfig Endpoint,
        IReadOnlyList<string> ExpectedAdapterIpv4,
        IReadOnlyList<string> ExpectedAdapterIpv6,
        IReadOnlyList<string> AllowedDohIps);

    private readonly ISafeNetworkGateway _networkGateway;
    private readonly ISafeWfpGateway _wfpGateway;
    private readonly ISafeBrowserPolicyGateway _browserPolicyGateway;
    private readonly LocalDnsProxyServer? _localDnsProxy;
    private readonly ILogger<SystemAdapterDnsEngine>? _logger;
    private readonly SemaphoreSlim _strategyLock = new(1, 1);
    private AppliedSnapshot? _lastSnapshot;

    public SystemAdapterDnsEngine(
        ISafeNetworkGateway networkGateway,
        ISafeWfpGateway wfpGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway)
        : this(networkGateway, wfpGateway, browserPolicyGateway, localDnsProxy: null, logger: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public SystemAdapterDnsEngine(
        ISafeNetworkGateway networkGateway,
        ISafeWfpGateway wfpGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway,
        LocalDnsProxyServer? localDnsProxy,
        ILogger<SystemAdapterDnsEngine>? logger = null)
    {
        _networkGateway = networkGateway ?? throw new ArgumentNullException(nameof(networkGateway));
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _browserPolicyGateway = browserPolicyGateway ?? throw new ArgumentNullException(nameof(browserPolicyGateway));
        _localDnsProxy = localDnsProxy;
        _logger = logger;
    }

    public string StrategyName => "SystemAdapterDnsEngine-v2.0";

    public async Task<ShieldResult> ActivateDnsProtectionAsync(
        DnsEndpointConfig endpointConfig,
        DevicePolicyBundle policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpointConfig);
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.DnsProtectionMode == DnsProtectionMode.Off)
        {
            return await DeactivateDnsProtectionAsync(cancellationToken).ConfigureAwait(false);
        }

        if (policy.DnsProtectionMode == DnsProtectionMode.Custom ||
            policy.FamilyDnsProvider == FamilyDnsProvider.Custom)
        {
            return ShieldResult.Fail(StrategyName, "Custom DNS endpoints are not supported.");
        }

        await _strategyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previousSnapshot = Volatile.Read(ref _lastSnapshot);
            IReadOnlyList<string> adapterIpv4 = endpointConfig.Ipv4Addresses;
            IReadOnlyList<string> adapterIpv6 = endpointConfig.Ipv6Addresses;
            var updatedProxyPolicy = false;
            var proxyPolicyChanged = false;

            if (_localDnsProxy is not null)
            {
                proxyPolicyChanged = _localDnsProxy.UpdateRuntimePolicy(policy);
                updatedProxyPolicy = true;

                if (policy.EffectiveLocalDns.Enabled)
                {
                    var localStarted = _localDnsProxy.IsRunning || await _localDnsProxy.TryStartAsync(cancellationToken).ConfigureAwait(false);
                    if (localStarted)
                    {
                        adapterIpv4 = ["127.0.0.1"];
                        adapterIpv6 = _localDnsProxy.IsIpv6Bound ? ["::1"] : endpointConfig.Ipv6Addresses;

                        if (proxyPolicyChanged)
                        {
                            await _networkGateway.FlushDnsCacheAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        _logger?.LogWarning("Local DNS Proxy could not bind port 53; falling back to direct Family DNS ({Provider}).", policy.FamilyDnsProvider);
                    }
                }
                else
                {
                    await _localDnsProxy.StopAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            // Permit Family DNS DoH IPs on port 443 when Local DNS uses upstream DoH (or browser DoH is not disabled).
            IReadOnlyList<string> allowedDohIps = (_localDnsProxy is { IsRunning: true } && policy.EffectiveLocalDns.UseUpstreamDoh)
                || !policy.EffectiveBrowserShield.EnforceDohDisabled
                ? [.. endpointConfig.Ipv4Addresses, .. endpointConfig.Ipv6Addresses]
                : [];

            // Apply all three defense-in-depth layers independently so a transient NIC error does not skip WFP/Browser hardening.
            var netResult = await _networkGateway.SetAdapterDnsServersAsync(
                adapterIpv4,
                adapterIpv6,
                cancellationToken).ConfigureAwait(false);

            var wfpAlreadyValid = await _wfpGateway.VerifyPolicyFiltersAsync(
                endpointConfig.Ipv4Addresses,
                endpointConfig.Ipv6Addresses,
                allowedDohIps,
                policy.EffectiveNetworkShield,
                cancellationToken).ConfigureAwait(false);

            var wfpResult = wfpAlreadyValid
                ? ShieldResult.Ok(nameof(ISafeWfpGateway))
                : await _wfpGateway.RegisterFamilyDnsFiltersAsync(
                    endpointConfig.Ipv4Addresses,
                    endpointConfig.Ipv6Addresses,
                    allowedDohIps,
                    policy.EffectiveNetworkShield,
                    cancellationToken).ConfigureAwait(false);

            var browserResult = await _browserPolicyGateway.ApplyEnterpriseBrowserPoliciesAsync(
                blockIncognito: policy.BrowserIncognitoBlocked,
                enforceSafeSearch: policy.SafeSearchEnforced,
                youTubeLevel: policy.YouTubeRestrictedLevel,
                browserConfig: policy.EffectiveBrowserShield,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var errors = new List<string>();
            if (!netResult.Success)
            {
                errors.Add($"Network: {netResult.ErrorMessage}");
            }
            if (!wfpResult.Success)
            {
                errors.Add($"WFP: {wfpResult.ErrorMessage}");
            }
            if (!browserResult.Success)
            {
                errors.Add($"Browser: {browserResult.ErrorMessage}");
            }

            if (errors.Count == 0)
            {
                Volatile.Write(
                    ref _lastSnapshot,
                    new AppliedSnapshot(policy, endpointConfig, adapterIpv4, adapterIpv6, allowedDohIps));
                return ShieldResult.Ok(StrategyName);
            }

            if (updatedProxyPolicy && previousSnapshot is not null && _localDnsProxy is not null)
            {
                var rolledBack = _localDnsProxy.UpdateRuntimePolicy(previousSnapshot.Policy);
                if (rolledBack && _localDnsProxy.IsRunning)
                {
                    await _networkGateway.FlushDnsCacheAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return ShieldResult.Fail(StrategyName, string.Join("; ", errors));
        }
        finally
        {
            _strategyLock.Release();
        }
    }

    public async Task<ShieldResult> DeactivateDnsProtectionAsync(CancellationToken cancellationToken = default)
    {
        await _strategyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_localDnsProxy is not null)
            {
                await _localDnsProxy.StopAsync(cancellationToken).ConfigureAwait(false);
            }

            var wfpResult = await _wfpGateway.RemoveFamilyDnsFiltersAsync(cancellationToken).ConfigureAwait(false);
            var netResult = await _networkGateway.ResetAdapterDnsToDhcpAsync(cancellationToken).ConfigureAwait(false);
            var browserResult = await _browserPolicyGateway.RemoveEnterpriseBrowserPoliciesAsync(cancellationToken).ConfigureAwait(false);

            Volatile.Write(ref _lastSnapshot, null);

            var errors = new List<string>();
            if (!wfpResult.Success)
            {
                errors.Add($"WFP: {wfpResult.ErrorMessage}");
            }
            if (!netResult.Success)
            {
                errors.Add($"Network: {netResult.ErrorMessage}");
            }
            if (!browserResult.Success)
            {
                errors.Add($"Browser: {browserResult.ErrorMessage}");
            }

            return errors.Count == 0
                ? ShieldResult.Ok(StrategyName)
                : ShieldResult.Fail(StrategyName, string.Join("; ", errors));
        }
        finally
        {
            _strategyLock.Release();
        }
    }

    public async Task<ShieldStatus> EvaluateHealthAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = Volatile.Read(ref _lastSnapshot);

        bool isWfpActive;
        if (snapshot is not null)
        {
            isWfpActive = await _wfpGateway.VerifyPolicyFiltersAsync(
                snapshot.Endpoint.Ipv4Addresses,
                snapshot.Endpoint.Ipv6Addresses,
                snapshot.AllowedDohIps,
                snapshot.Policy.EffectiveNetworkShield,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            isWfpActive = await _wfpGateway.AreFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        }

        var isBrowserActive = snapshot is not null
            ? await _browserPolicyGateway.ArePoliciesEnforcedAsync(
                snapshot.Policy.BrowserIncognitoBlocked,
                snapshot.Policy.SafeSearchEnforced,
                snapshot.Policy.YouTubeRestrictedLevel,
                snapshot.Policy.EffectiveBrowserShield,
                cancellationToken).ConfigureAwait(false)
            : await _browserPolicyGateway.ArePoliciesEnforcedAsync(cancellationToken).ConfigureAwait(false);

        var dnsAddresses = await _networkGateway.GetCurrentDnsAddressesAsync(cancellationToken).ConfigureAwait(false);
        var isNetworkLocked = snapshot is not null
            ? await _networkGateway.IsLockedToExpectedDnsAsync(
                snapshot.ExpectedAdapterIpv4,
                snapshot.ExpectedAdapterIpv6,
                cancellationToken).ConfigureAwait(false)
            : !await _networkGateway.IsCleanStateAsync(cancellationToken).ConfigureAwait(false);

        ShieldState state;
        if (isWfpActive && isBrowserActive && isNetworkLocked)
        {
            state = ShieldState.Active;
        }
        else if (!isWfpActive && !isBrowserActive && !isNetworkLocked)
        {
            state = ShieldState.Inactive;
        }
        else
        {
            state = ShieldState.Degraded;
        }

        var localProxyLabel = _localDnsProxy?.IsRunning == true ? "127.0.0.1:53" : "Direct";
        return new ShieldStatus(
            ShieldName: StrategyName,
            State: state,
            Details: $"LocalDNS: {localProxyLabel}, WFP: {isWfpActive}, BrowserPolicies: {isBrowserActive}, NetworkDnsLocked: {isNetworkLocked} ({dnsAddresses.Count} addresses)",
            LastCheckedUtc: DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _strategyLock.Dispose();
    }
}
