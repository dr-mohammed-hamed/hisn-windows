using Hisn.Core.Models;
using Hisn.Ipc.Constants;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests.Service;

public sealed class AtomicUpdateApplierTests : IDisposable
{
    private readonly string _tempRoot;

    public AtomicUpdateApplierTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"hisn-applier-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_WhenRelaunchUiThrows_ReturnsZeroAndDoesNotRollback()
    {
        var stagingDir = Path.Combine(_tempRoot, "staging");
        var targetDir = Path.Combine(_tempRoot, "target");
        var backupDir = Path.Combine(_tempRoot, "backup");

        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(targetDir);

        await File.WriteAllTextAsync(Path.Combine(targetDir, "Hisn.Service.dll"), "v1.0.0");
        await File.WriteAllTextAsync(Path.Combine(stagingDir, "Hisn.Service.dll"), "v1.0.1");

        var gateway = new ThrowingUiRelaunchGateway();
        var applier = new AtomicUpdateApplier(
            gateway,
            NullLogger<AtomicUpdateApplier>.Instance,
            healthCheckAsync: _ => Task.FromResult(true));

        var options = new UpdateApplierOptions(
            StagingDirectory: stagingDir,
            TargetDirectory: targetDir,
            BackupDirectory: backupDir,
            PreviousVersion: "1.0.0",
            TargetVersion: "1.0.1");

        var exitCode = await applier.RunAsync(options);

        Assert.Equal(0, exitCode);
        Assert.Equal(1, gateway.RelaunchAttempts);
        Assert.Equal("v1.0.1", await File.ReadAllTextAsync(Path.Combine(targetDir, "Hisn.Service.dll")));
        Assert.Equal(
            [IpcConstants.WatchdogServiceName, IpcConstants.ProtectionServiceName],
            gateway.StoppedServices);
        Assert.Equal(
            [IpcConstants.WatchdogServiceName, IpcConstants.ProtectionServiceName],
            gateway.StartedServices);
    }

    private sealed class ThrowingUiRelaunchGateway : ISafeUpdateApplierGateway
    {
        public List<string> StoppedServices { get; } = [];
        public List<string> StartedServices { get; } = [];
        public int RelaunchAttempts { get; private set; }

        public Task<ShieldResult> LaunchDetachedUpdateApplierAsync(
            string applierExePath,
            string stagingDirectory,
            string targetInstallDirectory,
            string backupDirectory,
            string previousVersion,
            string targetVersion,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ShieldResult.Ok("UpdateApplier"));

        public Task<ShieldResult> StopServiceWithWaitAsync(
            string serviceName,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            StoppedServices.Add(serviceName);
            return Task.FromResult(ShieldResult.Ok(serviceName));
        }

        public Task<ShieldResult> StartServiceWithWaitAsync(
            string serviceName,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            StartedServices.Add(serviceName);
            return Task.FromResult(ShieldResult.Ok(serviceName));
        }

        public Task TerminateUiProcessesAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsUiProcessRunningAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task RelaunchUiInActiveSessionAsync(
            string targetInstallDirectory,
            CancellationToken cancellationToken = default)
        {
            RelaunchAttempts++;
            throw new InvalidOperationException("Simulated UI relaunch failure in non-interactive session.");
        }
    }
}
