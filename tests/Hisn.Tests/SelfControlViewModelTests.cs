using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Xunit;

namespace Hisn.Tests;

public sealed class SelfControlViewModelTests
{
    [Fact]
    public async Task SavePolicyCommand_WrapsTechnicalErrorInLtrIsolates_WithoutBareLeadingDot()
    {
        const string technicalError = "WFP: WFP operation FwpmFilterCreateEnumHandle0 failed with error 0x80320004.";
        var ipcClient = new FakeIpcClient(
            [ShieldResult.Fail("DnsProtection", technicalError)]);
        var localizationService = new LocalizationService();
        var viewModel = new SelfControlViewModel(ipcClient, localizationService);

        await viewModel.LoadPolicyCommand.ExecuteAsync(null);
        await viewModel.SavePolicyCommand.ExecuteAsync(null);

        var expectedIsolated = $"\u2066{technicalError}\u2069";
        Assert.Contains(expectedIsolated, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.StatusMessage.StartsWith('.'));
        Assert.False(viewModel.StatusMessage.EndsWith('.'));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SavePolicyCommand_FallsBackToPolicySaveFailed_WhenErrorMessageIsEmptyOrWhitespace(string? errorMessage)
    {
        var ipcClient = new FakeIpcClient(
            [new ShieldResult(Success: false, ShieldName: "DnsProtection", ErrorMessage: errorMessage)]);
        var localizationService = new LocalizationService();
        var viewModel = new SelfControlViewModel(ipcClient, localizationService);

        await viewModel.LoadPolicyCommand.ExecuteAsync(null);
        await viewModel.SavePolicyCommand.ExecuteAsync(null);

        Assert.Equal(localizationService.GetString("PolicySaveFailed"), viewModel.StatusMessage);
    }

    private sealed class FakeIpcClient(IReadOnlyList<ShieldResult> updateResults) : IIpcClient
    {
        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ProtectionSnapshotDto?>(new ProtectionSnapshotDto(
                IsOverallProtected: true,
                DnsMode: DnsProtectionMode.FamilyEnforced,
                ActiveProvider: FamilyDnsProvider.CloudflareFamily,
                ShieldStatuses: [],
                ActivePolicy: DevicePolicyBundle.Default,
                SnapshotTimeUtc: DateTimeOffset.UtcNow,
                ServiceVersion: "1.0.0"));

        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
            DevicePolicyBundle policy,
            ProtectionTransitionToken? token = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(updateResults);

        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(
            string reason,
            ProtectionTransitionToken? transitionToken,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<GuardianStatusDto?>(null);

        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(
            string? newPin,
            int cooldownMinutes,
            string? currentPin,
            ProtectionTransitionToken? transitionToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SetGuardianLockResultDto(Success: true, Status: "Ok", ErrorMessage: null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
            string? pin,
            string reason,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UnlockTokenResultDto(Success: false, Status: "Denied", ErrorMessage: null, Token: null, RemainingSeconds: 0));

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(
            string outputDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticsExportResultDto(false, null, "Not implemented"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<GetManagedAppsResponseDto?>(null);

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(
            string filePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new InspectAppFileResponseDto(false, null, "Not implemented"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
