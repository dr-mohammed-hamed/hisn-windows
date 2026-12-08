using System.Text.Json;
using Hisn.Core.Models;
using Xunit;

namespace Hisn.Core.Tests;

public class DevicePolicyBundleTests
{
    [Fact]
    public void DefaultPolicy_HasExpectedHardenedDefaults()
    {
        var policy = DevicePolicyBundle.Default;

        Assert.Equal(DnsProtectionMode.FamilyEnforced, policy.DnsProtectionMode);
        Assert.Equal(FamilyDnsProvider.CloudflareFamily, policy.FamilyDnsProvider);
        Assert.True(policy.BrowserIncognitoBlocked);
        Assert.True(policy.SafeSearchEnforced);
        Assert.Equal(YouTubeRestrictedLevel.Strict, policy.YouTubeRestrictedLevel);
        Assert.Equal(TamperProtectionLevel.Hardened, policy.TamperProtectionLevel);
        Assert.Equal(1, policy.Version);
    }

    [Fact]
    public void DevicePolicyBundle_SerializationRoundtrip_PreservesAllFields()
    {
        var original = new DevicePolicyBundle(
            DnsProtectionMode: DnsProtectionMode.FamilyEnforced,
            FamilyDnsProvider: FamilyDnsProvider.ControlDFamily,
            CustomBlocklist: ["badsite.com", "malware.test"],
            CustomAllowlist: ["trusted.org"],
            BrowserIncognitoBlocked: true,
            SafeSearchEnforced: true,
            YouTubeRestrictedLevel: YouTubeRestrictedLevel.Strict,
            CurfewConfig: new CurfewConfig(true, new TimeSpan(21, 30, 0), new TimeSpan(7, 0, 0), 10),
            WaqfaConfig: new WaqfaConfig(true, 50, 10, true),
            TamperProtectionLevel: TamperProtectionLevel.StrictGuardian,
            Version: 42,
            UpdatedAtUtc: DateTimeOffset.UtcNow
        );

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(json);

        Assert.NotNull(deserialized);
        Assert.Equal(original.DnsProtectionMode, deserialized.DnsProtectionMode);
        Assert.Equal(original.FamilyDnsProvider, deserialized.FamilyDnsProvider);
        Assert.Equal(original.CustomBlocklist, deserialized.CustomBlocklist);
        Assert.Equal(original.CustomAllowlist, deserialized.CustomAllowlist);
        Assert.Equal(original.BrowserIncognitoBlocked, deserialized.BrowserIncognitoBlocked);
        Assert.Equal(original.SafeSearchEnforced, deserialized.SafeSearchEnforced);
        Assert.Equal(original.YouTubeRestrictedLevel, deserialized.YouTubeRestrictedLevel);
        Assert.Equal(original.CurfewConfig, deserialized.CurfewConfig);
        Assert.Equal(original.WaqfaConfig, deserialized.WaqfaConfig);
        Assert.Equal(original.TamperProtectionLevel, deserialized.TamperProtectionLevel);
        Assert.Equal(original.Version, deserialized.Version);
    }

    [Fact]
    public void ProtectionTransitionToken_ExpirationValidation_WorksAsExpected()
    {
        var now = DateTimeOffset.UtcNow;
        var validToken = ProtectionTransitionToken.Create("AdminUI", "SettingsChange", TimeSpan.FromMinutes(2));
        var expiredToken = new ProtectionTransitionToken(
            TokenId: Guid.NewGuid(),
            Initiator: "Test",
            Reason: "Old",
            IssuedAtUtc: now.AddMinutes(-10),
            ExpiresAtUtc: now.AddMinutes(-5),
            Signature: "MockSig"
        );

        Assert.False(validToken.IsExpired(now));
        Assert.True(expiredToken.IsExpired(now));
    }

    [Fact]
    public void WithExpression_NormalizesCollectionsAndNullSubConfigs_Immutably()
    {
        var mutableBlock = new List<string> { "bad.com" };
        var mutableAllow = new List<string> { "good.com" };
        var mutableProcs = new List<string> { "tor" };

        var updated = DevicePolicyBundle.Default with
        {
            CustomBlocklist = mutableBlock,
            CustomAllowlist = mutableAllow,
            ProcessGuard = ProcessGuardConfig.Default with { CustomBlockedProcessNames = mutableProcs }
        };

        mutableBlock.Add("mutated.com");
        mutableAllow.Add("mutated-allow.com");
        mutableProcs.Add("mutated-proc");

        Assert.Equal(["bad.com"], updated.CustomBlocklist);
        Assert.Equal(["good.com"], updated.CustomAllowlist);
        Assert.Equal(["tor"], updated.EffectiveProcessGuard.CustomBlockedProcessNames);
    }

