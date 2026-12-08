using System.Security.Cryptography;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public sealed class CaptivePortalResilienceTests
{
    private sealed class SpyRecorder : IBlackBoxRecorder
    {
        public List<(DiagnosticSeverity Severity, string Source, string Message)> Events { get; } = [];

        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default)
        {
            Events.Add((severity, source, message));
            return Task.CompletedTask;
        }

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task NetworkChange_WhenCaptivePortalDetected_OpensBoundedWindowAndRestoresOnCompletion()
    {
        var net = new StubNetworkGateway();
        var wfp = new StubWfpGateway();
        var browser = new StubBrowserPolicyGateway();
        var monitor = new StubPlatformTamperMonitor();
        var recorder = new SpyRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        using var engine = new ProtectionEngine([], guard, recorder, DevicePolicyBundle.Default);

        var portalDetector = new StubCaptivePortalDetector
        {
            NextState = new CaptivePortalState(IsCaptivePortalDetected: true, GatewayIpAddress: "192.168.10.1")
        };

        using var selfHeal = new ProtectionSelfHealService(
            engine,
            net,
            wfp,
            browser,
            monitor,
            guard,
            recorder,
            localDnsProxy: null,
            processGuardShield: null,
            NullLogger<ProtectionSelfHealService>.Instance,
            captivePortalDetector: portalDetector,
            captivePortalMaxWindow: TimeSpan.FromSeconds(5),
            captivePortalCooldown: TimeSpan.FromMinutes(10),
            captivePortalPollInterval: TimeSpan.FromMilliseconds(40));

        await net.SetAdapterDnsServersAsync(["1.1.1.3"], ["2606:4700:4700::1113"]);
        await wfp.RegisterFamilyDnsFiltersAsync(["1.1.1.3"], ["2606:4700:4700::1113"], [], NetworkShieldConfig.Default);

        await selfHeal.RunHealAsync(HealTrigger.NetworkAdapters);

        Assert.True(selfHeal.IsCaptivePortalRelaxationActive);
        Assert.True(await net.IsCleanStateAsync());
        Assert.False(await wfp.AreFiltersRegisteredAsync());
        Assert.Contains(recorder.Events, e => e.Message.Contains("CaptivePortalDetected", StringComparison.Ordinal));

        // Simulate user completing captive portal login
        portalDetector.NextState = new CaptivePortalState(IsCaptivePortalDetected: false, GatewayIpAddress: "192.168.10.1");

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline &&
               (selfHeal.IsCaptivePortalRelaxationActive ||
                !await wfp.AreFiltersRegisteredAsync() ||
                await net.IsCleanStateAsync()))
        {
            await Task.Delay(25);
        }

        Assert.False(selfHeal.IsCaptivePortalRelaxationActive);
        Assert.False(await net.IsCleanStateAsync());
        Assert.True(await wfp.AreFiltersRegisteredAsync());
    }

    [Fact]
    public async Task NetworkChange_RepeatedSpoofedCaptivePortal_BlockedByCooldown()
    {
        var net = new StubNetworkGateway();
        var wfp = new StubWfpGateway();
        var browser = new StubBrowserPolicyGateway();
        var monitor = new StubPlatformTamperMonitor();
        var recorder = new SpyRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        using var engine = new ProtectionEngine([], guard, recorder, DevicePolicyBundle.Default);

        var portalDetector = new StubCaptivePortalDetector
        {
            NextState = new CaptivePortalState(IsCaptivePortalDetected: true, GatewayIpAddress: "10.0.0.1")
        };

        using var selfHeal = new ProtectionSelfHealService(
            engine,
            net,
            wfp,
            browser,
            monitor,
            guard,
            recorder,
            localDnsProxy: null,
            processGuardShield: null,
            NullLogger<ProtectionSelfHealService>.Instance,
            captivePortalDetector: portalDetector,
            captivePortalMaxWindow: TimeSpan.FromMilliseconds(80),
            captivePortalCooldown: TimeSpan.FromMinutes(10),
            captivePortalPollInterval: TimeSpan.FromMilliseconds(20));

        await selfHeal.RunHealAsync(HealTrigger.NetworkAdapters);
        Assert.True(selfHeal.IsCaptivePortalRelaxationActive);

        // Wait for bounded window to expire and restore protection
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline &&
               (selfHeal.IsCaptivePortalRelaxationActive || await net.IsCleanStateAsync()))
        {
            await Task.Delay(25);
        }

        Assert.False(selfHeal.IsCaptivePortalRelaxationActive);
        Assert.False(await net.IsCleanStateAsync());

        // Second immediate spoofed captive portal event must be blocked by 10-minute cooldown
        await selfHeal.RunHealAsync(HealTrigger.NetworkAdapters);

        Assert.False(selfHeal.IsCaptivePortalRelaxationActive);
        Assert.False(await net.IsCleanStateAsync());
        Assert.Single(recorder.Events, e => e.Message.Contains("CaptivePortalDetected", StringComparison.Ordinal));
    }
}
