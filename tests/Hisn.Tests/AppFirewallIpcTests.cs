using System.Security.Cryptography;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Dns;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Hisn.Service.Shields;
using Hisn.Service.Strategies;
using Hisn.UI.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public sealed class AppFirewallIpcTests : IAsyncLifetime, IDisposable
{
    private readonly string _tempDir;
    private readonly string _pipeName;
    private readonly ProtectionEngine _engine;
    private readonly GuardianLockService _guardianLockService;
    private readonly TrustedTimeProvider _trustedTimeProvider;
    private readonly UpstreamDnsForwarder _forwarder;
    private readonly LocalDnsProxyServer _dnsProxy;
    private readonly StubInstalledAppsDiscoveryGateway _appDiscoveryGateway;
    private readonly StubAppIconExtractorGateway _appIconExtractor;
    private readonly NamedPipeServerHost _server;
    private readonly NamedPipeIpcClient _client;

    public AppFirewallIpcTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"HisnAppFwIpcTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _pipeName = $"Hisn_AppFw_Test_Pipe_{Guid.NewGuid():N}";

        var dbPath = Path.Combine(_tempDir, "hisn_appfw_ipc_test.db");
        var factory = new SqliteConnectionFactory(dbPath);
        var migrator = new SqliteSchemaMigrator(factory);
        migrator.MigrateAsync().GetAwaiter().GetResult();

        var policyRepo = new SqlitePolicyRepository(factory);
        var diagRepo = new SqliteDiagnosticRepository(factory);
        var authRepo = new SqliteGuardianAuthRepository(factory);
        var recorder = new DefaultBlackBoxRecorder(diagRepo, NullLogger<DefaultBlackBoxRecorder>.Instance);
        var guard = new DefaultProtectionTransitionGuard(factory, RandomNumberGenerator.GetBytes(32));
        _trustedTimeProvider = new TrustedTimeProvider(NullLogger<TrustedTimeProvider>.Instance);
        _guardianLockService = new GuardianLockService(authRepo, guard, _trustedTimeProvider, recorder);

        var strategy = new SystemAdapterDnsEngine(
            new StubNetworkGateway(),
            new StubWfpGateway(),
            new StubBrowserPolicyGateway());
        var dnsShield = new DnsProtectionShield(strategy);
        var processShield = new ProcessGuardShield(new StubProcessGuardGateway(), recorder);

        _engine = new ProtectionEngine([dnsShield, processShield], guard, recorder, DevicePolicyBundle.Default);
        _engine.ApplyPolicyAsync(DevicePolicyBundle.Default).GetAwaiter().GetResult();

        _forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        _dnsProxy = new LocalDnsProxyServer(_forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);
        _appDiscoveryGateway = new StubInstalledAppsDiscoveryGateway();
        _appIconExtractor = new StubAppIconExtractorGateway();

        _server = new NamedPipeServerHost(
            _engine,
            policyRepo,
            recorder,
            new StubIpcPipeFactory(),
            NullLogger<NamedPipeServerHost>.Instance,
            _pipeName,
            _dnsProxy,
            _guardianLockService,
            diagnosticsExporter: null,
            _appDiscoveryGateway,
            appIconExtractor: _appIconExtractor);

        _client = new NamedPipeIpcClient(_pipeName);
    }

    public async Task InitializeAsync()
    {
        await _server.StartAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _server.Dispose();
        _engine.Dispose();
        _guardianLockService.Dispose();
        _trustedTimeProvider.Dispose();
        _dnsProxy.Dispose();
        _forwarder.Dispose();
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.StopAsync(CancellationToken.None);
        Dispose();

        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetManagedAppsAsync_MergesDiscoveredAppsAndCustomRules_WithAccurateIsAllowed()
    {
        var lifelinePath = @"C:\Windows\System32\svchost.exe";
        var browserPath = @"C:\Program Files\TestBrowser\browser.exe";
        var userAppPath = @"C:\Apps\UserTool\tool.exe";
        var customOnlyPath = @"C:\Custom\ManualApp\manual.exe";

        _appDiscoveryGateway.SetApps([
            new DiscoveredAppInfo(
                lifelinePath,
                "Service Host",
                AppTrustTier.ImmutableLifeline,
                IsRunning: true,
                new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Microsoft Windows", null, null),
                WarningReasonKey: null),
            new DiscoveredAppInfo(
                browserPath,
                "Test Browser",
                AppTrustTier.DefaultAllowedWithWarning,
                IsRunning: true,
                new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Browser Corp", null, null),
                WarningReasonKey: "BrowserWarning"),
            new DiscoveredAppInfo(
                userAppPath,
                "User Tool",
                AppTrustTier.UserManaged,
                IsRunning: false,
                new AppSignatureInfo(AppSignatureStatus.Unsigned, null, null, "No signature"),
                WarningReasonKey: null)
        ]);

        var updatedPolicy = DevicePolicyBundle.Default with
        {
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: true,
                EnforceSignaturePinning: true,
                RequireGuardianForWeakening: false,
                Rules:
                [
                    new AppNetworkRule(lifelinePath, "Service Host", IsAllowed: false),
                    new AppNetworkRule(customOnlyPath, "Manual App", IsAllowed: true, PinnedPublisher: "Custom Pub")
                ])
        };

        var unlock = await _guardianLockService.RequestOrClaimUnlockAsync(null, "Test setup");
        var applyResults = await _engine.ApplyPolicyAsync(updatedPolicy, unlock.Token);
        Assert.All(applyResults, r => Assert.True(r.Success));

        var response = await _client.GetManagedAppsAsync();
        Assert.NotNull(response);
        Assert.True(response.BlockNewAppsByDefault);
        Assert.Equal(4, response.Apps.Count);

        var lifeline = Assert.Single(response.Apps, a => string.Equals(a.NormalizedPath, lifelinePath, StringComparison.OrdinalIgnoreCase));
        Assert.True(lifeline.IsAllowed);

        var browser = Assert.Single(response.Apps, a => string.Equals(a.NormalizedPath, browserPath, StringComparison.OrdinalIgnoreCase));
        Assert.True(browser.IsAllowed);
        Assert.Equal("BrowserWarning", browser.WarningReasonKey);

        var userTool = Assert.Single(response.Apps, a => string.Equals(a.NormalizedPath, userAppPath, StringComparison.OrdinalIgnoreCase));
        Assert.False(userTool.IsAllowed);

        var customApp = Assert.Single(response.Apps, a => string.Equals(a.NormalizedPath, customOnlyPath, StringComparison.OrdinalIgnoreCase));
        Assert.True(customApp.IsAllowed);
        Assert.Equal("Manual App", customApp.DisplayName);
        Assert.Equal("Custom Pub", customApp.PublisherName);
    }

    [Fact]
    public async Task InspectAppFileAsync_ValidExe_ReturnsInspectedApp()
    {
        var exePath = Path.Combine(_tempDir, "sample.exe");
        await File.WriteAllBytesAsync(exePath, [0x4D, 0x5A]);

        _appDiscoveryGateway.SetApps([
            new DiscoveredAppInfo(
                exePath,
                "Sample App",
                AppTrustTier.UserManaged,
                IsRunning: false,
                new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Sample Publisher", null, null),
                WarningReasonKey: null)
        ]);

        var updatedPolicy = DevicePolicyBundle.Default with
        {
            AppFirewall = new AppFirewallConfig(
                Enabled: true,
                BlockNewAppsByDefault: true,
                EnforceSignaturePinning: true,
                RequireGuardianForWeakening: false,
                Rules: [new AppNetworkRule(exePath, "Sample App", IsAllowed: true)])
        };
        await _engine.ApplyPolicyAsync(updatedPolicy);

        var result = await _client.InspectAppFileAsync(exePath);

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.App);
        Assert.Equal("Sample App", result.App.DisplayName);
        Assert.True(result.App.IsAllowed);
        Assert.Equal(AppSignatureStatus.ValidSigned, result.App.SignatureStatus);
        Assert.Equal("Sample Publisher", result.App.PublisherName);
    }

    [Fact]
    public async Task InspectAppFileAsync_InvalidOrNonExePaths_ReturnsFailure()
    {
        var txtPath = Path.Combine(_tempDir, "notes.txt");
        await File.WriteAllTextAsync(txtPath, "hello");

        var nonExeResult = await _client.InspectAppFileAsync(txtPath);
        Assert.False(nonExeResult.Success);
        Assert.Null(nonExeResult.App);
        Assert.False(string.IsNullOrWhiteSpace(nonExeResult.ErrorMessage));

        var missingExePath = Path.Combine(_tempDir, "missing.exe");
        var missingResult = await _client.InspectAppFileAsync(missingExePath);
        Assert.False(missingResult.Success);
        Assert.Null(missingResult.App);
        Assert.False(string.IsNullOrWhiteSpace(missingResult.ErrorMessage));

        var emptyResult = await _client.InspectAppFileAsync("   ");
        Assert.False(emptyResult.Success);
        Assert.Null(emptyResult.App);
        Assert.False(string.IsNullOrWhiteSpace(emptyResult.ErrorMessage));
    }

    [Fact]
    public async Task GetManagedApps_PropagatesCategoryAndCachedIconPath()
    {
        var nodePath = Path.Combine(_tempDir, "node.exe");
        var iconPath = Path.Combine(_tempDir, "node.png");
        await File.WriteAllBytesAsync(nodePath, [0x4D, 0x5A]);
        await File.WriteAllBytesAsync(iconPath, [0x89, 0x50, 0x4E, 0x47]);

        _appDiscoveryGateway.SetApps([
            new DiscoveredAppInfo(
                nodePath,
                "Node.js",
                AppTrustTier.UserManaged,
                IsRunning: true,
                new AppSignatureInfo(AppSignatureStatus.ValidSigned, "OpenJS", null, null),
                WarningReasonKey: null,
                Category: AppCategory.BackgroundOrCli)
        ]);
        _appIconExtractor.SetIconPath(nodePath, iconPath);

        var response = await _client.GetManagedAppsAsync();
        Assert.NotNull(response);
        var item = Assert.Single(response.Apps);
        Assert.Equal(AppCategory.BackgroundOrCli, item.Category);
        Assert.Equal(iconPath, item.IconCachePath);
    }

    [Fact]
    public async Task GetAppIcon_ReturnsCachedPathForValidExe_AndRejectsUncPaths()
    {
        var appPath = Path.Combine(_tempDir, "app.exe");
        var iconPath = Path.Combine(_tempDir, "app.png");
        await File.WriteAllBytesAsync(appPath, [0x4D, 0x5A]);
        await File.WriteAllBytesAsync(iconPath, [0x89, 0x50, 0x4E, 0x47]);
        _appIconExtractor.SetIconPath(appPath, iconPath);

        var validResponse = await _client.GetAppIconAsync(appPath);
        Assert.NotNull(validResponse);
        Assert.True(validResponse.Success);
        Assert.Equal(iconPath, validResponse.IconCachePath);

        var uncResponse = await _client.GetAppIconAsync(@"\\evil-server\share\app.exe");
        Assert.NotNull(uncResponse);
        Assert.False(uncResponse.Success);
        Assert.Null(uncResponse.IconCachePath);

        var relativeResponse = await _client.GetAppIconAsync("cmd.exe");
        Assert.NotNull(relativeResponse);
        Assert.False(relativeResponse.Success);
        Assert.Null(relativeResponse.IconCachePath);

        var adsResponse = await _client.GetAppIconAsync($"{appPath}:stream.exe");
        Assert.NotNull(adsResponse);
        Assert.False(adsResponse.Success);
        Assert.Null(adsResponse.IconCachePath);
    }
}
