using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.Strategies;
using Xunit;

namespace Hisn.Tests;

public sealed class SystemAdapterDnsEngineTests
{
    [Fact]
    public async Task ActivateDnsProtectionAsync_AppliesNetworkWfpAndBrowserPolicies()
    {
        var net = new SpyNetworkGateway();
        var wfp = new SpyWfpGateway();
        var browser = new SpyBrowserPolicyGateway();

        var engine = new SystemAdapterDnsEngine(net, wfp, browser);
        var endpoint = DnsEndpointConfig.CloudflareFamily;
        var policy = DevicePolicyBundle.Default;

        var result = await engine.ActivateDnsProtectionAsync(endpoint, policy);

        Assert.True(result.Success);
        Assert.Equal(endpoint.Ipv4Addresses, net.LastIpv4);
        Assert.Equal(endpoint.Ipv6Addresses, net.LastIpv6);
        Assert.Equal(endpoint.Ipv4Addresses, wfp.LastIpv4);
        Assert.Equal(endpoint.Ipv6Addresses, wfp.LastIpv6);
        Assert.True(browser.PoliciesEnforced);
    }

    [Fact]
    public void BuildQueryDnsSettingsFlags_SetsIpv6FlagOnlyForIpv6()
    {
        Assert.Equal(0UL, Hisn.Platform.Windows.Implementations.WindowsNetworkGateway.BuildQueryDnsSettingsFlags(isIpv6: false));
        Assert.Equal(0x0001UL, Hisn.Platform.Windows.Implementations.WindowsNetworkGateway.BuildQueryDnsSettingsFlags(isIpv6: true));
    }

    [Fact]
    public async Task EvaluateHealthAsync_ReturnsActive_WhenAllThreeLayersHealthy()
    {
        var net = new SpyNetworkGateway { CurrentDns = ["1.1.1.3", "1.0.0.3"] };
        var wfp = new SpyWfpGateway { FiltersRegistered = true };
        var browser = new SpyBrowserPolicyGateway { PoliciesEnforced = true };

        var engine = new SystemAdapterDnsEngine(net, wfp, browser);
        await engine.ActivateDnsProtectionAsync(DnsEndpointConfig.CloudflareFamily, DevicePolicyBundle.Default);

        var status = await engine.EvaluateHealthAsync();

        Assert.Equal(ShieldState.Active, status.State);
    }

    [Fact]
    public async Task EvaluateHealthAsync_ReturnsDegraded_WhenRogueDnsOrTamperedWfpDetected()
    {
        var net = new SpyNetworkGateway();
        var wfp = new SpyWfpGateway();
        var browser = new SpyBrowserPolicyGateway();

        var engine = new SystemAdapterDnsEngine(net, wfp, browser);
        await engine.ActivateDnsProtectionAsync(DnsEndpointConfig.CloudflareFamily, DevicePolicyBundle.Default);

        net.CurrentDns = ["8.8.8.8"];
        var dnsDriftStatus = await engine.EvaluateHealthAsync();
        Assert.Equal(ShieldState.Degraded, dnsDriftStatus.State);

        net.CurrentDns = ["1.1.1.3", "1.0.0.3"];
        wfp.FiltersRegistered = false;
        var wfpDriftStatus = await engine.EvaluateHealthAsync();
        Assert.Equal(ShieldState.Degraded, wfpDriftStatus.State);
    }

    [Fact]
    public async Task ActivateDnsProtectionAsync_AppliesWfpAndBrowser_EvenWhenNetworkAdapterFails()
    {
        var net = new SpyNetworkGateway { FailNextSet = true };
        var wfp = new SpyWfpGateway();
        var browser = new SpyBrowserPolicyGateway();

        var engine = new SystemAdapterDnsEngine(net, wfp, browser);
        var result = await engine.ActivateDnsProtectionAsync(DnsEndpointConfig.CloudflareFamily, DevicePolicyBundle.Default);

        Assert.False(result.Success);
        Assert.True(wfp.FiltersRegistered);
        Assert.True(browser.PoliciesEnforced);
    }

    [Fact]
    public async Task DeactivateDnsProtectionAsync_TearsDownAllThreeLayers()
    {
        var net = new SpyNetworkGateway { CurrentDns = ["1.1.1.3"] };
        var wfp = new SpyWfpGateway { FiltersRegistered = true };
        var browser = new SpyBrowserPolicyGateway { PoliciesEnforced = true };

        var engine = new SystemAdapterDnsEngine(net, wfp, browser);
        var result = await engine.DeactivateDnsProtectionAsync();

        Assert.True(result.Success);
        Assert.False(wfp.FiltersRegistered);
        Assert.False(browser.PoliciesEnforced);
        Assert.Empty(net.CurrentDns);
    }

    private sealed class SpyNetworkGateway : ISafeNetworkGateway
    {
        public IReadOnlyList<string> LastIpv4 { get; private set; } = [];
        public IReadOnlyList<string> LastIpv6 { get; private set; } = [];
        public string[] CurrentDns { get; set; } = [];
        public bool FailNextSet { get; set; }

