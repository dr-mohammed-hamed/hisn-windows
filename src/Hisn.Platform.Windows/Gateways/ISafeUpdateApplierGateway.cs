using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeUpdateApplierGateway
{
    Task<ShieldResult> LaunchDetachedUpdateApplierAsync(
        string applierExePath,
        string stagingDirectory,
        string targetInstallDirectory,
        string backupDirectory,
        string previousVersion,
        string targetVersion,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> StopServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> StartServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task TerminateUiProcessesAsync(CancellationToken cancellationToken = default);

    Task<bool> IsUiProcessRunningAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    Task RelaunchUiInActiveSessionAsync(
        string targetInstallDirectory,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
