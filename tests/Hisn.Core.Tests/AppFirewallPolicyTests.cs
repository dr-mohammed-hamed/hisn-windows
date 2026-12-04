using System.Collections.Immutable;
using System.Text.Json;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Xunit;

namespace Hisn.Core.Tests;

public sealed class AppFirewallPolicyTests
{
    [Fact]
    public void LegacyJsonWithoutAppFirewall_DeserializesWithDefaultEffectiveAppFirewall()
    {
        var legacyBundle = DevicePolicyBundle.Default with { AppFirewall = null };
        var json = JsonSerializer.Serialize(legacyBundle);
        var withoutFieldJson = json.Replace(",\"AppFirewall\":null", string.Empty, StringComparison.Ordinal);

        var deserialized = JsonSerializer.Deserialize<DevicePolicyBundle>(withoutFieldJson);

        Assert.NotNull(deserialized);
        Assert.Null(deserialized.AppFirewall);
        Assert.Equal(AppFirewallConfig.Default, deserialized.EffectiveAppFirewall);
        Assert.True(deserialized.EffectiveAppFirewall.Enabled);
        Assert.False(deserialized.EffectiveAppFirewall.BlockNewAppsByDefault);
        Assert.True(deserialized.EffectiveAppFirewall.EnforceSignaturePinning);
        Assert.False(deserialized.EffectiveAppFirewall.RequireGuardianForWeakening);
    }

    [Fact]
    public void IsWeakeningTransition_WhenRequireGuardianFalse_AllowsAllAppFirewallChangesWithoutFriction()
    {
        var current = DevicePolicyBundle.Default with
        {
            AppFirewall = AppFirewallConfig.Default with
            {
                BlockNewAppsByDefault = true,
                EnforceSignaturePinning = true,
                RequireGuardianForWeakening = false
            }
        };

        var next = current with
        {
            AppFirewall = current.EffectiveAppFirewall with
            {
                Enabled = false,
                BlockNewAppsByDefault = false,
                EnforceSignaturePinning = false,
                Rules = [new AppNetworkRule(@"C:\Apps\Browser.exe", "Browser", IsAllowed: true, PinnedPublisher: "Acme")]
            }
        };

        Assert.False(ProtectionEngine.IsWeakeningTransition(current, next));
    }

    [Fact]
    public void IsWeakeningTransition_WhenRequireGuardianTrue_DetectsWeakeningTransitions()
    {
        var baseConfig = AppFirewallConfig.Default with
        {
            BlockNewAppsByDefault = true,
            EnforceSignaturePinning = true,
            RequireGuardianForWeakening = true,
            Rules = [new AppNetworkRule(@"C:\Apps\Allowed.exe", "Allowed", IsAllowed: true)]
        };

        var current = DevicePolicyBundle.Default with { AppFirewall = baseConfig };

        var turnOffBlockNewApps = current with
        {
            AppFirewall = baseConfig with { BlockNewAppsByDefault = false }
        };
        var allowNewApp = current with
        {
            AppFirewall = baseConfig with
            {
                Rules =
                [
                    new AppNetworkRule(@"C:\Apps\Allowed.exe", "Allowed", IsAllowed: true),
                    new AppNetworkRule(@"C:\Apps\NewApp.exe", "NewApp", IsAllowed: true)
                ]
            }
        };
        var blockPreviouslyAllowedApp = current with
        {
            AppFirewall = baseConfig with
            {
                Rules = [new AppNetworkRule(@"C:\Apps\Allowed.exe", "Allowed", IsAllowed: false)]
            }
        };

        Assert.True(ProtectionEngine.IsWeakeningTransition(current, turnOffBlockNewApps));
        Assert.True(ProtectionEngine.IsWeakeningTransition(current, allowNewApp));
        Assert.False(ProtectionEngine.IsWeakeningTransition(current, blockPreviouslyAllowedApp));
    }

    [Fact]
    public void AppFirewallModels_PreserveImmutabilityAndCaseInsensitiveValueEquality()
    {
        var ruleA = new AppNetworkRule(@"  C:\Apps\Chrome.EXE  ", "Chrome", true, "Google LLC");
        var ruleB = new AppNetworkRule(@"c:\apps\chrome.exe", "Chrome", true, "google llc");

        Assert.Equal(ruleA, ruleB);
        Assert.Equal(ruleA.GetHashCode(), ruleB.GetHashCode());

        var mutableList = new List<AppNetworkRule> { ruleA };
        var configA = new AppFirewallConfig(true, false, true, false, mutableList);
        mutableList.Clear();

        Assert.Single(configA.Rules);
        Assert.IsType<ImmutableArray<AppNetworkRule>>(configA.Rules);

        var configB = new AppFirewallConfig(true, false, true, false, [ruleB]);
        Assert.Equal(configA, configB);
        Assert.Equal(configA.GetHashCode(), configB.GetHashCode());
    }

    [Fact]
    public void IsWeakeningTransition_RemovingExplicitBlockRuleWhenDefaultAllow_ReturnsTrue()
    {
        var current = DevicePolicyBundle.Default with
        {
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: false,
                RequireGuardianForWeakening: true,
                EnforceSignaturePinning: true,
                Rules:
                [
                    new AppNetworkRule(@"C:\Tools\tor.exe", "Tor", IsAllowed: false)
                ])
        };

        var nextRemovingBlock = current with
        {
            AppFirewall = current.EffectiveAppFirewall with
            {
                Rules = []
            }
        };

        Assert.True(ProtectionEngine.IsWeakeningTransition(current, nextRemovingBlock));
    }

    [Fact]
    public void IsWeakeningTransition_ClearingOrChangingPinnedPublisher_ReturnsTrue()
    {
        var current = DevicePolicyBundle.Default with
        {
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: true,
                EnforceSignaturePinning: true,
                RequireGuardianForWeakening: true,
                Rules:
                [
                    new AppNetworkRule(@"C:\Apps\Browser.exe", "Browser", IsAllowed: true, PinnedPublisher: "Trusted Publisher LLC")
                ])
        };

        var clearedPin = current with
        {
            AppFirewall = current.EffectiveAppFirewall with
            {
                Rules = [new AppNetworkRule(@"C:\Apps\Browser.exe", "Browser", IsAllowed: true, PinnedPublisher: null)]
            }
        };

        var swappedPin = current with
        {
            AppFirewall = current.EffectiveAppFirewall with
            {
                Rules = [new AppNetworkRule(@"C:\Apps\Browser.exe", "Browser", IsAllowed: true, PinnedPublisher: "Spoofer Inc.")]
            }
        };

        var unchangedPin = current with
        {
            AppFirewall = current.EffectiveAppFirewall with
            {
                Rules = [new AppNetworkRule(@"C:\Apps\Browser.exe", "Browser", IsAllowed: true, PinnedPublisher: "trusted publisher llc")]
            }
        };

        Assert.True(ProtectionEngine.IsWeakeningTransition(current, clearedPin));
        Assert.True(ProtectionEngine.IsWeakeningTransition(current, swappedPin));
        Assert.False(ProtectionEngine.IsWeakeningTransition(current, unchangedPin));
    }
}