    [Fact]
    public void BlockedServiceIds_SerializationRoundtrip_AndImmutability_WorkAsExpected()
    {
        var mutableServices = new List<string> { "tiktok", "youtube" };
        var original = DevicePolicyBundle.Default with
        {
            BlockedServiceIds = mutableServices
        };

        mutableServices.Add("reddit");

        Assert.Equal(["tiktok", "youtube"], original.BlockedServiceIds);

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(json);

        Assert.NotNull(deserialized);
        Assert.Equal(["tiktok", "youtube"], deserialized.BlockedServiceIds);
        Assert.Equal(original, deserialized);
    }

    [Fact]
    public void LegacyJsonWithoutBlockedServiceIds_DeserializesToEmptyBlockedServiceIds()
    {
        var fullJson = JsonSerializer.Serialize(DevicePolicyBundle.Default);
        using var doc = JsonDocument.Parse(fullJson);
        var entries = doc.RootElement.EnumerateObject()
            .Where(static p => !string.Equals(p.Name, nameof(DevicePolicyBundle.BlockedServiceIds), StringComparison.Ordinal))
            .ToDictionary(static p => p.Name, static p => p.Value);
        var legacyJson = JsonSerializer.Serialize(entries);

        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(legacyJson);

        Assert.NotNull(deserialized);
        Assert.NotNull(deserialized.BlockedServiceIds);
        Assert.Empty(deserialized.BlockedServiceIds);
    }

    [Fact]
    public void BrowserShieldConfig_Default_EnablesBlockQuicProtocol()
    {
        Assert.True(BrowserShieldConfig.Default.BlockQuicProtocol);
        Assert.True(DevicePolicyBundle.Default.EffectiveBrowserShield.BlockQuicProtocol);
    }

    [Fact]
    public void IsWeakeningTransition_DisablingBlockQuicProtocol_ReturnsTrue()
    {
        var baseline = DevicePolicyBundle.Default;
        var weakened = baseline with
        {
            BrowserShield = baseline.EffectiveBrowserShield with { BlockQuicProtocol = false }
        };

        Assert.True(Hisn.Core.Engine.ProtectionEngine.IsWeakeningTransition(baseline, weakened));
    }

    [Fact]
    public void LegacyJsonContainingLockNewInstalls_DeserializesCleanly()
    {
        const string legacyJson = """
        {
          "DnsProtectionMode": 1,
          "FamilyDnsProvider": 0,
          "CustomBlocklist": [],
          "CustomAllowlist": [],
          "BrowserIncognitoBlocked": true,
          "SafeSearchEnforced": true,
          "YouTubeRestrictedLevel": 2,
          "LockNewInstalls": true,
          "CurfewConfig": { "Enabled": false, "StartTime": "22:00:00", "EndTime": "06:00:00", "GraceMinutes": 5 },
          "WaqfaConfig": { "Enabled": false, "SessionDurationMinutes": 45, "PauseDurationMinutes": 5, "EnforceNonClosableOverlay": true },
          "TamperProtectionLevel": 1,
          "Version": 3,
          "UpdatedAtUtc": "2026-01-01T00:00:00+00:00"
        }
        """;

        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(legacyJson);

        Assert.NotNull(deserialized);
        Assert.Equal(3, deserialized.Version);
        Assert.Equal(DnsProtectionMode.FamilyEnforced, deserialized.DnsProtectionMode);
    }

    [Fact]
    public void PolicyBackupSerializer_RoundTrip_PreservesRulesAndLists()
    {
        var original = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["badsite.com", "gambling.test"],
            CustomAllowlist = ["school.edu"],
            BlockedServiceIds = ["tiktok", "reddit"],
            AppFirewall = AppFirewallConfig.Default with
            {
                Rules =
                [
                    new AppNetworkRule(@"C:\Games\game.exe", "Game", IsAllowed: false),
                    new AppNetworkRule("msix://5319275a.whatsappdesktop_cv1g1gvanyjgm", "WhatsApp", IsAllowed: false, PackageFamilyName: "5319275A.WhatsAppDesktop_cv1g1gvanyjgm")
                ]
            }
        };

        var json = Hisn.Core.Validation.PolicyBackupSerializer.Serialize(original);
        var ok = Hisn.Core.Validation.PolicyBackupSerializer.TryDeserialize(json, out var restored, out var error);

        Assert.True(ok, error);
        Assert.NotNull(restored);
        Assert.Equal(original, restored);
    }

    [Fact]
    public void PolicyBackupSerializer_MalformedJson_ReturnsFalse()
    {
        Assert.False(Hisn.Core.Validation.PolicyBackupSerializer.TryDeserialize("", out _, out _));
        Assert.False(Hisn.Core.Validation.PolicyBackupSerializer.TryDeserialize("{ not valid json", out _, out _));
        Assert.False(Hisn.Core.Validation.PolicyBackupSerializer.TryDeserialize("""{"SchemaVersion":99,"Policy":{}}""", out _, out _));
    }
}
