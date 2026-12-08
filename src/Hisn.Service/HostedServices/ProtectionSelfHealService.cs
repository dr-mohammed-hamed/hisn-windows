using System.Threading.Channels;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Ipc.Constants;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.Dns;
using Hisn.Service.Shields;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.HostedServices;

public sealed class ProtectionSelfHealService : BackgroundService
{
    private const long ProcessGuardMinIntervalMs = 500;

    private readonly ProtectionEngine _protectionEngine;
    private readonly ISafeNetworkGateway _networkGateway;
    private readonly ISafeWfpGateway _wfpGateway;
    private readonly ISafeBrowserPolicyGateway _browserPolicyGateway;
    private readonly IPlatformTamperMonitor _tamperMonitor;
    private readonly IProtectionTransitionGuard _transitionGuard;
    private readonly IBlackBoxRecorder _recorder;
    private readonly LocalDnsProxyServer? _localDnsProxy;
    private readonly ProcessGuardShield? _processGuardShield;
    private readonly AppFirewallShield? _appFirewallShield;
    private readonly ISafeSystemAclGateway? _aclGateway;
    private readonly ISafeLockStateAnchorGateway? _anchorGateway;
    private readonly SqliteConnectionFactory? _connectionFactory;
    private readonly ISafeCaptivePortalDetector? _captivePortalDetector;
    private readonly TimeSpan _captivePortalMaxWindow;
    private readonly TimeSpan _captivePortalCooldown;
    private readonly TimeSpan _captivePortalPollInterval;
    private readonly ILogger<ProtectionSelfHealService> _logger;

