using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Services;

public sealed record UpdateApplierOptions(
    string StagingDirectory,
    string TargetDirectory,
    string BackupDirectory,
    string PreviousVersion,
    string TargetVersion);

public sealed class AtomicUpdateApplier
{
    private static readonly TimeSpan ServiceOperationTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> PreservedRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Uninstall-Hisn.ps1",
        "Uninstall-Hisn.cmd"
    };

    private readonly ISafeUpdateApplierGateway _gateway;
    private readonly ILogger<AtomicUpdateApplier> _logger;
    private readonly Func<CancellationToken, Task<bool>> _healthCheckAsync;

    public AtomicUpdateApplier(
        ISafeUpdateApplierGateway gateway,
        ILogger<AtomicUpdateApplier> logger,
        Func<CancellationToken, Task<bool>>? healthCheckAsync = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _healthCheckAsync = healthCheckAsync ?? DefaultVerifyPipeHealthAsync;
    }

    public static bool TryParseArgs(string[] args, out UpdateApplierOptions? options)
    {
        options = null;
        string? staging = null;
        string? target = null;
        string? backup = null;
        string? prevVersion = null;
        string? targetVersion = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--staging", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                staging = args[++i];
            }
            else if (string.Equals(arg, "--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                target = args[++i];
            }
            else if (string.Equals(arg, "--backup", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                backup = args[++i];
            }
            else if (string.Equals(arg, "--prev-version", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                prevVersion = args[++i];
            }
            else if (string.Equals(arg, "--target-version", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                targetVersion = args[++i];
            }
        }

        if (string.IsNullOrWhiteSpace(staging) ||
            string.IsNullOrWhiteSpace(target) ||
            string.IsNullOrWhiteSpace(backup) ||
            string.IsNullOrWhiteSpace(prevVersion) ||
            string.IsNullOrWhiteSpace(targetVersion))
        {
            return false;
        }

        options = new UpdateApplierOptions(staging, target, backup, prevVersion, targetVersion);
        return true;
    }

    public async Task<int> RunAsync(UpdateApplierOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        _logger.LogInformation(
            "Starting atomic update from {PreviousVersion} to {TargetVersion}. Staging='{Staging}', Target='{Target}', Backup='{Backup}'.",
            options.PreviousVersion,
            options.TargetVersion,
            options.StagingDirectory,
            options.TargetDirectory,
            options.BackupDirectory);

        var backupCreated = false;
        var hadUiRunning = false;

        try
        {
            if (!Directory.Exists(options.StagingDirectory))
            {
                _logger.LogError("Staging directory does not exist: '{StagingDirectory}'.", options.StagingDirectory);
                return 1;
            }

            // 1. Stop Watchdog first, then Protection Service, then terminate Hisn.UI.
            hadUiRunning = await _gateway.IsUiProcessRunningAsync(cancellationToken).ConfigureAwait(false);
            await StopServiceOrIgnoreNotInstalledAsync(IpcConstants.WatchdogServiceName, cancellationToken).ConfigureAwait(false);
            await StopServiceOrIgnoreNotInstalledAsync(IpcConstants.ProtectionServiceName, cancellationToken).ConfigureAwait(false);
            await _gateway.TerminateUiProcessesAsync(cancellationToken).ConfigureAwait(false);

            // 2. Backup existing target directory files.
            if (Directory.Exists(options.TargetDirectory))
            {
                await CopyDirectoryAsync(options.TargetDirectory, options.BackupDirectory, preserveUnlistedRootFiles: false, cancellationToken).ConfigureAwait(false);
                backupCreated = true;
                _logger.LogInformation("Backed up existing installation to '{BackupDirectory}'.", options.BackupDirectory);
            }

            // 3. Copy staged payload into target directory (preserving Uninstall-Hisn.ps1 / Uninstall-Hisn.cmd).
            await CopyDirectoryAsync(options.StagingDirectory, options.TargetDirectory, preserveUnlistedRootFiles: true, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Applied staged payload to '{TargetDirectory}'.", options.TargetDirectory);

            // 4. Start Watchdog first, then Protection Service.
            await StartServiceOrIgnoreNotInstalledAsync(IpcConstants.WatchdogServiceName, cancellationToken).ConfigureAwait(false);
            await StartServiceRequiredAsync(IpcConstants.ProtectionServiceName, cancellationToken).ConfigureAwait(false);

            // 5. Verify health via Named Pipe CommandPing.
            var healthy = await _healthCheckAsync(cancellationToken).ConfigureAwait(false);
            if (!healthy)
            {
                throw new InvalidOperationException("Updated service failed Named Pipe CommandPing health verification.");
            }

            if (hadUiRunning)
            {
                try
                {
                    await _gateway.RelaunchUiInActiveSessionAsync(options.TargetDirectory, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Updated service is healthy, but failed to relaunch UI in active session.");
                }
            }

            _logger.LogInformation("Atomic update to {TargetVersion} completed and verified healthy.", options.TargetVersion);
            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Atomic update failed. Initiating automatic rollback.");

            if (backupCreated && Directory.Exists(options.BackupDirectory))
            {
                try
                {
                    await TryRollbackAsync(options, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogCritical(rollbackEx, "Rollback failed after atomic update failure.");
                }
            }
            else
            {
                await TryRestartServicesBestEffortAsync(cancellationToken).ConfigureAwait(false);
            }

            return 1;
        }
    }

    private async Task StopServiceOrIgnoreNotInstalledAsync(string serviceName, CancellationToken cancellationToken)
    {
        var result = await _gateway.StopServiceWithWaitAsync(serviceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Success && !string.Equals(result.ErrorCode, "NotInstalled", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Failed to stop service '{serviceName}': {result.ErrorMessage}");
        }
    }

    private async Task StartServiceOrIgnoreNotInstalledAsync(string serviceName, CancellationToken cancellationToken)
    {
        var result = await _gateway.StartServiceWithWaitAsync(serviceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Success && !string.Equals(result.ErrorCode, "NotInstalled", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Failed to start service '{serviceName}': {result.ErrorMessage}");
        }
    }

    private async Task StartServiceRequiredAsync(string serviceName, CancellationToken cancellationToken)
    {
        var result = await _gateway.StartServiceWithWaitAsync(serviceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Failed to start required service '{serviceName}': {result.ErrorMessage}");
        }
    }

    private async Task TryRollbackAsync(UpdateApplierOptions options, CancellationToken cancellationToken)
    {
        _logger.LogWarning("Rolling back '{Target}' from '{Backup}'.", options.TargetDirectory, options.BackupDirectory);
        try
        {
            await _gateway.StopServiceWithWaitAsync(IpcConstants.WatchdogServiceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
            await _gateway.StopServiceWithWaitAsync(IpcConstants.ProtectionServiceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
            await _gateway.TerminateUiProcessesAsync(cancellationToken).ConfigureAwait(false);

            await CopyDirectoryAsync(options.BackupDirectory, options.TargetDirectory, preserveUnlistedRootFiles: true, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Rollback to {PreviousVersion} completed.", options.PreviousVersion);
        }
        finally
        {
            await TryRestartServicesBestEffortAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task TryRestartServicesBestEffortAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _gateway.StartServiceWithWaitAsync(IpcConstants.WatchdogServiceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort restart.
        }

        try
        {
            await _gateway.StartServiceWithWaitAsync(IpcConstants.ProtectionServiceName, ServiceOperationTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort restart.
        }
    }

    private static async Task CopyDirectoryAsync(
        string sourceDir,
        string destinationDir,
        bool preserveUnlistedRootFiles,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = Path.GetFileName(filePath);
            if (preserveUnlistedRootFiles && PreservedRootFiles.Contains(fileName) && File.Exists(Path.Combine(destinationDir, fileName)))
            {
                continue;
            }

            await CopyFileWithRetryAsync(filePath, Path.Combine(destinationDir, fileName), cancellationToken).ConfigureAwait(false);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            await CopyDirectoryAsync(subDir, Path.Combine(destinationDir, dirName), preserveUnlistedRootFiles: false, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CopyFileWithRetryAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 10;
        for (var attempt = 1; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                File.Copy(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        File.Copy(sourcePath, destinationPath, overwrite: true);
    }

    private static async Task<bool> DefaultVerifyPipeHealthAsync(CancellationToken cancellationToken)
    {
        const int maxAttempts = 6;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(IpcConstants.ConnectTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);

                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

                var envelope = IpcEnvelope.Create<object?>(IpcConstants.CommandPing, null);
                await writer.WriteLineAsync(JsonSerializer.Serialize(envelope, JsonOptions).AsMemory(), cancellationToken).ConfigureAwait(false);

                var responseLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(responseLine))
                {
                    responseLine = responseLine.TrimStart('\uFEFF');
                    var response = JsonSerializer.Deserialize<IpcResponse<bool?>>(responseLine, JsonOptions);
                    if (response is { Success: true, Data: true })
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Retry after short delay if service pipe is still initializing.
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }
}