        public Task<ShieldResult> SetAdapterDnsServersAsync(
            IReadOnlyList<string> primaryIpv4,
            IReadOnlyList<string> primaryIpv6,
            CancellationToken cancellationToken = default)
        {
            if (FailNextSet)
            {
                return Task.FromResult(ShieldResult.Fail("Net", "No active adapters"));
            }

            LastIpv4 = primaryIpv4;
            LastIpv6 = primaryIpv6;
            CurrentDns = [.. primaryIpv4];
            return Task.FromResult(ShieldResult.Ok("Net"));
        }

        public Task<ShieldResult> ResetAdapterDnsToDhcpAsync(CancellationToken cancellationToken = default)
        {
            CurrentDns = [];
            return Task.FromResult(ShieldResult.Ok("Net"));
        }

        public Task<IReadOnlyList<string>> GetCurrentDnsAddressesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(CurrentDns);
        }

        public Task<bool> IsLockedToExpectedDnsAsync(
            IReadOnlyList<string> expectedIpv4,
            IReadOnlyList<string> expectedIpv6,
            CancellationToken cancellationToken = default)
        {
            if (CurrentDns.Length == 0 || expectedIpv4.Count == 0)
            {
                return Task.FromResult(false);
            }

            var allowed = new HashSet<string>(expectedIpv4, StringComparer.OrdinalIgnoreCase);
            foreach (var ip6 in expectedIpv6)
            {
                allowed.Add(ip6);
            }

            return Task.FromResult(CurrentDns.All(allowed.Contains));
        }

        public Task<bool> IsCleanStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CurrentDns.Length == 0);
    }

    private sealed class SpyWfpGateway : ISafeWfpGateway
    {
        public bool FiltersRegistered { get; set; }
        public IReadOnlyList<string> LastIpv4 { get; private set; } = [];
        public IReadOnlyList<string> LastIpv6 { get; private set; } = [];
        private NetworkShieldConfig? _lastConfig;

        public Task<ShieldResult> RegisterFamilyDnsFiltersAsync(
            IReadOnlyList<string> allowedIpv4DnsIps,
            IReadOnlyList<string> allowedIpv6DnsIps,
            IReadOnlyList<string> allowedDohIps,
            NetworkShieldConfig networkConfig,
            CancellationToken cancellationToken = default)
        {
            LastIpv4 = allowedIpv4DnsIps;
            LastIpv6 = allowedIpv6DnsIps;
            _lastConfig = networkConfig;
            FiltersRegistered = true;
            return Task.FromResult(ShieldResult.Ok("Wfp"));
        }

        public Task<ShieldResult> RemoveFamilyDnsFiltersAsync(CancellationToken cancellationToken = default)
        {
            FiltersRegistered = false;
            _lastConfig = null;
            return Task.FromResult(ShieldResult.Ok("Wfp"));
        }

        public Task<bool> AreFiltersRegisteredAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(FiltersRegistered);
        }

        public Task<bool> VerifyPolicyFiltersAsync(
            IReadOnlyList<string> allowedIpv4DnsIps,
            IReadOnlyList<string> allowedIpv6DnsIps,
            IReadOnlyList<string> allowedDohIps,
            NetworkShieldConfig networkConfig,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                FiltersRegistered
                && Equals(_lastConfig, networkConfig)
                && LastIpv4.SequenceEqual(allowedIpv4DnsIps, StringComparer.OrdinalIgnoreCase)
                && LastIpv6.SequenceEqual(allowedIpv6DnsIps, StringComparer.OrdinalIgnoreCase));
        }
    }

    private sealed class SpyBrowserPolicyGateway : ISafeBrowserPolicyGateway
    {
        public bool PoliciesEnforced { get; set; }
        private bool _incognito;
        private bool _safeSearch;
        private YouTubeRestrictedLevel _ytLevel;
        private BrowserShieldConfig? _config;

        public Task<ShieldResult> ApplyEnterpriseBrowserPoliciesAsync(
            bool blockIncognito,
            bool enforceSafeSearch,
            YouTubeRestrictedLevel youTubeLevel,
            BrowserShieldConfig browserConfig,
            CancellationToken cancellationToken = default)
        {
            _incognito = blockIncognito;
            _safeSearch = enforceSafeSearch;
            _ytLevel = youTubeLevel;
            _config = browserConfig;
            PoliciesEnforced = true;
            return Task.FromResult(ShieldResult.Ok("Browser"));
        }

        public Task<ShieldResult> RemoveEnterpriseBrowserPoliciesAsync(CancellationToken cancellationToken = default)
        {
            PoliciesEnforced = false;
            _config = null;
            return Task.FromResult(ShieldResult.Ok("Browser"));
        }

        public Task<bool> ArePoliciesEnforcedAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(PoliciesEnforced);
        }

        public Task<bool> ArePoliciesEnforcedAsync(
            bool blockIncognito,
            bool enforceSafeSearch,
            YouTubeRestrictedLevel youTubeLevel,
            BrowserShieldConfig browserConfig,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                PoliciesEnforced
                && _incognito == blockIncognito
                && _safeSearch == enforceSafeSearch
                && _ytLevel == youTubeLevel
                && Equals(_config, browserConfig));
        }
    }
}
