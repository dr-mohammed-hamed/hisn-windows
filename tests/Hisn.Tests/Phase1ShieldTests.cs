using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Helpers;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public sealed class Phase1ShieldTests
{
    [Fact]
    public void WfpAddressHelper_ConvertsIpv4HostOrder_Ipv6Bytes_AndCidrCorrectly()
    {
        Assert.Equal(0x01010103u, WfpAddressHelper.ToWfpIpv4HostOrder(IPAddress.Parse("1.1.1.3")));
        Assert.Equal(0x01000003u, WfpAddressHelper.ToWfpIpv4HostOrder(IPAddress.Parse("1.0.0.3")));
        Assert.Equal(0xC0A80101u, WfpAddressHelper.ToWfpIpv4HostOrder(IPAddress.Parse("192.168.1.1")));

        var (addr, mask) = WfpAddressHelper.ParseIpv4Cidr("192.168.0.0/16");
        Assert.Equal(0xC0A80000u, addr);
        Assert.Equal(0xFFFF0000u, mask);

        var ipv6Bytes = WfpAddressHelper.ToWfpIpv6NetworkBytes(IPAddress.Parse("2606:4700:4700::1113"));
        Assert.Equal(16, ipv6Bytes.Length);
        Assert.Equal((byte)0x26, ipv6Bytes[0]);
        Assert.Equal((byte)0x06, ipv6Bytes[1]);
        Assert.Equal((byte)0x47, ipv6Bytes[2]);
        Assert.Equal((byte)0x00, ipv6Bytes[3]);
        Assert.Equal((byte)0x11, ipv6Bytes[14]);
        Assert.Equal((byte)0x13, ipv6Bytes[15]);
    }

    [Fact]
    public void KnownBypassEndpoints_ExcludesAllowedIpsFromBlockedDohLists_Ipv4AndIpv6()
    {
        var blockedForFamilyV4 = KnownBypassEndpoints.GetBlockedDohIpv4(["1.1.1.3", "1.0.0.3"]);
        Assert.Contains("1.1.1.1", blockedForFamilyV4);
        Assert.Contains("8.8.8.8", blockedForFamilyV4);
        Assert.DoesNotContain("1.1.1.3", blockedForFamilyV4);

        var blockedWhenStandardAllowedV4 = KnownBypassEndpoints.GetBlockedDohIpv4(["1.1.1.1"]);
        Assert.DoesNotContain("1.1.1.1", blockedWhenStandardAllowedV4);
        Assert.Contains("8.8.8.8", blockedWhenStandardAllowedV4);

        var blockedForFamilyV6 = KnownBypassEndpoints.GetBlockedDohIpv6(["2606:4700:4700::1113"]);
        Assert.Contains("2606:4700:4700::1111", blockedForFamilyV6);
        Assert.Contains("2001:4860:4860::8888", blockedForFamilyV6);

        var blockedWhenStandardAllowedV6 = KnownBypassEndpoints.GetBlockedDohIpv6(["2001:4860:4860::8888"]);
        Assert.DoesNotContain("2001:4860:4860::8888", blockedWhenStandardAllowedV6);
        Assert.Contains("2606:4700:4700::1111", blockedWhenStandardAllowedV6);
    }

    [Fact]
    public void PolicyBackwardCompatibility_DeserializesPhase0AndPhase1Json_WithValueEquality()
    {
        const string phase0Json = """
        {
          "DnsProtectionMode": 1,
          "FamilyDnsProvider": 0,
          "CustomBlocklist": [],
          "CustomAllowlist": [],
          "BrowserIncognitoBlocked": true,
          "SafeSearchEnforced": true,
          "YouTubeRestrictedLevel": 2,
          "LockNewInstalls": false,
          "CurfewConfig": { "Enabled": false, "StartTime": "22:00:00", "EndTime": "06:00:00", "GraceMinutes": 5 },
          "WaqfaConfig": { "Enabled": false, "SessionDurationMinutes": 45, "PauseDurationMinutes": 5, "EnforceNonClosableOverlay": true },
          "TamperProtectionLevel": 1,
          "Version": 1,
          "UpdatedAtUtc": "2026-01-01T00:00:00+00:00"
        }
        """;

        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(phase0Json);
        Assert.NotNull(deserialized);
        Assert.Null(deserialized.NetworkShield);
        Assert.Null(deserialized.BrowserShield);
        Assert.Equal(NetworkShieldConfig.Default, deserialized.EffectiveNetworkShield);
        Assert.Equal(BrowserShieldConfig.Default, deserialized.EffectiveBrowserShield);

        var baseline = DevicePolicyBundle.Default;
        var roundTripJson = JsonSerializer.Serialize(baseline);
        var roundTrip = JsonSerializer.Deserialize<DevicePolicyBundle>(roundTripJson);
        Assert.NotNull(roundTrip);
        Assert.Equal(baseline, roundTrip);
        Assert.Equal(baseline.EffectiveBrowserShield, roundTrip.EffectiveBrowserShield);
    }

    [Fact]
    public void IsWeakeningTransition_DetectsAllPhase1AndListAndCurfewWaqfaBypassVectors()
    {
        var baseline = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["badsite.com"],
            CustomAllowlist = ["school.edu"],
            CurfewConfig = new CurfewConfig(true, new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), 5),
            WaqfaConfig = new WaqfaConfig(true, 45, 5, true),
            NetworkShield = NetworkShieldConfig.Default with { AllowPrivateLanSubnets = false },
            BrowserShield = BrowserShieldConfig.Default with { CustomBlockedExtensionIds = ["ext-1"] }
        };

        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { NetworkShield = baseline.EffectiveNetworkShield with { BlockDirectDnsPort53 = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { NetworkShield = baseline.EffectiveNetworkShield with { BlockDnsOverTlsPort853 = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { NetworkShield = baseline.EffectiveNetworkShield with { BlockKnownPublicDohServers = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { NetworkShield = baseline.EffectiveNetworkShield with { AutoHealNetworkChanges = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { NetworkShield = baseline.EffectiveNetworkShield with { AllowPrivateLanSubnets = true } }));

        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { EnforceDohDisabled = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { BlockGuestModeAndProfileCreation = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { ForceDirectProxy = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { BlockKnownVpnExtensions = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { BlockBraveTor = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { AutoHealRegistryTampering = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { BlockQuicProtocol = false } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { BrowserShield = baseline.EffectiveBrowserShield with { CustomBlockedExtensionIds = [] } }));

        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { CustomBlocklist = [] }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { CustomAllowlist = ["school.edu", "bypass.com"] }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { CurfewConfig = baseline.CurfewConfig with { GraceMinutes = 15 } }));
        Assert.True(ProtectionEngine.IsWeakeningTransition(baseline, baseline with { WaqfaConfig = baseline.WaqfaConfig with { EnforceNonClosableOverlay = false } }));
    }

    [Fact]
    public async Task ProtectionSelfHealService_EventDrivenMonitor_RestoresAllThreeLayers()
    {
        var stubNet = new StubNetworkGateway();
        var stubWfp = new StubWfpGateway();
        var stubBrowser = new StubBrowserPolicyGateway();
        var monitor = new StubPlatformTamperMonitor();
        var recorder = new SpyBlackBoxRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        using var engine = new ProtectionEngine([], guard, recorder, DevicePolicyBundle.Default);

        using var selfHeal = new ProtectionSelfHealService(
            engine,
            stubNet,
            stubWfp,
            stubBrowser,
            monitor,
            guard,
            recorder,
            NullLogger<ProtectionSelfHealService>.Instance);

        await selfHeal.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() =>
                stubBrowser.ArePoliciesEnforcedAsync().GetAwaiter().GetResult()
                && stubWfp.AreFiltersRegisteredAsync().GetAwaiter().GetResult()
                && !stubNet.IsCleanStateAsync().GetAwaiter().GetResult());

            await stubBrowser.RemoveEnterpriseBrowserPoliciesAsync();
            monitor.Emit(HealTrigger.BrowserPolicies);

            await WaitUntilAsync(() => stubBrowser.ArePoliciesEnforcedAsync().GetAwaiter().GetResult());
            Assert.Contains(recorder.TamperEvents, e => e.Message.Contains("browser", StringComparison.OrdinalIgnoreCase));

            await stubWfp.RemoveFamilyDnsFiltersAsync();
            monitor.Emit(HealTrigger.WfpFilters);

            await WaitUntilAsync(() => stubWfp.AreFiltersRegisteredAsync().GetAwaiter().GetResult());
            Assert.Contains(recorder.TamperEvents, e => e.Message.Contains("WFP", StringComparison.OrdinalIgnoreCase));

            await stubNet.ResetAdapterDnsToDhcpAsync();
            monitor.Emit(HealTrigger.NetworkAdapters);

            await WaitUntilAsync(() => !stubNet.IsCleanStateAsync().GetAwaiter().GetResult());
        }
        finally
        {
            await selfHeal.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EmergencyRollback_UpdatesCurrentPolicy_AndSelfHealDoesNotRevertIt()
    {
        var stubNet = new StubNetworkGateway();
        var stubWfp = new StubWfpGateway();
        var stubBrowser = new StubBrowserPolicyGateway();
        var monitor = new StubPlatformTamperMonitor();
        var recorder = new SpyBlackBoxRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        var shield = new StubShield(stubNet, stubWfp, stubBrowser);
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        await engine.ApplyPolicyAsync(DevicePolicyBundle.Default);
        var token = guard.IssueSignedToken("Admin", "Emergency rollback test", TimeSpan.FromMinutes(5));
        var rollbackResults = await engine.RollbackAllAsync(token);

        Assert.All(rollbackResults, r => Assert.True(r.Success));
        Assert.Equal(DnsProtectionMode.Off, engine.CurrentPolicy.DnsProtectionMode);

        using var selfHeal = new ProtectionSelfHealService(
            engine,
            stubNet,
            stubWfp,
            stubBrowser,
            monitor,
            guard,
            recorder,
            NullLogger<ProtectionSelfHealService>.Instance);

        await selfHeal.RunHealAsync(HealTrigger.All);

        Assert.False(await stubBrowser.ArePoliciesEnforcedAsync());
        Assert.False(await stubWfp.AreFiltersRegisteredAsync());
        Assert.True(await stubNet.IsCleanStateAsync());
        Assert.Empty(recorder.TamperEvents);
    }

    [Fact]
    public async Task StubNetworkGateway_ValidatesIps_AndEnforcesIpv6Check()
    {
        var net = new StubNetworkGateway();
        var invalidV4 = await net.SetAdapterDnsServersAsync(["not-an-ip"], []);
        Assert.False(invalidV4.Success);

        var ok = await net.SetAdapterDnsServersAsync(["1.1.1.3"], ["2606:4700:4700::1113"]);
        Assert.True(ok.Success);
        Assert.True(await net.IsLockedToExpectedDnsAsync(["1.1.1.3"], ["2606:4700:4700::1113"]));
        Assert.False(await net.IsLockedToExpectedDnsAsync(["1.1.1.3"], ["2606:4700:4700::1111"]));
        Assert.False(await net.IsCleanStateAsync());
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(predicate(), $"Condition did not become true within {timeoutMs}ms.");
    }

    private sealed class StubShield(
        ISafeNetworkGateway net,
        ISafeWfpGateway wfp,
        ISafeBrowserPolicyGateway browser) : IProtectionShield
    {
        public string Name => "StubShield";

        public async Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
        {
            var ep = DnsEndpointConfig.Resolve(policy.FamilyDnsProvider);
            await net.SetAdapterDnsServersAsync(ep.Ipv4Addresses, ep.Ipv6Addresses, cancellationToken);
            await wfp.RegisterFamilyDnsFiltersAsync(ep.Ipv4Addresses, ep.Ipv6Addresses, [], policy.EffectiveNetworkShield, cancellationToken);
            await browser.ApplyEnterpriseBrowserPoliciesAsync(policy.BrowserIncognitoBlocked, policy.SafeSearchEnforced, policy.YouTubeRestrictedLevel, policy.EffectiveBrowserShield, cancellationToken);
            return ShieldResult.Ok(Name);
        }

        public Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ShieldStatus(Name, ShieldState.Active, "OK", DateTimeOffset.UtcNow));

        public async Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default)
        {
            await wfp.RemoveFamilyDnsFiltersAsync(cancellationToken);
            await net.ResetAdapterDnsToDhcpAsync(cancellationToken);
            await browser.RemoveEnterpriseBrowserPoliciesAsync(cancellationToken);
            return ShieldResult.Ok(Name);
        }
    }

    private sealed class SpyBlackBoxRecorder : IBlackBoxRecorder
    {
        public List<DiagnosticEvent> TamperEvents { get; } = [];

        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default)
        {
            TamperEvents.Add(DiagnosticEvent.Create(DiagnosticSeverity.CriticalTamper, source, description, forensicPayload));
            return Task.CompletedTask;
        }
    }
}
