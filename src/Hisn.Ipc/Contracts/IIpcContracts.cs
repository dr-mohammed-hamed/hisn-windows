using Hisn.Core.Models;
using Hisn.Ipc.Dtos;

namespace Hisn.Ipc.Contracts;

public interface IIpcClient : IAsyncDisposable
{
    Task<bool> PingServiceAsync(CancellationToken cancellationToken = default);

    Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
        DevicePolicyBundle policy,
        ProtectionTransitionToken? token = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(
        string reason,
        ProtectionTransitionToken? transitionToken,
        CancellationToken cancellationToken = default);

    Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default);

    Task<SetGuardianLockResultDto> SetGuardianLockAsync(
        string? newPin,
        int cooldownMinutes,
        string? currentPin,
        ProtectionTransitionToken? transitionToken = null,
        CancellationToken cancellationToken = default);

    Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
        string? pin,
        string reason,
        CancellationToken cancellationToken = default);

    Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(
        string outputDirectory,
        CancellationToken cancellationToken = default);

    Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default);

    Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default) =>
        GetManagedAppsAsync(cancellationToken);

    Task<InspectAppFileResponseDto> InspectAppFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<GetAppIconResponseDto?> GetAppIconAsync(
        string normalizedPath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<GetAppIconResponseDto?>(null);

    Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default);

    Task<UninstallStatusDto?> RequestUninstallAsync(
        string reason,
        CancellationToken cancellationToken = default);

    Task<UninstallStatusDto?> RequestUninstallAsync(
        string reason,
        string? pin,
        CancellationToken cancellationToken = default) =>
        RequestUninstallAsync(reason, cancellationToken);

    Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default);

    Task<UpdateStatusDto?> GetUpdateStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<UpdateStatusDto?>(null);

    Task<UpdateStatusDto?> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<UpdateStatusDto?>(null);

    Task<UpdateActionResultDto?> ApplyLocalUpdateAsync(
        string packagePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<UpdateActionResultDto?>(null);

    Task<UpdateActionResultDto?> DownloadAndApplyUpdateAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<UpdateActionResultDto?>(null);
}

public interface IIpcServer : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
