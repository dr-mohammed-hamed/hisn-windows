using Hisn.Core.Models;
using Hisn.Platform.Windows.Implementations;
using Xunit;

namespace Hisn.Tests;

public sealed class AppFirewallWfpGatewayTests
{
    [Fact]
    public void WeightHierarchy_PreservesStrictPriorityOrder()
    {
        Assert.Equal(1000UL, WindowsAppFirewallWfpGateway.LoopbackPermitWeight);
        Assert.Equal(900UL, WindowsAppFirewallWfpGateway.ImmutablePermitWeight);
        Assert.Equal(800UL, WindowsAppFirewallWfpGateway.BlockedWeight);
        Assert.Equal(700UL, WindowsAppFirewallWfpGateway.AllowedPermitWeight);
        Assert.Equal(100UL, WindowsAppFirewallWfpGateway.DefaultBlockWeight);

        Assert.True(WindowsAppFirewallWfpGateway.LoopbackPermitWeight > WindowsAppFirewallWfpGateway.ImmutablePermitWeight);
        Assert.True(WindowsAppFirewallWfpGateway.ImmutablePermitWeight > WindowsAppFirewallWfpGateway.BlockedWeight);
        Assert.True(WindowsAppFirewallWfpGateway.BlockedWeight > WindowsAppFirewallWfpGateway.AllowedPermitWeight);
        Assert.True(WindowsAppFirewallWfpGateway.AllowedPermitWeight > WindowsAppFirewallWfpGateway.DefaultBlockWeight);
    }

    [Fact]
    public void IsAppFirewallSubLayerFilter_MatchesOnlyAppFirewallSubLayerKey()
    {
        Assert.True(WindowsAppFirewallWfpGateway.IsAppFirewallSubLayerFilter(WindowsWfpGateway.AppFirewallSubLayerKey));
        Assert.False(WindowsAppFirewallWfpGateway.IsAppFirewallSubLayerFilter(WindowsWfpGateway.SubLayerKey));
        Assert.False(WindowsAppFirewallWfpGateway.IsAppFirewallSubLayerFilter(Guid.Empty));
        Assert.False(WindowsAppFirewallWfpGateway.IsAppFirewallSubLayerFilter(new Guid("11111111-2222-3333-4444-555555555555")));
    }

    [Fact]
    public void BuildExpectedFilterNames_WithDefaultBlockEnabled_IncludesAllExpectedFilters()
    {
        var immutable = new[] { @"C:\Program Files\Hisn\Hisn.Service.exe" };
        var allowed = new[] { @"C:\Program Files\Google\Chrome\Application\chrome.exe" };
        var blocked = new[] { @"C:\Users\Test\Downloads\tor.exe" };

        var names = WindowsAppFirewallWfpGateway.BuildExpectedFilterNames(
            immutable,
            allowed,
            blocked,
            blockNewAppsByDefault: true);

        // 4 loopback + 4 immutable + 4 blocked + 4 allowed + 4 default-block = 20
        Assert.Equal(20, names.Count);

        Assert.Contains("Hisn AppFW Permit Loopback V4 Out", names);
        Assert.Contains("Hisn AppFW Permit Loopback V4 In", names);
        Assert.Contains("Hisn AppFW Permit Loopback V6 Out", names);
        Assert.Contains("Hisn AppFW Permit Loopback V6 In", names);

        Assert.Contains(@"Hisn AppFW Permit Immutable C:\Program Files\Hisn\Hisn.Service.exe (V4 Out)", names);
        Assert.Contains(@"Hisn AppFW Permit Immutable C:\Program Files\Hisn\Hisn.Service.exe (V6 Out)", names);
        Assert.Contains(@"Hisn AppFW Permit Immutable C:\Program Files\Hisn\Hisn.Service.exe (V4 In)", names);
        Assert.Contains(@"Hisn AppFW Permit Immutable C:\Program Files\Hisn\Hisn.Service.exe (V6 In)", names);

        Assert.Contains(@"Hisn AppFW Block C:\Users\Test\Downloads\tor.exe (V4 Out)", names);
        Assert.Contains(@"Hisn AppFW Block C:\Users\Test\Downloads\tor.exe (V6 Out)", names);
        Assert.Contains(@"Hisn AppFW Block C:\Users\Test\Downloads\tor.exe (V4 In)", names);
        Assert.Contains(@"Hisn AppFW Block C:\Users\Test\Downloads\tor.exe (V6 In)", names);

        Assert.Contains(@"Hisn AppFW Permit Allowed C:\Program Files\Google\Chrome\Application\chrome.exe (V4 Out)", names);
        Assert.Contains(@"Hisn AppFW Permit Allowed C:\Program Files\Google\Chrome\Application\chrome.exe (V6 Out)", names);
        Assert.Contains(@"Hisn AppFW Permit Allowed C:\Program Files\Google\Chrome\Application\chrome.exe (V4 In)", names);
        Assert.Contains(@"Hisn AppFW Permit Allowed C:\Program Files\Google\Chrome\Application\chrome.exe (V6 In)", names);

        Assert.Contains("Hisn AppFW Default Block New Apps V4 Out", names);
        Assert.Contains("Hisn AppFW Default Block New Apps V6 Out", names);
        Assert.Contains("Hisn AppFW Default Block New Apps V4 In", names);
        Assert.Contains("Hisn AppFW Default Block New Apps V6 In", names);
    }

