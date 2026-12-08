using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Shields;
using Xunit;

namespace Hisn.Tests;

public sealed class AppFirewallShieldTests
{
    private sealed class RecordingBlackBoxRecorder : IBlackBoxRecorder
    {
        public List<(DiagnosticSeverity Severity, string Source, string Message)> Events { get; } = [];
        public List<(string Source, string Description)> TamperAttempts { get; } = [];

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
            CancellationToken cancellationToken = default)
        {
            TamperAttempts.Add((source, description));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ResolveEffectiveLists_AndApplyAsync_CannotBlockTier1ImmutablePath()
    {
        var immutablePath = @"C:\Program Files\Hisn\Hisn.Service.exe";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        var recorder = new RecordingBlackBoxRecorder();

        var shield = new AppFirewallShield(
            wfpGateway,
            signatureVerifier,
            recorder,
            logger: null,
            immutablePathsProvider: () => [immutablePath]);

        var config = new AppFirewallConfig(
            Enabled: true,
            BlockNewAppsByDefault: true,
            EnforceSignaturePinning: true,
            RequireGuardianForWeakening: false,
            Rules:
            [
                new AppNetworkRule(immutablePath, "Hisn Service", IsAllowed: false)
            ]);

        var (immutable, allowed, blocked) = shield.ResolveEffectiveLists(config);

        Assert.Contains(immutablePath, immutable, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(immutablePath, blocked, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(immutablePath, allowed, StringComparer.OrdinalIgnoreCase);

        var policy = DevicePolicyBundle.Default with { AppFirewall = config };
        var result = await shield.ApplyAsync(policy);

        Assert.True(result.Success);
        Assert.True(await wfpGateway.VerifyAppFirewallFiltersAsync(immutable, allowed, blocked, blockNewAppsByDefault: true));
    }

    [Fact]
    public void ResolveEffectiveLists_Tier2DefaultsAllowedUnlessExplicitlyBlocked()
    {
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        var shield = new AppFirewallShield(wfpGateway, signatureVerifier);

        var existingTier2Paths = AppFirewallDefaults.DefaultAllowedWithWarningEntries
            .Select(e => AppFirewallDefaults.ExpandAndNormalizePath(e.RelativeOrExpandedPath))
            .Where(File.Exists)
            .ToList();

        Assert.NotEmpty(existingTier2Paths);
        var blockedTier2Path = existingTier2Paths[0];

        var defaultConfig = AppFirewallConfig.Default;
        var (_, defaultAllowed, defaultBlocked) = shield.ResolveEffectiveLists(defaultConfig);

        Assert.Contains(blockedTier2Path, defaultAllowed, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(defaultBlocked);

        var blockedConfig = defaultConfig with
        {
            Rules =
            [
                new AppNetworkRule(blockedTier2Path, "Blocked Tier2", IsAllowed: false)
            ]
        };

        var (_, updatedAllowed, updatedBlocked) = shield.ResolveEffectiveLists(blockedConfig);

        Assert.DoesNotContain(blockedTier2Path, updatedAllowed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(blockedTier2Path, updatedBlocked, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyAsync_PinnedPublisherMismatch_BlocksAppAndRecordsTamperAttempt()
    {
        var appPath = @"C:\Program Files\Example\Browser.exe";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        signatureVerifier.SetSignatureResult(
            appPath,
            new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Untrusted Spoofer Ltd.", "1111", null));

        var recorder = new RecordingBlackBoxRecorder();
        var shield = new AppFirewallShield(wfpGateway, signatureVerifier, recorder);

        var config = new AppFirewallConfig(
            Enabled: true,
            BlockNewAppsByDefault: false,
            EnforceSignaturePinning: true,
            RequireGuardianForWeakening: false,
            Rules:
            [
                new AppNetworkRule(appPath, "Trusted Browser", IsAllowed: true, PinnedPublisher: "Trusted Publisher Corp.")
            ]);

        var policy = DevicePolicyBundle.Default with { AppFirewall = config };
        var result = await shield.ApplyAsync(policy);

        Assert.True(result.Success);
        Assert.True(await wfpGateway.AreAppFirewallFiltersRegisteredAsync());
        Assert.True(await wfpGateway.VerifyAppFirewallFiltersAsync(
            [],
            shield.ResolveEffectiveLists(config).AllowedPaths,
            [appPath],
            blockNewAppsByDefault: false));

        var tamper = Assert.Single(recorder.TamperAttempts);
        Assert.Equal("AppFirewallShield", tamper.Source);
        Assert.Contains("Trusted Publisher Corp.", tamper.Description, StringComparison.Ordinal);
        Assert.Contains("Untrusted Spoofer Ltd.", tamper.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveEffectiveLists_UnsignedAppWithoutPinnedPublisher_IsAllowedWithoutFalsePositive()
    {
        var unsignedAppPath = @"C:\Tools\MyUtility.exe";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        signatureVerifier.SetSignatureResult(
            unsignedAppPath,
            new AppSignatureInfo(AppSignatureStatus.Unsigned, null, null, "No Authenticode signature."));

        var recorder = new RecordingBlackBoxRecorder();
        var shield = new AppFirewallShield(wfpGateway, signatureVerifier, recorder);

        var config = new AppFirewallConfig(
            Enabled: true,
            BlockNewAppsByDefault: true,
            EnforceSignaturePinning: true,
            RequireGuardianForWeakening: false,
            Rules:
            [
                new AppNetworkRule(unsignedAppPath, "My Utility", IsAllowed: true, PinnedPublisher: null)
            ]);

        var (_, allowed, blocked) = shield.ResolveEffectiveLists(config);

        Assert.Contains(unsignedAppPath, allowed, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(unsignedAppPath, blocked, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(recorder.TamperAttempts);
    }

    [Fact]
    public async Task RollbackAsync_RemovesRegisteredWfpFilters()
    {
        var blockedPath = @"C:\Tools\BlockedApp.exe";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        var shield = new AppFirewallShield(wfpGateway, signatureVerifier);

        var policy = DevicePolicyBundle.Default with
        {
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: true,
                EnforceSignaturePinning: true,
                RequireGuardianForWeakening: false,
                Rules:
                [
                    new AppNetworkRule(blockedPath, "Blocked App", IsAllowed: false)
                ])
        };

        var applyResult = await shield.ApplyAsync(policy);
        Assert.True(applyResult.Success);
        Assert.True(await wfpGateway.AreAppFirewallFiltersRegisteredAsync());

        var statusActive = await shield.CheckStatusAsync();
        Assert.Equal(ShieldState.Active, statusActive.State);

        var rollbackResult = await shield.RollbackAsync();
        Assert.True(rollbackResult.Success);
        Assert.False(await wfpGateway.AreAppFirewallFiltersRegisteredAsync());
    }

    [Fact]
    public async Task ProtectionSelfHealService_HealsAppFirewall_EvenWhenDnsProtectionModeIsOff()
    {
        var blockedPath = @"C:\Tools\BlockedApp.exe";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        var recorder = new RecordingBlackBoxRecorder();
        var appFirewallShield = new AppFirewallShield(wfpGateway, signatureVerifier, recorder);

        var policy = DevicePolicyBundle.Default with
        {
            DnsProtectionMode = DnsProtectionMode.Off,
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: true,
                EnforceSignaturePinning: true,
                RequireGuardianForWeakening: false,
                Rules:
                [
                    new AppNetworkRule(blockedPath, "Blocked App", IsAllowed: false)
                ])
        };

        var transitionGuard = new Hisn.Service.Services.DefaultProtectionTransitionGuard(secretKey: new byte[32]);
        var engine = new Hisn.Core.Engine.ProtectionEngine(
            [appFirewallShield],
            transitionGuard,
            recorder,
            policy);

        var selfHeal = new Hisn.Service.HostedServices.ProtectionSelfHealService(
            engine,
            new StubNetworkGateway(),
            new StubWfpGateway(),
            new StubBrowserPolicyGateway(),
            new StubPlatformTamperMonitor(),
            transitionGuard,
            recorder,
            localDnsProxy: null,
            processGuardShield: null,
            appFirewallShield: appFirewallShield,
            logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<Hisn.Service.HostedServices.ProtectionSelfHealService>.Instance);

        Assert.False(await wfpGateway.AreAppFirewallFiltersRegisteredAsync());

        await selfHeal.RunHealAsync(HealTrigger.WfpFilters);

        Assert.True(await wfpGateway.AreAppFirewallFiltersRegisteredAsync());
    }

    [Fact]
    public void ResolveEffectiveLists_PreservesMsixBlockedEntry_WithoutDropping()
    {
        const string msixPath = "msix://5319275a.whatsappdesktop_cv1g1gvanyjgm";
        var wfpGateway = new StubAppFirewallWfpGateway();
        var signatureVerifier = new StubAppSignatureVerifier();
        var shield = new AppFirewallShield(wfpGateway, signatureVerifier);

        var config = new AppFirewallConfig(
            Enabled: true,
            BlockNewAppsByDefault: false,
            EnforceSignaturePinning: true,
            RequireGuardianForWeakening: true,
            Rules:
            [
                new AppNetworkRule(
                    msixPath,
                    "WhatsApp",
                    IsAllowed: false,
                    PackageFamilyName: "5319275A.WhatsAppDesktop_cv1g1gvanyjgm")
            ]);

        var (_, _, blocked) = shield.ResolveEffectiveLists(config);
        Assert.Contains(msixPath, blocked, StringComparer.OrdinalIgnoreCase);
        Assert.False(shield.HasPinnedRuleSignatureTampering(config));
    }
}
