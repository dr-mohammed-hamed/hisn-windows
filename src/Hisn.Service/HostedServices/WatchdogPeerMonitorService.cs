using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Ipc.Constants;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.HostedServices;

public sealed class WatchdogPeerMonitorService : BackgroundService
{
    private readonly ISafeServiceControlGateway _serviceControlGateway;
    private readonly IBlackBoxRecorder _recorder;
    private readonly ILogger<WatchdogPeerMonitorService> _logger;
    private int _recoverySuspended;

    public void SuspendRecoveryForAuthorizedUninstall() => Interlocked.Exchange(ref _recoverySuspended, 1);

    public void SuspendRecoveryForAuthorizedUpdate() => Interlocked.Exchange(ref _recoverySuspended, 1);

    public WatchdogPeerMonitorService(
        ISafeServiceControlGateway serviceControlGateway,
        IBlackBoxRecorder recorder,
        ILogger<WatchdogPeerMonitorService> logger)
    {
        _serviceControlGateway = serviceControlGateway ?? throw new ArgumentNullException(nameof(serviceControlGateway));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Watchdog Peer Monitor started for {WatchdogServiceName} (event-driven).", IpcConstants.WatchdogServiceName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndRecoverWatchdogAsync(stoppingToken).ConfigureAwait(false);
                await _serviceControlGateway.WaitForServiceStateChangeAsync(
                    IpcConstants.WatchdogServiceName,
                    stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Unexpected error in WatchdogPeerMonitorService loop.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    internal async Task CheckAndRecoverWatchdogAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _recoverySuspended) == 1)
        {
            return;
        }

        var outcome = await _serviceControlGateway.EnsureServiceRunningAsync(
            IpcConstants.WatchdogServiceName,
            TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        if (outcome == ServiceRecoveryOutcome.Restarted)
        {
            await _recorder.RecordTamperAttemptAsync(
                "WatchdogPeerMonitor",
                $"Detected {IpcConstants.WatchdogServiceName} stopped; watchdog service was restarted.",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Successfully restarted {WatchdogServiceName}.", IpcConstants.WatchdogServiceName);
        }
        else if (outcome == ServiceRecoveryOutcome.Failed)
        {
            _logger.LogWarning("Failed to inspect or restart {WatchdogServiceName}.", IpcConstants.WatchdogServiceName);
        }
    }
}
