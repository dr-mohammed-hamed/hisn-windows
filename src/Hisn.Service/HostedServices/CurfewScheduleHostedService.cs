using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Service.Dns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisn.Service.HostedServices;

public sealed class CurfewScheduleHostedService : BackgroundService
{
    private readonly ProtectionEngine _protectionEngine;
    private readonly LocalDnsProxyServer _localDnsProxy;
    private readonly ITrustedTimeProvider _trustedTimeProvider;
    private readonly IBlackBoxRecorder? _recorder;
    private readonly ILogger<CurfewScheduleHostedService> _logger;
    private readonly TimeSpan _evaluationInterval;
    private readonly TimeZoneInfo _localTimeZone;

    [ActivatorUtilitiesConstructor]
    public CurfewScheduleHostedService(
        ProtectionEngine protectionEngine,
        LocalDnsProxyServer localDnsProxy,
        ITrustedTimeProvider trustedTimeProvider,
        IBlackBoxRecorder? recorder = null,
        ILogger<CurfewScheduleHostedService>? logger = null)
        : this(
            protectionEngine,
            localDnsProxy,
            trustedTimeProvider,
            recorder,
            logger,
            evaluationInterval: TimeSpan.FromSeconds(30),
            localTimeZone: TimeZoneInfo.Local)
    {
    }

    internal CurfewScheduleHostedService(
        ProtectionEngine protectionEngine,
        LocalDnsProxyServer localDnsProxy,
        ITrustedTimeProvider trustedTimeProvider,
        IBlackBoxRecorder? recorder,
        ILogger<CurfewScheduleHostedService>? logger,
        TimeSpan evaluationInterval,
        TimeZoneInfo localTimeZone)
    {
        _protectionEngine = protectionEngine ?? throw new ArgumentNullException(nameof(protectionEngine));
        _localDnsProxy = localDnsProxy ?? throw new ArgumentNullException(nameof(localDnsProxy));
        _trustedTimeProvider = trustedTimeProvider ?? throw new ArgumentNullException(nameof(trustedTimeProvider));
        _recorder = recorder;
        _logger = logger ?? NullLogger<CurfewScheduleHostedService>.Instance;
        _evaluationInterval = evaluationInterval > TimeSpan.Zero ? evaluationInterval : TimeSpan.FromSeconds(30);
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
    }

    public static bool IsWithinCurfewWindow(TimeSpan now, TimeSpan start, TimeSpan end)
    {
        if (start == end)
        {
            return false;
        }

        if (start < end)
        {
            return now >= start && now < end;
        }

        // Overnight window (e.g., 22:00 -> 06:00)
        return now >= start || now < end;
    }

    public async Task EvaluateOnceAsync(CancellationToken cancellationToken = default)
    {
        var policy = _protectionEngine.CurrentPolicy;
        var curfew = policy.CurfewConfig ?? CurfewConfig.Default;

        if (policy.DnsProtectionMode == DnsProtectionMode.Off || !curfew.Enabled)
        {
            if (_localDnsProxy.IsCurfewActive)
            {
                _localDnsProxy.SetCurfewActive(false);
                if (_recorder is not null)
                {
                    await _recorder.RecordEventAsync(
                        DiagnosticSeverity.Info,
                        "CurfewSchedule",
                        "Curfew enforcement deactivated.",
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            return;
        }

        var utcNow = await _trustedTimeProvider.GetCurrentTimeUtcAsync(cancellationToken).ConfigureAwait(false);
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(utcNow.UtcDateTime, _localTimeZone).TimeOfDay;
        var shouldEnforce = IsWithinCurfewWindow(localTime, curfew.StartTime, curfew.EndTime);

        if (shouldEnforce != _localDnsProxy.IsCurfewActive)
        {
            _localDnsProxy.SetCurfewActive(shouldEnforce);
            if (_recorder is not null)
            {
                await _recorder.RecordEventAsync(
                    DiagnosticSeverity.Info,
                    "CurfewSchedule",
                    shouldEnforce
                        ? $"Curfew window active ({curfew.StartTime:hh\\:mm} - {curfew.EndTime:hh\\:mm}); non-lifeline DNS traffic sinkholed."
                        : "Curfew window ended; normal filtering resumed.",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wakeSignalLock = new object();
        CancellationTokenSource? delayCts = null;

        void OnPolicyChanged(object? sender, DevicePolicyBundle _)
        {
            lock (wakeSignalLock)
            {
                try
                {
                    delayCts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        _protectionEngine.PolicyChanged += OnPolicyChanged;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await EvaluateOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Curfew schedule evaluation encountered an error.");
                }

                CancellationTokenSource currentDelayCts;
                lock (wakeSignalLock)
                {
                    currentDelayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    delayCts = currentDelayCts;
                }

                try
                {
                    await Task.Delay(_evaluationInterval, currentDelayCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // Woken early by PolicyChanged
                }
                finally
                {
                    lock (wakeSignalLock)
                    {
                        if (ReferenceEquals(delayCts, currentDelayCts))
                        {
                            delayCts = null;
                        }
                    }

                    currentDelayCts.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Service stopping
        }
        finally
        {
            _protectionEngine.PolicyChanged -= OnPolicyChanged;
            _localDnsProxy.SetCurfewActive(false);
        }
    }
}
