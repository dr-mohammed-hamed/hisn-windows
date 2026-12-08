using System.Net.NetworkInformation;
using Hisn.Service.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.HostedServices;

public sealed class OtaUpdateBackgroundService : BackgroundService
{
    private const long CooldownMs = 15 * 60 * 1000L;
    private const long PeriodicCheckIntervalMs = 6L * 60 * 60 * 1000;
    private const int InitialSettleDelayMs = 10_000;
    private const int DebounceDelayMs = 5_000;

    private readonly SelfUpdateOrchestrator _orchestrator;
    private readonly ILogger<OtaUpdateBackgroundService> _logger;
    private readonly object _timerLock = new();

    private Timer? _debounceTimer;
    private Timer? _periodicTimer;
    private CancellationToken _stoppingToken;
    private long _lastCheckTickMs;
    private int _checkInProgress;
    private int _disposed;

    public OtaUpdateBackgroundService(
        SelfUpdateOrchestrator orchestrator,
        ILogger<OtaUpdateBackgroundService> logger)
    {
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;

        var status = await _orchestrator.GetStatusAsync(stoppingToken).ConfigureAwait(false);
        if (!status.IsCloudConfigured)
        {
            _logger.LogInformation("Cloud OTA is not configured; OtaUpdateBackgroundService is inactive.");
            return;
        }

        try
        {
            await Task.Delay(InitialSettleDelayMs, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        await TryRunUpdateCheckAsync(stoppingToken).ConfigureAwait(false);

        lock (_timerLock)
        {
            if (!stoppingToken.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
            {
                _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
                _periodicTimer = new Timer(OnPeriodicTimerElapsed, null, PeriodicCheckIntervalMs, PeriodicCheckIntervalMs);
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            }
        }

        var shutdownTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stoppingToken.Register(static state =>
        {
            if (state is TaskCompletionSource tcs)
            {
                tcs.TrySetResult();
            }
        }, shutdownTcs);

        try
        {
            await shutdownTcs.Task.ConfigureAwait(false);
        }
        finally
        {
            CleanupNetworkSubscription();
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (_stoppingToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        long now = Environment.TickCount64;
        long lastCheck = Interlocked.Read(ref _lastCheckTickMs);
        if (lastCheck != 0 && (now - lastCheck) < CooldownMs)
        {
            return;
        }

        lock (_timerLock)
        {
            if (_stoppingToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _debounceTimer?.Change(DebounceDelayMs, Timeout.Infinite);
        }
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        if (_stoppingToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        long now = Environment.TickCount64;
        long lastCheck = Interlocked.Read(ref _lastCheckTickMs);
        if (lastCheck != 0 && (now - lastCheck) < CooldownMs)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await TryRunUpdateCheckAsync(_stoppingToken).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    private void OnPeriodicTimerElapsed(object? state)
    {
        if (_stoppingToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await TryRunUpdateCheckAsync(_stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unhandled error in periodic OTA update check.");
            }
        }, CancellationToken.None);
    }

    private async Task TryRunUpdateCheckAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _checkInProgress, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Interlocked.Exchange(ref _lastCheckTickMs, Environment.TickCount64);
            await _orchestrator.CheckAndAutoApplyCloudUpdateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Service is shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background OTA update check failed.");
        }
        finally
        {
            Interlocked.Exchange(ref _checkInProgress, 0);
        }
    }

    private void CleanupNetworkSubscription()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;

        lock (_timerLock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;

            _periodicTimer?.Dispose();
            _periodicTimer = null;
        }
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            CleanupNetworkSubscription();
        }

        base.Dispose();
    }
}
