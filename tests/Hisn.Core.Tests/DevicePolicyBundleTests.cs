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
            LockNewInstalls: true,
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
        Assert.Equal(original.LockNewInstalls, deserialized.LockNewInstalls);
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
}
