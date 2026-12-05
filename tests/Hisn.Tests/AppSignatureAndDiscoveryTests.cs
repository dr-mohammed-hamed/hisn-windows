using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Helpers;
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
        Assert.Equal(AppCategory.SystemComponent, svchostInfo.Category);
        Assert.Equal("WarnSvchost", svchostInfo.WarningReasonKey);
        Assert.Equal("Windows Service Host (svchost)", svchostInfo.DisplayName);

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var cmdInfo = gateway.InspectExecutableFile(cmdPath);

        Assert.NotNull(cmdInfo);
        Assert.Equal(AppTrustTier.UserManaged, cmdInfo.TrustTier);
        Assert.Equal(AppCategory.SystemComponent, cmdInfo.Category);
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

    [Fact]
    public void PeSubsystemDetector_DetectsConsoleSubsystemForCmdExe()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Equal(PeExecutableSubsystem.WindowsCui, PeSubsystemDetector.Detect(cmdPath));
    }

    [Fact]
    public void PeSubsystemDetector_DetectsGuiSubsystemForExplorerExe()
    {
        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Assert.Equal(PeExecutableSubsystem.WindowsGui, PeSubsystemDetector.Detect(explorerPath));
    }

    [Fact]
    public void PeSubsystemDetector_ReturnsUnknownForInvalidOrMissingFile()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"hisn-missing-{Guid.NewGuid():N}.exe");
        Assert.Equal(PeExecutableSubsystem.Unknown, PeSubsystemDetector.Detect(missingPath));

        var tempText = Path.Combine(Path.GetTempPath(), $"hisn-notpe-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tempText, "not a pe file");
            Assert.Equal(PeExecutableSubsystem.Unknown, PeSubsystemDetector.Detect(tempText));
        }
        finally
        {
            if (File.Exists(tempText))
            {
                File.Delete(tempText);
            }
        }
    }

    [Theory]
    [InlineData(@"%SystemRoot%\System32\svchost.exe", AppTrustTier.DefaultAllowedWithWarning, false, false, PeExecutableSubsystem.WindowsGui, AppCategory.SystemComponent)]
    [InlineData(@"%SystemRoot%\System32\cmd.exe", AppTrustTier.UserManaged, false, false, PeExecutableSubsystem.WindowsCui, AppCategory.SystemComponent)]
    [InlineData(@"C:\Program Files\nodejs\node.exe", AppTrustTier.UserManaged, true, false, PeExecutableSubsystem.WindowsCui, AppCategory.BackgroundOrCli)]
    [InlineData(@"C:\Users\Me\AppData\Local\Discord\app\Discord.exe", AppTrustTier.UserManaged, true, false, PeExecutableSubsystem.WindowsGui, AppCategory.DesktopApp)]
    [InlineData(@"C:\Users\Me\AppData\Local\Tool\helper.exe", AppTrustTier.UserManaged, false, false, PeExecutableSubsystem.WindowsGui, AppCategory.BackgroundOrCli)]
    [InlineData(@"C:\Tools\PortableApp\app.exe", AppTrustTier.UserManaged, false, true, PeExecutableSubsystem.WindowsGui, AppCategory.DesktopApp)]
    internal void ClassifyExecutable_CategorizesGuiCliSystemAndBackgroundCorrectly(
        string rawPath,
        AppTrustTier trustTier,
        bool isInstalled,
        bool hasMainWindow,
        PeExecutableSubsystem subsystem,
        AppCategory expectedCategory)
    {
        var normalizedPath = AppFirewallDefaults.ExpandAndNormalizePath(rawPath);
        var actual = WindowsInstalledAppsDiscoveryGateway.ClassifyExecutable(
            normalizedPath,
            trustTier,
            isInstalled,
            hasMainWindow,
            subsystem);

        Assert.Equal(expectedCategory, actual);
    }

    [Fact]
    public void WindowsAppIconExtractorGateway_ExtractsAndCachesPngForExplorerExe()
    {
        var tempCacheDir = Path.Combine(Path.GetTempPath(), $"hisn-icon-test-{Guid.NewGuid():N}");
        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        try
        {
            var gateway = new WindowsAppIconExtractorGateway(tempCacheDir);
            Assert.Null(gateway.TryGetCachedIconPath(explorerPath));

            var extractedPath = gateway.GetOrExtractIconPath(explorerPath);
            Assert.NotNull(extractedPath);
            Assert.True(File.Exists(extractedPath));
            Assert.EndsWith(".png", extractedPath, StringComparison.OrdinalIgnoreCase);

            var header = new byte[4];
            using (var fs = File.OpenRead(extractedPath))
            {
                var read = fs.Read(header, 0, 4);
                Assert.Equal(4, read);
            }

            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, header);
            Assert.Equal(extractedPath, gateway.TryGetCachedIconPath(explorerPath));
        }
        finally
        {
            if (Directory.Exists(tempCacheDir))
            {
                Directory.Delete(tempCacheDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WindowsAppIconExtractorGateway_ConcurrentExtraction_SucceedsWithoutOrphanTempFiles()
    {
        var tempCacheDir = Path.Combine(Path.GetTempPath(), $"hisn-icon-race-{Guid.NewGuid():N}");
        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        try
        {
            var gateway = new WindowsAppIconExtractorGateway(tempCacheDir);
            var tasks = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() => gateway.GetOrExtractIconPath(explorerPath)))
                .ToArray();

            var results = await Task.WhenAll(tasks);
            Assert.All(results, path => Assert.NotNull(path));
            Assert.Single(results.Distinct(StringComparer.OrdinalIgnoreCase));
            Assert.Empty(Directory.EnumerateFiles(tempCacheDir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(tempCacheDir))
            {
                Directory.Delete(tempCacheDir, recursive: true);
            }
        }
    }

    [Fact]
    public void WindowsAppIconExtractorGateway_ReturnsNullForMissingFile()
    {
        var tempCacheDir = Path.Combine(Path.GetTempPath(), $"hisn-icon-test-{Guid.NewGuid():N}");
        try
        {
            var gateway = new WindowsAppIconExtractorGateway(tempCacheDir);
            var missingPath = Path.Combine(Path.GetTempPath(), $"hisn-missing-{Guid.NewGuid():N}.exe");
            Assert.Null(gateway.GetOrExtractIconPath(missingPath));
        }
        finally
        {
            if (Directory.Exists(tempCacheDir))
            {
                Directory.Delete(tempCacheDir, recursive: true);
            }
        }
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
