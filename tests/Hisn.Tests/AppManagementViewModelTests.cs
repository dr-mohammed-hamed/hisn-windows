using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Xunit;

namespace Hisn.Tests;

public sealed class AppManagementViewModelTests
{
    [Fact]
    public async Task ToggleAppAsync_Tier2Block_WhenCancelled_RevertsAndDoesNotSendPolicyUpdate()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Windows\System32\svchost.exe",
                "Windows Service Host",
                AppTrustTier.DefaultAllowedWithWarning,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Microsoft Windows",
                WarningReasonKey: "WarnSystem",
                Category: AppCategory.SystemComponent)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService())
        {
            ConfirmWarningAsync = (_, _) => Task.FromResult(false),
            SelectedFilter = AppManagementViewModel.FilterSystem
        };

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);

        await viewModel.ToggleAppAsync(row, desiredAllowed: false);

        Assert.True(row.IsAllowed);
        Assert.Empty(ipcClient.UpdatedPolicies);
    }

    [Fact]
    public async Task ToggleAppAsync_Tier2Block_WhenConfirmed_BlocksAndSendsPolicyUpdate()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Windows\System32\svchost.exe",
                "Windows Service Host",
                AppTrustTier.DefaultAllowedWithWarning,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Microsoft Windows",
                WarningReasonKey: "WarnSystem",
                Category: AppCategory.SystemComponent)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService())
        {
            ConfirmWarningAsync = (_, _) => Task.FromResult(true),
            SelectedFilter = AppManagementViewModel.FilterSystem
        };

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);

        await viewModel.ToggleAppAsync(row, desiredAllowed: false);

        Assert.False(row.IsAllowed);
        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        var rule = Assert.Single(policy.EffectiveAppFirewall.Rules);
        Assert.Equal(@"C:\Windows\System32\svchost.exe", rule.NormalizedPath);
        Assert.False(rule.IsAllowed);
        Assert.True(rule.IsDefaultAllowedEntry);
    }

    [Fact]
    public async Task ToggleAppAsync_AllowingValidSignedApp_PinsPublisherInPolicyRule()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Program Files\Mozilla Firefox\firefox.exe",
                "Mozilla Firefox",
                AppTrustTier.UserManaged,
                IsAllowed: false,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Mozilla Corporation",
                WarningReasonKey: null)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);

        await viewModel.ToggleAppAsync(row, desiredAllowed: true);

        Assert.True(row.IsAllowed);
        Assert.Equal("Mozilla Corporation", row.PinnedPublisher);
        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        var rule = Assert.Single(policy.EffectiveAppFirewall.Rules);
        Assert.True(rule.IsAllowed);
        Assert.Equal("Mozilla Corporation", rule.PinnedPublisher);
    }

    [Fact]
    public async Task SearchFilterAndBlockNewAppsToggle_WorkAsExpected()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Program Files\Hisn\Hisn.Service.exe",
                "Hisn Service",
                AppTrustTier.ImmutableLifeline,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Hisn",
                WarningReasonKey: null,
                Category: AppCategory.SystemComponent),
            new ManagedAppItemDto(
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                "Google Chrome",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Google LLC",
                WarningReasonKey: null,
                Category: AppCategory.DesktopApp),
            new ManagedAppItemDto(
                @"C:\Tools\curl.exe",
                "cURL",
                AppTrustTier.UserManaged,
                IsAllowed: false,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.Unsigned,
                PublisherName: null,
                WarningReasonKey: null,
                Category: AppCategory.BackgroundOrCli)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        Assert.Equal(AppManagementViewModel.FilterApps, viewModel.SelectedFilter);
        var defaultApp = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Google Chrome", defaultApp.DisplayName);

        viewModel.SelectedFilter = AppManagementViewModel.FilterBackground;
        var bgApp = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("cURL", bgApp.DisplayName);

        viewModel.SelectedFilter = AppManagementViewModel.FilterBlocked;
        Assert.Single(viewModel.FilteredApps);
        Assert.Equal("cURL", viewModel.FilteredApps[0].DisplayName);

        viewModel.SelectedFilter = AppManagementViewModel.FilterSystem;
        Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Hisn Service", viewModel.FilteredApps[0].DisplayName);

        viewModel.SelectedFilter = AppManagementViewModel.FilterAllowed;
        Assert.Equal(2, viewModel.FilteredApps.Count);

        viewModel.SelectedFilter = AppManagementViewModel.FilterAll;
        Assert.Equal(3, viewModel.FilteredApps.Count);

        viewModel.SelectedFilter = AppManagementViewModel.FilterApps;
        viewModel.SearchQuery = "curl";
        Assert.Single(viewModel.FilteredApps);
        Assert.Equal("cURL", viewModel.FilteredApps[0].DisplayName);

        viewModel.BlockNewAppsByDefault = true;
        await viewModel.SaveBlockNewAppsCommand.ExecuteAsync(null);
        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        Assert.True(policy.EffectiveAppFirewall.BlockNewAppsByDefault);
    }

    [Fact]
    public async Task DefaultFilter_HidesBackgroundCliAndSystemApps_WhileSearchFindsThemAcrossAllCategories()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Windows\System32\svchost.exe", "Service Host", AppTrustTier.DefaultAllowedWithWarning, true, true, AppSignatureStatus.ValidSigned, "Microsoft", "WarnSvchost", AppCategory.SystemComponent),
            new ManagedAppItemDto(@"C:\Program Files\nodejs\node.exe", "Node.js", AppTrustTier.UserManaged, true, true, AppSignatureStatus.ValidSigned, "OpenJS", null, AppCategory.BackgroundOrCli),
            new ManagedAppItemDto(@"C:\Program Files\Mozilla Firefox\firefox.exe", "Firefox", AppTrustTier.UserManaged, true, true, AppSignatureStatus.ValidSigned, "Mozilla", null, AppCategory.DesktopApp)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Firefox", viewModel.FilteredApps[0].DisplayName);
        Assert.Equal(1, viewModel.DesktopAppsCount);
        Assert.Equal(1, viewModel.BackgroundAppsCount);
        Assert.Equal(1, viewModel.SystemAppsCount);

        viewModel.SearchQuery = "node";
        Assert.True(viewModel.IsCrossCategorySearchActive);
        var foundNode = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Node.js", foundNode.DisplayName);

        viewModel.SearchQuery = "svchost";
        var foundSvchost = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Service Host", foundSvchost.DisplayName);
    }

    [Fact]
    public async Task BlockedFilter_ShowsBlockedAppsAcrossAllCategories()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Program Files\Firefox\firefox.exe", "Firefox", AppTrustTier.UserManaged, false, false, AppSignatureStatus.ValidSigned, "Mozilla", null, AppCategory.DesktopApp),
            new ManagedAppItemDto(@"C:\Tools\uvx.exe", "uvx", AppTrustTier.UserManaged, false, false, AppSignatureStatus.Unsigned, null, null, AppCategory.BackgroundOrCli),
            new ManagedAppItemDto(@"C:\Program Files\Chrome\chrome.exe", "Chrome", AppTrustTier.UserManaged, true, true, AppSignatureStatus.ValidSigned, "Google", null, AppCategory.DesktopApp)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        viewModel.SelectedFilter = AppManagementViewModel.FilterBlocked;

        Assert.Equal(2, viewModel.FilteredApps.Count);
        Assert.Contains(viewModel.FilteredApps, a => a.DisplayName == "Firefox");
        Assert.Contains(viewModel.FilteredApps, a => a.DisplayName == "uvx");
    }

    [Fact]
    public async Task AddManualAppAsync_InspectsFileAndAllowsToggling()
    {
        var ipcClient = new FakeAppIpcClient([])
        {
            InspectedApp = new ManagedAppItemDto(
                @"D:\Apps\CustomApp.exe",
                "CustomApp",
                AppTrustTier.UserManaged,
                IsAllowed: false,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Acme Corp",
                WarningReasonKey: null)
        };
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        var added = await viewModel.AddManualAppAsync(@"D:\Apps\CustomApp.exe");

        Assert.True(added);
        var row = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("CustomApp", row.DisplayName);

        await viewModel.ToggleAppAsync(row, desiredAllowed: true);
        Assert.True(row.IsAllowed);
        Assert.Equal(2, ipcClient.UpdatedPolicies.Count);
        var policy = ipcClient.UpdatedPolicies[^1];
        var rule = Assert.Single(policy.EffectiveAppFirewall.Rules);
        Assert.Equal(@"D:\Apps\CustomApp.exe", rule.NormalizedPath);
        Assert.Equal("Acme Corp", rule.PinnedPublisher);
    }

    [Fact]
    public async Task SaveBlockNewAppsAsync_WhenPersistFails_RevertsToggleValue()
    {
        var ipcClient = new FakeAppIpcClient([]) { FailPolicyUpdate = true };
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        Assert.False(viewModel.BlockNewAppsByDefault);

        viewModel.BlockNewAppsByDefault = true;
        await viewModel.SaveBlockNewAppsAsync();

        Assert.False(viewModel.BlockNewAppsByDefault);
        Assert.Single(ipcClient.UpdatedPolicies);
    }

    [Fact]
    public async Task AddManualAppAsync_PersistsAddedAppToPolicy()
    {
        var ipcClient = new FakeAppIpcClient([])
        {
            InspectedApp = new ManagedAppItemDto(
                @"D:\Apps\SignedTool.exe",
                "SignedTool",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Trusted Vendor",
                WarningReasonKey: null)
        };
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        var added = await viewModel.AddManualAppAsync(@"D:\Apps\SignedTool.exe");

        Assert.True(added);
        var row = Assert.Single(viewModel.FilteredApps);
        Assert.Equal("Trusted Vendor", row.PinnedPublisher);
        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        var rule = Assert.Single(policy.EffectiveAppFirewall.Rules);
        Assert.Equal(@"D:\Apps\SignedTool.exe", rule.NormalizedPath);
        Assert.True(rule.IsAllowed);
        Assert.Equal("Trusted Vendor", rule.PinnedPublisher);
    }

    [Fact]
    public async Task SaveBlockNewAppsAsync_PinsPublisherForExistingSignedAllowedApps()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                "Google Chrome",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Google LLC",
                WarningReasonKey: null),
            new ManagedAppItemDto(
                @"C:\Tools\unsigned.exe",
                "Unsigned Tool",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.Unsigned,
                PublisherName: null,
                WarningReasonKey: null)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        viewModel.BlockNewAppsByDefault = true;
        await viewModel.SaveBlockNewAppsAsync();

        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        Assert.True(policy.EffectiveAppFirewall.BlockNewAppsByDefault);
        var chromeRule = Assert.Single(policy.EffectiveAppFirewall.Rules, r => r.NormalizedPath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Google LLC", chromeRule.PinnedPublisher);
    }

    [Fact]
    public async Task ShowTechnicalRowDetails_PropagatesToExistingAndNewlyLoadedRows()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                "Google Chrome",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: true,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Google LLC",
                WarningReasonKey: null)
        ]);
        using var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        Assert.All(viewModel.FilteredApps, row => Assert.False(row.ShowTechnicalDetails));

        viewModel.ShowTechnicalRowDetails = true;
        Assert.All(viewModel.FilteredApps, row => Assert.True(row.ShowTechnicalDetails));

        await viewModel.RefreshAppsAsync();
        Assert.All(viewModel.FilteredApps, row => Assert.True(row.ShowTechnicalDetails));

        viewModel.ShowTechnicalRowDetails = false;
        Assert.All(viewModel.FilteredApps, row => Assert.False(row.ShowTechnicalDetails));
    }

    private sealed class FakeAppIpcClient(IReadOnlyList<ManagedAppItemDto> initialApps) : IIpcClient
    {
        public List<DevicePolicyBundle> UpdatedPolicies { get; } = [];
        public List<bool> GetManagedAppsForceRefreshCalls { get; } = [];
        public ManagedAppItemDto? InspectedApp { get; init; }
        public bool ReturnNullSnapshot { get; init; }
        public bool ReturnNullManagedApps { get; set; }
        public bool FailPolicyUpdate { get; init; }
        public bool RequireTokenOnWeakening { get; init; }
        public DevicePolicyBundle InitialPolicy { get; init; } = DevicePolicyBundle.Default;
        public GuardianStatusDto? GuardianStatus { get; init; }
        public UnlockTokenResultDto? UnlockResult { get; init; }

        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ProtectionSnapshotDto?>(ReturnNullSnapshot
                ? null
                : new ProtectionSnapshotDto(
                    IsOverallProtected: true,
                    DnsMode: DnsProtectionMode.FamilyEnforced,
                    ActiveProvider: FamilyDnsProvider.CloudflareFamily,
                    ShieldStatuses: [],
                    ActivePolicy: InitialPolicy,
                    SnapshotTimeUtc: DateTimeOffset.UtcNow,
                    ServiceVersion: "1.0.0"));

        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
            DevicePolicyBundle policy,
            ProtectionTransitionToken? token = null,
            CancellationToken cancellationToken = default)
        {
            UpdatedPolicies.Add(policy);
            if (RequireTokenOnWeakening && token is null)
            {
                return Task.FromResult<IReadOnlyList<ShieldResult>>(
                    [ShieldResult.Fail("ProtectionEngine", "Guardian authorization required.", "TransitionTokenRequired")]);
            }

            return Task.FromResult<IReadOnlyList<ShieldResult>>(FailPolicyUpdate
                ? [ShieldResult.Fail("AppFirewall", "Simulated failure")]
                : [ShieldResult.Ok("AppFirewall")]);
        }

        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(
            string reason,
            ProtectionTransitionToken? transitionToken,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(GuardianStatus);

        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(
            string? newPin,
            int cooldownMinutes,
            string? currentPin,
            ProtectionTransitionToken? transitionToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SetGuardianLockResultDto(false, "NotImplemented", null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
            string? pin,
            string reason,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(UnlockResult ?? new UnlockTokenResultDto(false, "NotImplemented", null, null, 0));

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(
            string outputDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticsExportResultDto(false, null, "NotImplemented"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default) =>
            GetManagedAppsAsync(forceRefresh: false, cancellationToken);

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(
            bool forceRefresh,
            CancellationToken cancellationToken = default)
        {
            GetManagedAppsForceRefreshCalls.Add(forceRefresh);
            return Task.FromResult<GetManagedAppsResponseDto?>(ReturnNullManagedApps
                ? null
                : new GetManagedAppsResponseDto(false, initialApps));
        }

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(
            string filePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(InspectedApp is not null
                ? new InspectAppFileResponseDto(true, InspectedApp, null)
                : new InspectAppFileResponseDto(false, null, "Not found"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SaveBlockNewAppsAsync_WhenPolicyNotLoaded_DoesNotOverwriteWithDefault()
    {
        var ipcClient = new FakeAppIpcClient([]) { ReturnNullSnapshot = true };
        var localization = new LocalizationService();
        var viewModel = new AppManagementViewModel(ipcClient, localization);

        await viewModel.SaveBlockNewAppsAsync();

        Assert.Empty(ipcClient.UpdatedPolicies);
        Assert.Equal(localization.GetString("PolicyNotLoadedError"), viewModel.StatusMessage);
    }

    [Fact]
    public async Task ToggleAppAsync_WhenTransitionTokenRequired_AndNoPinOrCooldown_AutoClaimsTokenAndSaves()
    {
        var token = new ProtectionTransitionToken(Guid.NewGuid(), "Test", "Test", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), "sig");
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Apps\Tool.exe", "Tool", AppTrustTier.UserManaged, IsAllowed: false, IsRunning: false, AppSignatureStatus.Unsigned, null, null)
        ])
        {
            RequireTokenOnWeakening = true,
            GuardianStatus = new GuardianStatusDto(HasPin: false, CooldownMinutes: 0, HasPendingUnlock: false, UnlockAtUtc: null, RemainingSeconds: 0, IsReadyToClaim: false, ClockTamperDetected: false),
            UnlockResult = new UnlockTokenResultDto(true, "Granted", null, token, 0)
        };
        var localization = new LocalizationService();
        var viewModel = new AppManagementViewModel(ipcClient, localization);

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);

        await viewModel.ToggleAppAsync(row, desiredAllowed: true);

        Assert.False(viewModel.IsGuardianPromptVisible);
        Assert.Equal(2, ipcClient.UpdatedPolicies.Count);
        Assert.True(row.IsAllowed);
    }

    [Fact]
    public async Task ToggleAppAsync_WhenTransitionTokenRequired_AndPinActive_ShowsGuardianPromptAndAuthorizesOnPin()
    {
        var token = new ProtectionTransitionToken(Guid.NewGuid(), "Guardian", "Test", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), "sig");
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Apps\Tool.exe", "Tool", AppTrustTier.UserManaged, IsAllowed: false, IsRunning: false, AppSignatureStatus.Unsigned, null, null)
        ])
        {
            RequireTokenOnWeakening = true,
            GuardianStatus = new GuardianStatusDto(HasPin: true, CooldownMinutes: 0, HasPendingUnlock: false, UnlockAtUtc: null, RemainingSeconds: 0, IsReadyToClaim: false, ClockTamperDetected: false, LockMode: Hisn.Core.Models.SelfControlLockMode.KeyFile),
            UnlockResult = new UnlockTokenResultDto(true, "Granted", null, token, 0)
        };
        var localization = new LocalizationService();
        var viewModel = new AppManagementViewModel(ipcClient, localization);

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);

        await viewModel.ToggleAppAsync(row, desiredAllowed: true);

        Assert.True(viewModel.IsGuardianPromptVisible);
        Assert.True(viewModel.GuardianHasPin);
        Assert.Single(ipcClient.UpdatedPolicies);

        viewModel.GuardianPinInput = "1234";
        await viewModel.AuthorizeAndSaveCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsGuardianPromptVisible);
        Assert.Equal(2, ipcClient.UpdatedPolicies.Count);
        Assert.True(row.IsAllowed);
    }

    [Fact]
    public async Task SaveRequireGuardianAsync_PersistsUpdatedFlag()
    {
        var ipcClient = new FakeAppIpcClient([]);
        var localization = new LocalizationService();
        var viewModel = new AppManagementViewModel(ipcClient, localization);

        await viewModel.LoadAppsAsync();
        Assert.True(viewModel.RequireGuardianForWeakening);

        viewModel.RequireGuardianForWeakening = false;
        await viewModel.SaveRequireGuardianAsync();

        var updated = Assert.Single(ipcClient.UpdatedPolicies);
        Assert.False(updated.AppFirewall?.RequireGuardianForWeakening);
    }

    [Fact]
    public async Task LoadAppsAsync_WhenServiceOfflineOnInitialLoad_SetsLoadErrorAndRetryReloadsApps()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Apps\Tool.exe", "Tool", AppTrustTier.UserManaged, IsAllowed: true, IsRunning: false, AppSignatureStatus.Unsigned, null, null)
        ])
        {
            ReturnNullManagedApps = true
        };
        var localization = new LocalizationService();
        var viewModel = new AppManagementViewModel(ipcClient, localization);

        await viewModel.LoadAppsAsync();

        Assert.True(viewModel.HasLoadError);
        Assert.False(viewModel.HasNoFilteredApps);
        Assert.False(viewModel.IsInitialLoading);
        Assert.Single(ipcClient.GetManagedAppsForceRefreshCalls);

        ipcClient.ReturnNullManagedApps = false;
        await viewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasLoadError);
        Assert.False(viewModel.HasNoFilteredApps);
        Assert.False(viewModel.IsInitialLoading);
        Assert.Equal([false, false], ipcClient.GetManagedAppsForceRefreshCalls);
        Assert.Single(viewModel.FilteredApps);
    }

    [Fact]
    public async Task RefreshAppsCommand_WhenAppsAlreadyLoaded_ForcesRefreshAndKeepsHasNoFilteredAppsFalse()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(@"C:\Apps\Tool.exe", "Tool", AppTrustTier.UserManaged, IsAllowed: true, IsRunning: false, AppSignatureStatus.Unsigned, null, null)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        Assert.Single(viewModel.FilteredApps);
        Assert.False(viewModel.HasNoFilteredApps);

        await viewModel.RefreshAppsCommand.ExecuteAsync(null);

        Assert.Equal([false, true], ipcClient.GetManagedAppsForceRefreshCalls);
        Assert.False(viewModel.HasNoFilteredApps);
        Assert.False(viewModel.IsRefreshing);
        Assert.Single(viewModel.FilteredApps);
    }

    [Fact]
    public async Task SetAppRestrictionMode_BlockLaunch_AddsProcessNameAndBlocksNetwork()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Games\SampleGame\game.exe",
                "Sample Game",
                AppTrustTier.UserManaged,
                IsAllowed: true,
                IsRunning: false,
                AppSignatureStatus.Unsigned,
                PublisherName: null,
                WarningReasonKey: null,
                Category: AppCategory.DesktopApp)
        ]);
        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);
        Assert.Equal(AppRestrictionMode.Allowed, row.RestrictionMode);

        await viewModel.SetAppRestrictionModeAsync(row, AppRestrictionMode.BlockLaunchCompletely);

        Assert.Equal(AppRestrictionMode.BlockLaunchCompletely, row.RestrictionMode);
        Assert.False(row.IsAllowed);
        var policy = Assert.Single(ipcClient.UpdatedPolicies);
        var rule = Assert.Single(policy.EffectiveAppFirewall.Rules);
        Assert.False(rule.IsAllowed);
        Assert.Contains("game", policy.EffectiveProcessGuard.CustomBlockedProcessNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetAppRestrictionMode_DowngradeFromBlockLaunchToAllowed_RequiresGuardianAuthorization()
    {
        var ipcClient = new FakeAppIpcClient(
        [
            new ManagedAppItemDto(
                @"C:\Games\SampleGame\game.exe",
                "Sample Game",
                AppTrustTier.UserManaged,
                IsAllowed: false,
                IsRunning: false,
                AppSignatureStatus.Unsigned,
                PublisherName: null,
                WarningReasonKey: null,
                Category: AppCategory.DesktopApp)
        ])
        {
            InitialPolicy = DevicePolicyBundle.Default with
            {
                AppFirewall = AppFirewallConfig.Default with
                {
                    Rules = [new AppNetworkRule(@"C:\Games\SampleGame\game.exe", "Sample Game", IsAllowed: false)]
                },
                ProcessGuard = ProcessGuardConfig.Default with
                {
                    CustomBlockedProcessNames = ["game"]
                }
            },
            RequireTokenOnWeakening = true,
            GuardianStatus = new GuardianStatusDto(
                HasPin: true,
                CooldownMinutes: 0,
                HasPendingUnlock: false,
                UnlockAtUtc: null,
                RemainingSeconds: 0,
                IsReadyToClaim: false,
                ClockTamperDetected: false,
                LockMode: SelfControlLockMode.KeyFile)
        };

        var viewModel = new AppManagementViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadAppsAsync();
        var row = Assert.Single(viewModel.FilteredApps);
        Assert.Equal(AppRestrictionMode.BlockLaunchCompletely, row.RestrictionMode);

        await viewModel.SetAppRestrictionModeAsync(row, AppRestrictionMode.Allowed);

        Assert.True(viewModel.IsGuardianPromptVisible);
        Assert.Equal(AppRestrictionMode.BlockLaunchCompletely, row.RestrictionMode);
        Assert.False(row.IsAllowed);
        Assert.Single(ipcClient.UpdatedPolicies);
    }
}
