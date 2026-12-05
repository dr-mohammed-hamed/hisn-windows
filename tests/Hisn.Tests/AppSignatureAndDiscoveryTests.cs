using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Xunit;

namespace Hisn.Tests;

public sealed class AppSignatureAndDiscoveryTests
{
    [Fact]
    public void AppFirewallDefaults_ImmutableListIsEmpty_AndDefaultAllowedHasExpectedEntries()
    {
        Assert.Empty(AppFirewallDefaults.ImmutableSafetyAllowlistPaths);
        Assert.Empty(AppFirewallDefaults.ResolveExpandedImmutablePaths());

        var entries = AppFirewallDefaults.DefaultAllowedWithWarningEntries;
        Assert.Equal(8, entries.Count);

        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\svchost.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnSvchost");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\lsass.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnSystemAuth");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\services.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnSystemCore");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\wuauclt.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnWindowsUpdate");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\UsoClient.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnWindowsUpdate");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\MoUsoCoreWorker.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnWindowsUpdate");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\System32\msiexec.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnInstaller");
        Assert.Contains(entries, e => e.RelativeOrExpandedPath.Equals(@"%SystemRoot%\explorer.exe", StringComparison.OrdinalIgnoreCase) && e.WarningReasonKey == "WarnExplorer");
    }

    [Fact]
    public void WindowsAppSignatureVerifier_VerifyExecutable_ReturnsValidSignedForCmdExe()
    {
        var verifier = new WindowsAppSignatureVerifier();
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var result = verifier.VerifyExecutable(cmdPath);

        Assert.Equal(AppSignatureStatus.ValidSigned, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.PublisherName));
        Assert.False(string.IsNullOrWhiteSpace(result.Thumbprint));
        Assert.Null(result.FailureReason);

        // Second call should hit cache and return identical values
        var cachedResult = verifier.VerifyExecutable(cmdPath);
        Assert.Equal(result, cachedResult);
    }

    [Fact]
    public void WindowsAppSignatureVerifier_VerifyExecutable_ReturnsUnsignedForUnsignedTempExe()
    {
        var sourceExe = Path.Combine(AppContext.BaseDirectory, "Hisn.Service.exe");
        Assert.True(File.Exists(sourceExe), $"Expected test build output '{sourceExe}' to exist.");

        var tempExe = Path.Combine(Path.GetTempPath(), $"hisn-unsigned-{Guid.NewGuid():N}.exe");
        try
        {
            File.Copy(sourceExe, tempExe, overwrite: true);

            var verifier = new WindowsAppSignatureVerifier();
            var result = verifier.VerifyExecutable(tempExe);

            Assert.Equal(AppSignatureStatus.Unsigned, result.Status);
            Assert.Null(result.PublisherName);
            Assert.Null(result.Thumbprint);
        }
        finally
        {
            if (File.Exists(tempExe))
            {
                File.Delete(tempExe);
            }
        }
    }

    [Fact]
    public void WindowsInstalledAppsDiscoveryGateway_InspectExecutableFile_DetectsDefaultAndUserApps()
    {
        var signatureVerifier = new StubAppSignatureVerifier();
        var gateway = new WindowsInstalledAppsDiscoveryGateway(signatureVerifier);

        var svchostPath = AppFirewallDefaults.ExpandAndNormalizePath(@"%SystemRoot%\System32\svchost.exe");
        var svchostInfo = gateway.InspectExecutableFile(svchostPath);

        Assert.NotNull(svchostInfo);
        Assert.Equal(AppTrustTier.DefaultAllowedWithWarning, svchostInfo.TrustTier);
        Assert.Equal("WarnSvchost", svchostInfo.WarningReasonKey);
        Assert.Equal("Windows Service Host (svchost)", svchostInfo.DisplayName);

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var cmdInfo = gateway.InspectExecutableFile(cmdPath);

        Assert.NotNull(cmdInfo);
        Assert.Equal(AppTrustTier.UserManaged, cmdInfo.TrustTier);
        Assert.Null(cmdInfo.WarningReasonKey);
        Assert.Equal(AppSignatureStatus.ValidSigned, cmdInfo.Signature.Status);

        Assert.Null(gateway.InspectExecutableFile(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe")));
    }

    [Fact]
    public async Task StubInstalledAppsDiscoveryGateway_ReturnsConfiguredAppsDeterministically()
    {
        var gateway = new StubInstalledAppsDiscoveryGateway();
        var signature = new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Contoso", "AABBCC", null);
        var expected = new DiscoveredAppInfo(
            @"C:\Program Files\Contoso\app.exe",
            "Contoso App",
            AppTrustTier.UserManaged,
            IsRunning: true,
            signature,
            WarningReasonKey: null);

        gateway.SetApps([expected]);

        var discovered = await gateway.DiscoverAppsAsync();
        Assert.Single(discovered);
        Assert.Equal(expected, discovered[0]);

        var inspected = gateway.InspectExecutableFile(@"c:\program files\contoso\app.exe");
        Assert.Equal(expected, inspected);
    }

    [Theory]
    [InlineData("S-1-5-21-3623811015-3361044348-30300820-1001", true)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData(".DEFAULT", false)]
    [InlineData("S-1-5-21-3623811015-3361044348-30300820-1001_Classes", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsInteractiveUserSid_FiltersSystemAndClassesSidsCorrectly(string? sidName, bool expected)
    {
        var actual = WindowsInstalledAppsDiscoveryGateway.IsInteractiveUserSid(sidName);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task WindowsInstalledAppsDiscoveryGateway_DiscoverAppsAsync_HandlesStandardPermissionsWithoutThrowing()
    {
        var signatureVerifier = new StubAppSignatureVerifier();
        var gateway = new WindowsInstalledAppsDiscoveryGateway(signatureVerifier);

        var discovered = await gateway.DiscoverAppsAsync();

        Assert.NotNull(discovered);
        Assert.NotEmpty(discovered);
    }

    [Fact]
    public async Task WindowsInstalledAppsDiscoveryGateway_DiscoverAppsAsync_CachesResultsUntilForceRefresh()
    {
        var countingVerifier = new CountingAppSignatureVerifier();
        var gateway = new WindowsInstalledAppsDiscoveryGateway(countingVerifier);

        var firstScan = await gateway.DiscoverAppsAsync(forceRefresh: false);
        var countAfterFirstScan = Volatile.Read(ref countingVerifier.CallCount);
        Assert.NotEmpty(firstScan);
        Assert.True(countAfterFirstScan > 0);

        var cachedScan = await gateway.DiscoverAppsAsync(forceRefresh: false);
        Assert.Equal(countAfterFirstScan, Volatile.Read(ref countingVerifier.CallCount));
        Assert.Equal(firstScan.Count, cachedScan.Count);

        var forcedScan = await gateway.DiscoverAppsAsync(forceRefresh: true);
        var countAfterForcedScan = Volatile.Read(ref countingVerifier.CallCount);
        Assert.True(countAfterForcedScan > countAfterFirstScan);
        Assert.NotEmpty(forcedScan);
    }

    private sealed class CountingAppSignatureVerifier : ISafeAppSignatureVerifier
    {
        private readonly StubAppSignatureVerifier _inner = new();
        public int CallCount;

        public AppSignatureInfo VerifyExecutable(string filePath)
        {
            Interlocked.Increment(ref CallCount);
            return _inner.VerifyExecutable(filePath);
        }
    }
}
