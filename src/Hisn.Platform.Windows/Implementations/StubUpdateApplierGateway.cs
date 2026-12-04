using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed record StubApplierLaunchRecord(
    string ApplierExePath,
    string StagingDirectory,
    string TargetInstallDirectory,
    string BackupDirectory,
    string PreviousVersion,
    string TargetVersion);

public sealed class StubUpdateApplierGateway : ISafeUpdateApplierGateway
{
    public List<StubApplierLaunchRecord> LaunchedAppliers { get; } = [];
    public List<string> StoppedServices { get; } = [];
    public List<string> StartedServices { get; } = [];
    public int TerminateUiCount { get; private set; }
    public bool UiProcessRunning { get; set; }
    public List<string> RelaunchedUiDirectories { get; } = [];
    public ShieldResult? NextLaunchResult { get; set; }

    public Task<ShieldResult> LaunchDetachedUpdateApplierAsync(
        string applierExePath,
        string stagingDirectory,
        string targetInstallDirectory,
        string backupDirectory,
        string previousVersion,
        string targetVersion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LaunchedAppliers.Add(new StubApplierLaunchRecord(
            applierExePath,
            stagingDirectory,
            targetInstallDirectory,
            backupDirectory,
            previousVersion,
            targetVersion));

        return Task.FromResult(NextLaunchResult ?? ShieldResult.Ok("UpdateApplier"));
    }

    public Task<ShieldResult> StopServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StoppedServices.Add(serviceName);
        return Task.FromResult(ShieldResult.Ok(serviceName));
    }

    public Task<ShieldResult> StartServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StartedServices.Add(serviceName);
        return Task.FromResult(ShieldResult.Ok(serviceName));
    }

    public Task TerminateUiProcessesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TerminateUiCount++;
        return Task.CompletedTask;
    }

    public Task<bool> IsUiProcessRunningAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(UiProcessRunning);
    }

    public Task RelaunchUiInActiveSessionAsync(
        string targetInstallDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RelaunchedUiDirectories.Add(targetInstallDirectory);
        return Task.CompletedTask;
    }
}
