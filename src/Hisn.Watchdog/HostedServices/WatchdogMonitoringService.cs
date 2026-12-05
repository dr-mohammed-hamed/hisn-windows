using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Watchdog.HostedServices;

public sealed class WatchdogMonitoringService : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan RestartCooldown = TimeSpan.FromSeconds(30);

    private readonly ISafeServiceControlGateway _serviceControlGateway;
    private readonly ILogger<WatchdogMonitoringService> _logger;
    private int _consecutiveFailures;
    private long _lastRestartAttemptTicks;

    public WatchdogMonitoringService(
        ISafeServiceControlGateway serviceControlGateway,
        ILogger<WatchdogMonitoringService> logger)
    {
        _serviceControlGateway = serviceControlGateway ?? throw new ArgumentNullException(nameof(serviceControlGateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Hisn Watchdog active. Monitoring {ServiceName} health...", IpcConstants.ProtectionServiceName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var isHealthy = await PingProtectionServiceAsync(stoppingToken, logger: _logger).ConfigureAwait(false);
                if (isHealthy)
                {
                    if (_consecutiveFailures > 0)
                    {
                        _logger.LogInformation("{ServiceName} health restored after {Failures} failed ping(s).", IpcConstants.ProtectionServiceName, _consecutiveFailures);
                    }

                    _consecutiveFailures = 0;
                }
                else
                {
                    _consecutiveFailures++;
                    _logger.LogWarning(
                        "Watchdog ping failed for {ServiceName} (consecutive failures: {Failures}).",
                        IpcConstants.ProtectionServiceName,
                        _consecutiveFailures);

                    if (_consecutiveFailures >= 2)
                    {
                        await TryRecoverProtectionServiceAsync(stoppingToken).ConfigureAwait(false);
                    }
                }

                // Event-driven SCM wait raced against 15-second heartbeat interval
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var scmTask = _serviceControlGateway.WaitForServiceStateChangeAsync(IpcConstants.ProtectionServiceName, waitCts.Token);
                var heartbeatTask = Task.Delay(TimeSpan.FromSeconds(15), waitCts.Token);
                var completed = await Task.WhenAny(scmTask, heartbeatTask).ConfigureAwait(false);
                await waitCts.CancelAsync().ConfigureAwait(false);

                try
                {
                    await scmTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (waitCts.IsCancellationRequested)
                {
                    // Expected when heartbeatTask won the race or service is stopping
                }

                // If SCM signaled a stop/delete event directly, recover immediately on this iteration
                if (completed == scmTask && scmTask.IsCompletedSuccessfully && !stoppingToken.IsCancellationRequested)
                {
                    await TryRecoverProtectionServiceAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in watchdog health check loop.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task TryRecoverProtectionServiceAsync(CancellationToken cancellationToken)
    {
        var nowTicks = Environment.TickCount64;
        if (_lastRestartAttemptTicks != 0 &&
            nowTicks - _lastRestartAttemptTicks < (long)RestartCooldown.TotalMilliseconds)
        {
            return;
        }

        _lastRestartAttemptTicks = nowTicks;

        var outcome = await _serviceControlGateway.EnsureServiceRunningAsync(
            IpcConstants.ProtectionServiceName,
            TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        switch (outcome)
        {
            case ServiceRecoveryOutcome.Restarted:
                _logger.LogWarning("Successfully restarted {ServiceName} via service control gateway.", IpcConstants.ProtectionServiceName);
                break;
            case ServiceRecoveryOutcome.NotInstalled:
                _logger.LogDebug("{ServiceName} is not installed in SCM (expected in local dev mode).", IpcConstants.ProtectionServiceName);
                break;
            case ServiceRecoveryOutcome.Failed:
                _logger.LogError("Failed to recover {ServiceName} via service control gateway.", IpcConstants.ProtectionServiceName);
                break;
            default:
                _logger.LogInformation("{ServiceName} SCM recovery outcome: {Outcome}.", IpcConstants.ProtectionServiceName, outcome);
                break;
        }
    }

    internal static async Task<bool> PingProtectionServiceAsync(
        CancellationToken cancellationToken,
        string pipeName = IpcConstants.PipeName,
        ILogger? logger = null)
    {
        try
        {
            await using var pipeClient = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(IpcConstants.ConnectTimeoutMilliseconds);

            await pipeClient.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);

            using var reader = new StreamReader(pipeClient, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            await using var writer = new StreamWriter(pipeClient, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

            var envelope = IpcEnvelope.Create(IpcConstants.CommandPing, new PingRequest());
            var json = JsonSerializer.Serialize(envelope, JsonOptions);
            await writer.WriteLineAsync(json.AsMemory(), timeoutCts.Token).ConfigureAwait(false);

            var responseLine = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return false;
            }

            responseLine = responseLine.TrimStart('\uFEFF');
            var response = JsonSerializer.Deserialize<IpcResponse<bool?>>(responseLine, JsonOptions);
            return response is { Success: true, Data: true };
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Watchdog pipe ping failed for pipe '{PipeName}'.", pipeName);
            return false;
        }
    }
}