    [Fact]
    public void BuildExpectedFilterNames_WithDefaultBlockDisabled_ExcludesDefaultBlockFilters()
    {
        var names = WindowsAppFirewallWfpGateway.BuildExpectedFilterNames(
            immutableAllowPaths: [@"C:\Windows\System32\svchost.exe"],
            allowedPaths: [],
            blockedPaths: [@"C:\Tools\vpn.exe", "   "],
            blockNewAppsByDefault: false);

        // 4 loopback + 4 immutable + 4 blocked = 12 (whitespace path ignored)
        Assert.Equal(12, names.Count);
        Assert.DoesNotContain("Hisn AppFW Default Block New Apps V4 Out", names);
        Assert.DoesNotContain("Hisn AppFW Default Block New Apps V6 Out", names);
        Assert.DoesNotContain("Hisn AppFW Default Block New Apps V4 In", names);
        Assert.DoesNotContain("Hisn AppFW Default Block New Apps V6 In", names);
    }

    [Fact]
    public async Task StubAppFirewallWfpGateway_ApplyVerifyAndRemove_TracksStateCorrectly()
    {
        var gateway = new StubAppFirewallWfpGateway();
        var immutable = new[] { @"C:\Program Files\Hisn\Hisn.Service.exe" };
        var allowed = new[] { @"C:\Program Files\Edge\msedge.exe" };
        var blocked = new[] { @"C:\Users\Test\evil.exe" };

        Assert.False(await gateway.AreAppFirewallFiltersRegisteredAsync());

        var applyResult = await gateway.ApplyAppFirewallFiltersAsync(
            immutable,
            allowed,
            blocked,
            blockNewAppsByDefault: true);

        Assert.True(applyResult.Success);
        Assert.True(await gateway.AreAppFirewallFiltersRegisteredAsync());
        Assert.True(await gateway.VerifyAppFirewallFiltersAsync(immutable, allowed, blocked, blockNewAppsByDefault: true));
        Assert.False(await gateway.VerifyAppFirewallFiltersAsync(immutable, allowed, blocked, blockNewAppsByDefault: false));
        Assert.False(await gateway.VerifyAppFirewallFiltersAsync(immutable, [], blocked, blockNewAppsByDefault: true));

        var removeResult = await gateway.RemoveAppFirewallFiltersAsync();

        Assert.True(removeResult.Success);
        Assert.False(await gateway.AreAppFirewallFiltersRegisteredAsync());
        Assert.False(await gateway.VerifyAppFirewallFiltersAsync(immutable, allowed, blocked, blockNewAppsByDefault: true));
    }