    private readonly Channel<HealTrigger> _triggerChannel = Channel.CreateBounded<HealTrigger>(
        new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    private int _pendingTriggers;
    private int _postTransitionScheduled;
    private long _lastProcessGuardRunTick64 = -1;
    private int _captivePortalWindowActive;
    private long _lastCaptivePortalEndTick64 = -1;
    private volatile bool _aclSelfHealSuspended;
    private CancellationToken _stoppingToken = CancellationToken.None;
    private CancellationTokenSource? _aclHealCts;

    public ProtectionSelfHealService(
        ProtectionEngine protectionEngine,
        ISafeNetworkGateway networkGateway,
        ISafeWfpGateway wfpGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway,
        IPlatformTamperMonitor tamperMonitor,
        IProtectionTransitionGuard transitionGuard,
        IBlackBoxRecorder recorder,
        ILogger<ProtectionSelfHealService> logger)
        : this(
            protectionEngine,
            networkGateway,
            wfpGateway,
            browserPolicyGateway,
            tamperMonitor,
            transitionGuard,
            recorder,
            localDnsProxy: null,
            processGuardShield: null,
            logger: logger,
            appFirewallShield: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public ProtectionSelfHealService(
        ProtectionEngine protectionEngine,
        ISafeNetworkGateway networkGateway,
        ISafeWfpGateway wfpGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway,
        IPlatformTamperMonitor tamperMonitor,
        IProtectionTransitionGuard transitionGuard,
        IBlackBoxRecorder recorder,
        LocalDnsProxyServer? localDnsProxy,
        ProcessGuardShield? processGuardShield,
        ILogger<ProtectionSelfHealService> logger,
        AppFirewallShield? appFirewallShield = null,
        ISafeSystemAclGateway? aclGateway = null,
        ISafeLockStateAnchorGateway? anchorGateway = null,
        SqliteConnectionFactory? connectionFactory = null,
        ISafeCaptivePortalDetector? captivePortalDetector = null,
        TimeSpan? captivePortalMaxWindow = null,
        TimeSpan? captivePortalCooldown = null,
        TimeSpan? captivePortalPollInterval = null)
    {
        _protectionEngine = protectionEngine ?? throw new ArgumentNullException(nameof(protectionEngine));
        _networkGateway = networkGateway ?? throw new ArgumentNullException(nameof(networkGateway));
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _browserPolicyGateway = browserPolicyGateway ?? throw new ArgumentNullException(nameof(browserPolicyGateway));
        _tamperMonitor = tamperMonitor ?? throw new ArgumentNullException(nameof(tamperMonitor));
        _transitionGuard = transitionGuard ?? throw new ArgumentNullException(nameof(transitionGuard));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _localDnsProxy = localDnsProxy;
        _processGuardShield = processGuardShield;
        _appFirewallShield = appFirewallShield;
        _aclGateway = aclGateway;
        _anchorGateway = anchorGateway;
        _connectionFactory = connectionFactory;
        _captivePortalDetector = captivePortalDetector;
        _captivePortalMaxWindow = captivePortalMaxWindow ?? TimeSpan.FromMinutes(5);
        _captivePortalCooldown = captivePortalCooldown ?? TimeSpan.FromMinutes(10);
        _captivePortalPollInterval = captivePortalPollInterval ?? TimeSpan.FromSeconds(15);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsCaptivePortalRelaxationActive => Volatile.Read(ref _captivePortalWindowActive) != 0;

    public void SuspendAclSelfHealForAuthorizedUninstall()
    {
        _aclSelfHealSuspended = true;
        try
        {
            _aclHealCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed during shutdown
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        using var subscription = _tamperMonitor.Subscribe(EnqueueTrigger);

        // Initial event-driven reconciliation once orchestrator has started
        EnqueueTrigger(HealTrigger.All);

        var channelTask = RunTriggerChannelLoopAsync(stoppingToken);
        var aclTask = RunPeriodicAclSelfHealAsync(stoppingToken);

        try
        {
            await Task.WhenAll(channelTask, aclTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Protection self-heal service stopping.");
        }
    }

    private async Task RunTriggerChannelLoopAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _triggerChannel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            var trigger = (HealTrigger)Interlocked.Exchange(ref _pendingTriggers, (int)HealTrigger.None);
            if (trigger != HealTrigger.None)
            {
                await RunHealAsync(trigger, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RunPeriodicAclSelfHealAsync(CancellationToken stoppingToken)
    {
        if (Environment.UserInteractive || _aclGateway is null)
        {
            return;
        }

        using var aclCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _aclHealCts = aclCts;
        var aclToken = aclCts.Token;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            while (await timer.WaitForNextTickAsync(aclToken).ConfigureAwait(false))
            {
                if (_aclSelfHealSuspended || _transitionGuard.IsTransitionActive)
                {
                    continue;
                }

                try
                {
                    string[] hardenedServices = [IpcConstants.ProtectionServiceName, IpcConstants.WatchdogServiceName];
                    var safeBootOk = await _aclGateway.AreSafeBootServicesRegisteredAsync(hardenedServices, aclToken).ConfigureAwait(false);
                    if (!safeBootOk && !_aclSelfHealSuspended)
                    {
                        await _aclGateway.RegisterSafeBootServicesAsync(hardenedServices, aclToken).ConfigureAwait(false);
                        await _recorder.RecordTamperAttemptAsync(
                            "ProtectionSelfHeal",
                            "SafeBoot service registration was removed; re-registered hardened services.",
                            cancellationToken: aclToken).ConfigureAwait(false);
                    }

                    if (_aclSelfHealSuspended)
                    {
                        continue;
                    }

                    var dbPath = _connectionFactory?.DatabasePath ?? SqliteConnectionFactory.GetDefaultDatabasePath();
                    var dataDir = Path.GetDirectoryName(dbPath);
                    if (!string.IsNullOrWhiteSpace(dataDir))
                    {
                        await _aclGateway.LockDirectoryPermissionsAsync(dataDir, aclToken).ConfigureAwait(false);
                    }

                    foreach (var svc in hardenedServices)
                    {
                        if (_aclSelfHealSuspended)
                        {
                            break;
                        }

                        await _aclGateway.LockServiceSecurityDescriptorAsync(svc, aclToken).ConfigureAwait(false);
                    }

                    if (_anchorGateway is not null && !_aclSelfHealSuspended)
                    {
                        await _anchorGateway.EnforceAnchorAclAsync(aclToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (aclToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Periodic ACL self-heal check encountered an error.");
                }
            }
        }
        catch (OperationCanceledException) when (aclToken.IsCancellationRequested)
        {
            // Periodic ACL self-heal cancelled by shutdown or authorized uninstall
        }
        finally
        {
            _aclHealCts = null;
        }
    }

    public async Task RunHealAsync(HealTrigger trigger, CancellationToken cancellationToken = default)
    {
        if (trigger == HealTrigger.None)
        {
            return;
        }

        if (_transitionGuard.IsTransitionActive)
        {
            // Coalesce into a single one-shot post-settle verification so triggers during transitions are not dropped.
            MergePendingTrigger(trigger);
            SchedulePostTransitionVerification();
            return;
        }

        try
        {
            await _protectionEngine.ExecuteUnderPolicyLockAsync(async (policy, ct) =>
            {
                if (_transitionGuard.IsTransitionActive)
                {
                    return;
                }

                DnsEndpointConfig? endpoint = null;
                var isFamilyDnsActive = policy.DnsProtectionMode == DnsProtectionMode.FamilyEnforced
                    && DnsEndpointConfig.TryResolve(policy.FamilyDnsProvider, out endpoint);

                // 1. Browser Registry Policy Tamper
                if (trigger.HasFlag(HealTrigger.BrowserPolicies)
                    && policy.EffectiveBrowserShield.AutoHealRegistryTampering
                    && policy.DnsProtectionMode != DnsProtectionMode.Off)
                {
                    var browserOk = await _browserPolicyGateway.ArePoliciesEnforcedAsync(
                        policy.BrowserIncognitoBlocked,
                        policy.SafeSearchEnforced,
                        policy.YouTubeRestrictedLevel,
                        policy.EffectiveBrowserShield,
                        ct).ConfigureAwait(false);

                    if (!browserOk)
                    {
                        var applyResult = await _browserPolicyGateway.ApplyEnterpriseBrowserPoliciesAsync(
                            policy.BrowserIncognitoBlocked,
                            policy.SafeSearchEnforced,
                            policy.YouTubeRestrictedLevel,
                            policy.EffectiveBrowserShield,
                            ct).ConfigureAwait(false);

                        if (!applyResult.Success)
                        {
                            _logger.LogWarning("Failed to restore browser policies: {Error}", applyResult.ErrorMessage);
                            await _recorder.RecordTamperAttemptAsync(
                                "ProtectionSelfHeal",
                                $"Detected tampering with browser enterprise policies; automatic restore failed: {applyResult.ErrorMessage}",
                                cancellationToken: ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await _recorder.RecordTamperAttemptAsync(
                                "ProtectionSelfHeal",
                                "Detected tampering with browser enterprise policies; policies were automatically restored.",
                                cancellationToken: ct).ConfigureAwait(false);
                        }
                    }
                }

                // 2. WFP Filter Tamper
                if (trigger.HasFlag(HealTrigger.WfpFilters))
                {
                    if (isFamilyDnsActive && endpoint is not null && Volatile.Read(ref _captivePortalWindowActive) == 0)
                    {
                        IReadOnlyList<string> allowedDohIps = (_localDnsProxy is { IsRunning: true } && policy.EffectiveLocalDns.UseUpstreamDoh)
                            || !policy.EffectiveBrowserShield.EnforceDohDisabled
                            ? [.. endpoint.Ipv4Addresses, .. endpoint.Ipv6Addresses]
                            : [];

                        var wfpOk = await _wfpGateway.VerifyPolicyFiltersAsync(
                            endpoint.Ipv4Addresses,
                            endpoint.Ipv6Addresses,
                            allowedDohIps,
                            policy.EffectiveNetworkShield,
                            ct).ConfigureAwait(false);

                        if (!wfpOk)
                        {
                            var wfpResult = await _wfpGateway.RegisterFamilyDnsFiltersAsync(
                                endpoint.Ipv4Addresses,
                                endpoint.Ipv6Addresses,
                                allowedDohIps,
                                policy.EffectiveNetworkShield,
                                ct).ConfigureAwait(false);

                            if (!wfpResult.Success)
                            {
                                _logger.LogWarning("Failed to restore WFP filters: {Error}", wfpResult.ErrorMessage);
                                await _recorder.RecordTamperAttemptAsync(
                                    "ProtectionSelfHeal",
                                    $"Detected modification or removal of WFP filters; automatic restore failed: {wfpResult.ErrorMessage}",
                                    cancellationToken: ct).ConfigureAwait(false);
                            }
                            else
                            {
                                await _recorder.RecordTamperAttemptAsync(
                                    "ProtectionSelfHeal",
                                    "Detected modification or removal of WFP filters; filters were automatically restored.",
                                    cancellationToken: ct).ConfigureAwait(false);
                            }
                        }
                    }

                    if (_appFirewallShield is not null)
                    {
                        await _appFirewallShield.VerifyAndHealAsync(policy, ct).ConfigureAwait(false);
                    }
                }

                // 3. Network Adapter DNS Drift & Captive Portal Detection
                if (isFamilyDnsActive
                    && endpoint is not null
                    && trigger.HasFlag(HealTrigger.NetworkAdapters)
                    && policy.EffectiveNetworkShield.AutoHealNetworkChanges)
                {
                    if (Volatile.Read(ref _captivePortalWindowActive) != 0)
                    {
                        _logger.LogDebug("Skipping adapter DNS re-lock while bounded captive portal window is active.");
                    }
                    else if (await TryStartCaptivePortalRelaxationAsync(ct).ConfigureAwait(false))
                    {
                        // Bounded captive portal relaxation window opened; recovery monitor will restore protection.
                    }
                    else
                    {
                        IReadOnlyList<string> expectedAdapterIpv4 = _localDnsProxy is { IsRunning: true } && policy.EffectiveLocalDns.Enabled
                            ? ["127.0.0.1"]
                            : endpoint.Ipv4Addresses;

                        IReadOnlyList<string> expectedAdapterIpv6 = _localDnsProxy is { IsRunning: true } && policy.EffectiveLocalDns.Enabled
                            ? (_localDnsProxy.IsIpv6Bound ? ["::1"] : endpoint.Ipv6Addresses)
                            : endpoint.Ipv6Addresses;

                        var dnsLocked = await _networkGateway.IsLockedToExpectedDnsAsync(
                            expectedAdapterIpv4,
                            expectedAdapterIpv6,
                            ct).ConfigureAwait(false);

                        if (!dnsLocked)
                        {
                            var netResult = await _networkGateway.SetAdapterDnsServersAsync(
                                expectedAdapterIpv4,
                                expectedAdapterIpv6,
                                ct).ConfigureAwait(false);

                            if (!netResult.Success)
                            {
                                _logger.LogWarning("Failed to restore adapter DNS: {Error}", netResult.ErrorMessage);
                                await _recorder.RecordEventAsync(
                                    DiagnosticSeverity.Warning,
                                    "ProtectionSelfHeal",
                                    $"Detected adapter DNS drift; re-apply failed: {netResult.ErrorMessage}",
                                    cancellationToken: ct).ConfigureAwait(false);
                            }
                            else
                            {
                                await _recorder.RecordEventAsync(
                                    DiagnosticSeverity.Info,
                                    "ProtectionSelfHeal",
                                    "Re-applied Family DNS following network adapter or DNS change event.",
                                    cancellationToken: ct).ConfigureAwait(false);
                            }
                        }
                    }
                }

                // 4. Process Bypass Guard & AppFirewall Signature Pinning Check
                if (trigger.HasFlag(HealTrigger.ProcessGuard))
                {
                    if (_processGuardShield is not null
                        && policy.EffectiveProcessGuard.Enabled
                        && policy.DnsProtectionMode != DnsProtectionMode.Off)
                    {
                        var nowTick64 = Environment.TickCount64;
                        var lastTick64 = Volatile.Read(ref _lastProcessGuardRunTick64);
                        if (lastTick64 < 0 || nowTick64 - lastTick64 >= ProcessGuardMinIntervalMs)
                        {
                            await _processGuardShield.EnforceOnceAsync(policy, ct).ConfigureAwait(false);
                            Volatile.Write(ref _lastProcessGuardRunTick64, Environment.TickCount64);
                        }
                    }

                    if (_appFirewallShield is not null &&
                        policy.EffectiveAppFirewall.Enabled &&
                        policy.EffectiveAppFirewall.EnforceSignaturePinning &&
                        _appFirewallShield.HasPinnedRuleSignatureTampering(policy.EffectiveAppFirewall))
                    {
                        await _appFirewallShield.VerifyAndHealAsync(policy, ct).ConfigureAwait(false);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception during event-driven protection self-heal ({Trigger}).", trigger);
        }
    }

    private void EnqueueTrigger(HealTrigger trigger)
    {
        if (trigger == HealTrigger.None)
        {
            return;
        }

        MergePendingTrigger(trigger);
        _triggerChannel.Writer.TryWrite(trigger);
    }

    private void MergePendingTrigger(HealTrigger trigger)
    {
        while (true)
        {
            var current = (HealTrigger)Volatile.Read(ref _pendingTriggers);
            var updated = current | trigger;
            if (Interlocked.CompareExchange(ref _pendingTriggers, (int)updated, (int)current) == (int)current)
            {
                break;
            }
        }
    }

    private void SchedulePostTransitionVerification()
    {
        if (Interlocked.CompareExchange(ref _postTransitionScheduled, 1, 0) != 0)
        {
            return;
        }

        var token = _stoppingToken;
        _ = Task.Run(async () =>
        {
            try
            {
                var delay = _transitionGuard.SettleWindow + TimeSpan.FromMilliseconds(150);
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                Interlocked.Exchange(ref _postTransitionScheduled, 0);
            }

            EnqueueTrigger(HealTrigger.All);
        }, CancellationToken.None);
    }

    private async Task<bool> TryStartCaptivePortalRelaxationAsync(CancellationToken cancellationToken)
    {
        if (_captivePortalDetector is null)
        {
            return false;
        }

        var lastEndTick = Volatile.Read(ref _lastCaptivePortalEndTick64);
        if (lastEndTick >= 0)
        {
            var elapsedMs = Environment.TickCount64 - lastEndTick;
            if (elapsedMs < (long)_captivePortalCooldown.TotalMilliseconds)
            {
                return false;
            }
        }

        CaptivePortalState portalState;
        try
        {
            portalState = await _captivePortalDetector.DetectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Captive portal detection failed.");
            return false;
        }

        if (!portalState.IsCaptivePortalDetected)
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _captivePortalWindowActive, 1, 0) != 0)
        {
            return true;
        }

        try
        {
            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Info,
                "ProtectionSelfHeal",
                $"CaptivePortalDetected (Gateway={portalState.GatewayIpAddress ?? "unknown"}); opening bounded {(int)_captivePortalMaxWindow.TotalSeconds}s gateway relaxation window.",
                cancellationToken: cancellationToken).ConfigureAwait(false);

            await _networkGateway.ResetAdapterDnsToDhcpAsync(cancellationToken).ConfigureAwait(false);
            await _wfpGateway.RemoveFamilyDnsFiltersAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Volatile.Write(ref _captivePortalWindowActive, 0);
            throw;
        }

        var startTick = Environment.TickCount64;
        var maxWindowMs = (long)_captivePortalMaxWindow.TotalMilliseconds;
        var monitorToken = _stoppingToken;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!monitorToken.IsCancellationRequested)
                {
                    var remainingMs = maxWindowMs - (Environment.TickCount64 - startTick);
                    if (remainingMs <= 0)
                    {
                        break;
                    }

                    var delay = TimeSpan.FromMilliseconds(Math.Min(remainingMs, (long)_captivePortalPollInterval.TotalMilliseconds));
                    await Task.Delay(delay, monitorToken).ConfigureAwait(false);

                    if (Environment.TickCount64 - startTick >= maxWindowMs)
                    {
                        break;
                    }

                    var current = await _captivePortalDetector.DetectAsync(monitorToken).ConfigureAwait(false);
                    if (!current.IsCaptivePortalDetected)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (monitorToken.IsCancellationRequested)
            {
                // Service stopping
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Captive portal recovery monitor encountered an error.");
            }
            finally
            {
                Volatile.Write(ref _lastCaptivePortalEndTick64, Environment.TickCount64);
                Volatile.Write(ref _captivePortalWindowActive, 0);

                if (!monitorToken.IsCancellationRequested)
                {
                    try
                    {
                        await RunHealAsync(HealTrigger.WfpFilters | HealTrigger.NetworkAdapters, monitorToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (monitorToken.IsCancellationRequested)
                    {
                        // Service stopping
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Captive portal recovery heal failed.");
                    }
                }
            }
        }, CancellationToken.None);

        return true;
    }
}
