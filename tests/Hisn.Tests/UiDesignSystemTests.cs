using System.Globalization;
using System.IO;
using System.Windows;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Converters;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Wpf.Ui.Controls;
using Xunit;

namespace Hisn.Tests;

public sealed class UiDesignSystemTests
{
    [Fact]
    public void UiConverters_ReturnExpectedValues()
    {
        var stringConv = new StringNotEmptyToVisibilityConverter();
        Assert.Equal(Visibility.Collapsed, stringConv.Convert(null, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, stringConv.Convert("   ", typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, stringConv.Convert("Hello", typeof(Visibility), null, CultureInfo.InvariantCulture));

        var invBoolConv = new InverseBoolToVisibilityConverter();
        Assert.Equal(Visibility.Collapsed, invBoolConv.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, invBoolConv.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));

        var toneConv = new ToneToInfoBarSeverityConverter();
        Assert.Equal(InfoBarSeverity.Success, toneConv.Convert("Success", typeof(InfoBarSeverity), null, CultureInfo.InvariantCulture));
        Assert.Equal(InfoBarSeverity.Warning, toneConv.Convert("Warning", typeof(InfoBarSeverity), null, CultureInfo.InvariantCulture));
        Assert.Equal(InfoBarSeverity.Error, toneConv.Convert("Error", typeof(InfoBarSeverity), null, CultureInfo.InvariantCulture));
        Assert.Equal(InfoBarSeverity.Informational, toneConv.Convert("Neutral", typeof(InfoBarSeverity), null, CultureInfo.InvariantCulture));

        var appConv = new BoolToAppearanceConverter();
        Assert.Equal(ControlAppearance.Primary, appConv.Convert(true, typeof(ControlAppearance), null, CultureInfo.InvariantCulture));
        Assert.Equal(ControlAppearance.Secondary, appConv.Convert(false, typeof(ControlAppearance), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ThemeService_PersistsAndReloadsPreference_AcrossInstances()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "HisnThemeTest_" + Guid.NewGuid().ToString("N"));
        var themeFile = Path.Combine(tempDir, "ui-theme.txt");
        try
        {
            var initial = new ThemeService(themeFile);
            Assert.Equal(AppThemePreference.System, initial.CurrentTheme);

            initial.ApplyTheme(AppThemePreference.Dark);
            Assert.Equal(AppThemePreference.Dark, initial.CurrentTheme);
            Assert.True(File.Exists(themeFile));

            var reloaded = new ThemeService(themeFile);
            Assert.Equal(AppThemePreference.Dark, reloaded.CurrentTheme);

            File.WriteAllText(themeFile, "InvalidThemeValue");
            var fallback = new ThemeService(themeFile);
            Assert.Equal(AppThemePreference.System, fallback.CurrentTheme);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task HomeViewModel_ComputesBlockedRateAndShieldCounts_SafelyWithZeroQueries()
    {
        var zeroSnapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses: [],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0",
            TotalDnsQueries: 0,
            BlockedDnsQueries: 0);

        var ipc = new StubIpcClient(zeroSnapshot, []);
        var vm = new HomeViewModel(ipc, new LocalizationService());

        await vm.RefreshStatusCommand.ExecuteAsync(null);
        Assert.Equal(0.0, vm.BlockedRatePercent);
        Assert.Equal("0%", vm.BlockedRateText);
        Assert.Equal("0 / 0", vm.ActiveShieldCountText);

        ipc.Snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses:
            [
                new ShieldStatus("DnsShield", ShieldState.Active, "OK", DateTimeOffset.UtcNow),
                new ShieldStatus("NetworkShield", ShieldState.Degraded, "Warn", DateTimeOffset.UtcNow)
            ],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0",
            TotalDnsQueries: 100,
            BlockedDnsQueries: 25);

        await vm.RefreshStatusCommand.ExecuteAsync(null);
        Assert.Equal(25.0, vm.BlockedRatePercent);
        Assert.Equal("25%", vm.BlockedRateText);
        Assert.Equal("1 / 2", vm.ActiveShieldCountText);
    }

    [Fact]
    public async Task SelfControlViewModel_InstantSave_PersistsChangesImmediatelyAndMaintainsCleanState()
    {
        var snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses: [],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0");

        var ipc = new StubIpcClient(snapshot, []);
        using var vm = new SelfControlViewModel(ipc, new LocalizationService());

        await vm.LoadPolicyCommand.ExecuteAsync(null);
        var original = vm.IsIncognitoBlocked;

        vm.IsIncognitoBlocked = !original;
        await vm.WaitForPendingSaveAsync();

        Assert.Equal(1, ipc.PolicyUpdateCalls);
        Assert.NotNull(ipc.LastUpdatedPolicy);
        Assert.Equal(!original, ipc.LastUpdatedPolicy!.BrowserIncognitoBlocked);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task AppManagementViewModel_ComputesTotalAllowedAndBlockedCounts()
    {
        var apps = new[]
        {
            new ManagedAppItemDto(@"C:\Apps\A\a.exe", "App A", AppTrustTier.UserManaged, IsAllowed: true, IsRunning: false, AppSignatureStatus.ValidSigned, "Pub A", null),
            new ManagedAppItemDto(@"C:\Apps\B\b.exe", "App B", AppTrustTier.UserManaged, IsAllowed: true, IsRunning: false, AppSignatureStatus.ValidSigned, "Pub B", null),
            new ManagedAppItemDto(@"C:\Apps\C\c.exe", "App C", AppTrustTier.UserManaged, IsAllowed: false, IsRunning: false, AppSignatureStatus.Unsigned, null, null)
        };

        var snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses: [],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0");

        var ipc = new StubIpcClient(snapshot, apps);
        using var vm = new AppManagementViewModel(ipc, new LocalizationService());

        await vm.LoadAppsAsync();

        Assert.Equal(3, vm.TotalAppsCount);
        Assert.Equal(2, vm.AllowedAppsCount);
        Assert.Equal(1, vm.BlockedAppsCount);
    }

    [Fact]
    public async Task HomeViewModel_MapsTechnicalShieldNamesToLocalizedFriendlyCopy()
    {
        var snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses:
            [
                new ShieldStatus("SystemAdapterDnsEngine-v2.0", ShieldState.Active, "WFP: True", DateTimeOffset.UtcNow),
                new ShieldStatus("AppFirewallShield", ShieldState.Active, "WFP: True", DateTimeOffset.UtcNow),
                new ShieldStatus("ProcessGuardShield", ShieldState.Active, "WFP: True", DateTimeOffset.UtcNow)
            ],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0",
            TotalDnsQueries: 10,
            BlockedDnsQueries: 2);

        var ipc = new StubIpcClient(snapshot, []);
        var vm = new HomeViewModel(ipc, new LocalizationService());

        await vm.RefreshStatusCommand.ExecuteAsync(null);

        Assert.DoesNotContain("SystemAdapterDnsEngine", vm.ActiveShieldsSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AppFirewallShield", vm.ActiveShieldsSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("|", vm.ActiveShieldsSummary, StringComparison.Ordinal);
        Assert.Equal(3, vm.ShieldStatuses.Count);
        Assert.All(vm.ShieldStatuses, item =>
        {
            Assert.NotEqual(item.ShieldName, item.FriendlyName);
            Assert.NotEqual(item.Details, item.FriendlyDetails);
        });
    }

    [Fact]
    public async Task AppManagementViewModel_DisablingShowAdvancedCategories_ResetsFilterToApps()
    {
        var apps = new[]
        {
            new ManagedAppItemDto(@"C:\Apps\A\a.exe", "App A", AppTrustTier.UserManaged, IsAllowed: true, IsRunning: false, AppSignatureStatus.ValidSigned, "Pub A", null)
        };

        var snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses: [],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0");

        var ipc = new StubIpcClient(snapshot, apps);
        using var vm = new AppManagementViewModel(ipc, new LocalizationService());

        await vm.LoadAppsAsync();
        vm.ShowAdvancedCategories = true;
        vm.SelectedFilter = AppManagementViewModel.FilterSystem;
        Assert.Equal(AppManagementViewModel.FilterSystem, vm.SelectedFilter);

        vm.ShowAdvancedCategories = false;
        Assert.Equal(AppManagementViewModel.FilterApps, vm.SelectedFilter);
    }

    [Fact]
    public async Task SettingsViewModel_IsGuardianLockUnprotected_ReflectsPinAndCooldownState()
    {
        var snapshot = new ProtectionSnapshotDto(
            IsOverallProtected: true,
            DnsMode: DnsProtectionMode.FamilyEnforced,
            ActiveProvider: FamilyDnsProvider.CloudflareFamily,
            ShieldStatuses: [],
            ActivePolicy: DevicePolicyBundle.Default,
            SnapshotTimeUtc: DateTimeOffset.UtcNow,
            ServiceVersion: "1.0.0");

        var ipc = new StubIpcClient(snapshot, [])
        {
            GuardianStatus = new GuardianStatusDto(
                HasPin: false,
                CooldownMinutes: 0,
                HasPendingUnlock: false,
                UnlockAtUtc: null,
                RemainingSeconds: 0,
                IsReadyToClaim: false,
                ClockTamperDetected: false,
                LockMode: SelfControlLockMode.Off)
        };

        using var vm = new SettingsViewModel(ipc, new LocalizationService());

        await vm.LoadGuardianStatusCommand.ExecuteAsync(null);
        Assert.True(vm.IsLockOff);
        Assert.False(vm.IsLockActive);

        ipc.GuardianStatus = new GuardianStatusDto(
            HasPin: true,
            CooldownMinutes: 0,
            HasPendingUnlock: false,
            UnlockAtUtc: null,
            RemainingSeconds: 0,
            IsReadyToClaim: false,
            ClockTamperDetected: false,
            LockMode: SelfControlLockMode.KeyFile);

        await vm.LoadGuardianStatusCommand.ExecuteAsync(null);
        Assert.False(vm.IsLockOff);
        Assert.True(vm.IsLockActive);
    }

    private sealed class StubIpcClient(
        ProtectionSnapshotDto? snapshot,
        IReadOnlyList<ManagedAppItemDto> apps) : IIpcClient
    {
        public ProtectionSnapshotDto? Snapshot { get; set; } = snapshot;

        public GuardianStatusDto? GuardianStatus { get; set; }

        public int PolicyUpdateCalls { get; private set; }

        public DevicePolicyBundle? LastUpdatedPolicy { get; private set; }

        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot);

        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
            DevicePolicyBundle policy,
            ProtectionTransitionToken? token = null,
            CancellationToken cancellationToken = default)
        {
            PolicyUpdateCalls++;
            LastUpdatedPolicy = policy;
            return Task.FromResult<IReadOnlyList<ShieldResult>>([ShieldResult.Ok("Policy")]);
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
            Task.FromResult(new SetGuardianLockResultDto(true, "Ok", null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
            string? pin,
            string reason,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UnlockTokenResultDto(false, "Denied", null, null, 0));

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(string outputDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticsExportResultDto(false, null, "NotSupported"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default) =>
            GetManagedAppsAsync(forceRefresh: false, cancellationToken);

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(bool forceRefresh, CancellationToken cancellationToken = default) =>
            Task.FromResult<GetManagedAppsResponseDto?>(new GetManagedAppsResponseDto(false, apps));

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InspectAppFileResponseDto(false, null, "NotSupported"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