    [Fact]
    public async Task SafeWindowsTeardownManager_WithStubAppFirewall_RemovesAndVerifiesCleanState()
    {
        var wfpGateway = new StubWfpGateway();
        var networkGateway = new StubNetworkGateway();
        var browserGateway = new StubBrowserPolicyGateway();
        var appFirewallGateway = new StubAppFirewallWfpGateway();

        await wfpGateway.RegisterFamilyDnsFiltersAsync(["1.1.1.3"], [], [], NetworkShieldConfig.Default);
        await appFirewallGateway.ApplyAppFirewallFiltersAsync(
            [@"C:\Program Files\Hisn\Hisn.Service.exe"],
            [@"C:\Program Files\Chrome\chrome.exe"],
            [@"C:\Tools\bypass.exe"],
            blockNewAppsByDefault: true);

        var teardown = new SafeWindowsTeardownManager(
            wfpGateway,
            networkGateway,
            browserGateway,
            appFirewallGateway);

        Assert.False(await teardown.VerifyCleanStateAsync());

        var results = await teardown.ExecuteFullTeardownAsync();

        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.True(r.Success));
        Assert.False(await appFirewallGateway.AreAppFirewallFiltersRegisteredAsync());
        Assert.True(await teardown.VerifyCleanStateAsync());
    }

    [Fact]
    public void IsOwnedByHisnFilter_ExcludesAppFirewallSubLayerFromDnsCleanup()
    {
        Assert.True(WindowsWfpGateway.IsOwnedByHisnFilter(WindowsWfpGateway.ProviderKey, WindowsWfpGateway.SubLayerKey));
        Assert.True(WindowsWfpGateway.IsOwnedByHisnFilter(WindowsWfpGateway.ProviderKey, Guid.Empty));
        Assert.False(WindowsWfpGateway.IsOwnedByHisnFilter(WindowsWfpGateway.ProviderKey, WindowsWfpGateway.AppFirewallSubLayerKey));
    }

    [Fact]
    public void BuildExpectedFilterNames_WithSelfExeAndFileExists_IncludesLifelineAndSkipsMissingFiles()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\Hisn\Hisn.Service.exe",
            @"C:\Program Files\Chrome\chrome.exe"
        };

        var names = WindowsAppFirewallWfpGateway.BuildExpectedFilterNames(
            immutableAllowPaths: [],
            allowedPaths: [@"C:\Program Files\Chrome\chrome.exe", @"C:\Missing\gone.exe"],
            blockedPaths: [@"C:\Missing\also_gone.exe"],
            blockNewAppsByDefault: true,
            selfExePath: @"C:\Program Files\Hisn\Hisn.Service.exe",
            fileExists: existing.Contains);

        // 4 loopback + 4 lifeline + 4 allowed + 4 default-block = 16
        Assert.Equal(16, names.Count);
        Assert.Contains(@"Hisn AppFW Permit Lifeline C:\Program Files\Hisn\Hisn.Service.exe (V4 Out)", names);
        Assert.DoesNotContain(@"Hisn AppFW Permit Allowed C:\Missing\gone.exe (V4 Out)", names);
        Assert.DoesNotContain(@"Hisn AppFW Block C:\Missing\also_gone.exe (V4 Out)", names);
    }

    [Fact]
    public void DoFilterSetsMatch_DetectsMissingOrUnexpectedExtraFilters()
    {
        var expected = new[]
        {
            "Hisn AppFW Permit Loopback V4 Out",
            "Hisn AppFW Permit Loopback V4 In"
        };

        var exact = new HashSet<string>(expected, StringComparer.Ordinal);
        Assert.True(WindowsAppFirewallWfpGateway.DoFilterSetsMatch(exact, expected));

        var withExtra = new HashSet<string>(expected, StringComparer.Ordinal)
        {
            "Hisn AppFW Block C:\\Tools\\stale.exe (V4 Out)"
        };
        Assert.False(WindowsAppFirewallWfpGateway.DoFilterSetsMatch(withExtra, expected));

        var missingOne = new HashSet<string>(StringComparer.Ordinal)
        {
            "Hisn AppFW Permit Loopback V4 Out"
        };
        Assert.False(WindowsAppFirewallWfpGateway.DoFilterSetsMatch(missingOne, expected));
    }

    [Fact]
    public void MsixPath_ParsesPackageFamilyName_AndGeneratesExpectedFilterNames()
    {
        const string msixPath = "msix://5319275a.whatsappdesktop_cv1g1gvanyjgm";

        Assert.True(WindowsAppFirewallWfpGateway.TryParseMsixPackageFamilyName(msixPath, out var pfn));
        Assert.Equal("5319275a.whatsappdesktop_cv1g1gvanyjgm", pfn);
        Assert.False(WindowsAppFirewallWfpGateway.TryParseMsixPackageFamilyName(@"C:\Windows\notepad.exe", out _));

        Assert.True(WindowsInstalledAppsDiscoveryGateway.TryExtractPackageFamilyName(
            "5319275A.WhatsAppDesktop_2.2400.1.0_x64__cv1g1gvanyjgm",
            out var extractedPfn,
            out var pkgName));
        Assert.Equal("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", extractedPfn);
        Assert.Equal("5319275A.WhatsAppDesktop", pkgName);

        var names = WindowsAppFirewallWfpGateway.BuildExpectedFilterNames(
            immutableAllowPaths: [],
            allowedPaths: [],
            blockedPaths: [msixPath],
            blockNewAppsByDefault: false);

        Assert.Contains($"Hisn AppFW Block {msixPath} (V4 Out)", names);
        Assert.Contains($"Hisn AppFW Block {msixPath} (V6 Out)", names);
        Assert.Contains($"Hisn AppFW Block {msixPath} (V4 In)", names);
        Assert.Contains($"Hisn AppFW Block {msixPath} (V6 In)", names);
    }
}
