using System.Collections.Specialized;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Collections;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Xunit;

namespace Hisn.Tests;

public sealed class UiPerformancePrimitivesTests
{
    [Fact]
    public void RangeObservableCollection_ReplaceAll_RaisesSingleResetEvent()
    {
        var collection = new RangeObservableCollection<string>(["old1", "old2"]);
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        collection.ReplaceAll(["a", "b", "c"]);

        Assert.Equal(["a", "b", "c"], collection);
        var singleAction = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Reset, singleAction);
    }

    [Fact]
    public async Task LoadAppsIfStaleAsync_UsesCachedDataWithinWindowAndRefreshesOnForce()
    {
        var ipc = new CountingAppIpcClient();
        using var vm = new AppManagementViewModel(ipc, new LocalizationService());

        await vm.LoadAppsIfStaleAsync();
        await vm.LoadAppsIfStaleAsync();

        Assert.Equal(1, ipc.GetManagedAppsCallCount);
        Assert.Single(vm.FilteredApps);

        await vm.RefreshAppsAsync();

        Assert.Equal(2, ipc.GetManagedAppsCallCount);
        Assert.True(ipc.LastForceRefresh);
    }

    private sealed class CountingAppIpcClient : IIpcClient
    {
        public int GetManagedAppsCallCount { get; private set; }
        public bool LastForceRefresh { get; private set; }

        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<ProtectionSnapshotDto?>(null);

        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(DevicePolicyBundle policy, ProtectionTransitionToken? token = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(string reason, ProtectionTransitionToken? transitionToken, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<GuardianStatusDto?>(null);

        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(string? newPin, int cooldownMinutes, string? currentPin, ProtectionTransitionToken? transitionToken = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new SetGuardianLockResultDto(false, "Offline", null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(string? pin, string reason, CancellationToken cancellationToken = default)
            => Task.FromResult(new UnlockTokenResultDto(false, "Offline", null, null, 0));

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(string outputDirectory, CancellationToken cancellationToken = default)
            => Task.FromResult(new DiagnosticsExportResultDto(false, null, "Offline"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default)
            => GetManagedAppsAsync(forceRefresh: false, cancellationToken);

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(bool forceRefresh, CancellationToken cancellationToken = default)
        {
            GetManagedAppsCallCount++;
            LastForceRefresh = forceRefresh;
            return Task.FromResult<GetManagedAppsResponseDto?>(new GetManagedAppsResponseDto(
                false,
                [
                    new ManagedAppItemDto(
                        @"C:\Apps\Demo\demo.exe",
                        "Demo App",
                        AppTrustTier.UserManaged,
                        IsAllowed: true,
                        IsRunning: false,
                        SignatureStatus: AppSignatureStatus.ValidSigned,
                        PublisherName: "Demo Publisher",
                        WarningReasonKey: null)
                ]));
        }

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(string filePath, CancellationToken cancellationToken = default)
            => Task.FromResult(new InspectAppFileResponseDto(false, null, "Offline"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
