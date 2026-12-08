using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Repositories;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Dns;
using Hisn.Service.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.HostedServices;

public sealed class NamedPipeServerHost : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ProtectionEngine _protectionEngine;
    private readonly IPolicyRepository _policyRepository;
    private readonly IBlackBoxRecorder _recorder;
    private readonly ISafeIpcPipeFactory _pipeFactory;
    private readonly LocalDnsProxyServer? _localDnsProxy;
    private readonly GuardianLockService? _guardianLockService;
    private readonly DiagnosticsBundleExporter? _diagnosticsExporter;
    private readonly ISafeInstalledAppsDiscoveryGateway? _appDiscoveryGateway;
    private readonly IWindowsTeardownManager? _teardownManager;
    private readonly WatchdogPeerMonitorService? _watchdogPeerMonitor;
    private readonly SelfUpdateOrchestrator? _updateOrchestrator;
    private readonly ISafeAppIconExtractorGateway? _appIconExtractor;
    private readonly ProtectionSelfHealService? _selfHealService;
    private readonly ISafeServiceControlGateway? _serviceControlGateway;
    private readonly ILogger<NamedPipeServerHost> _logger;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _clientConcurrencyGate = new(32, 32);
    private static readonly TimeSpan PipeRequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ManagedAppsPipeRequestTimeout = TimeSpan.FromSeconds(45);

    [ActivatorUtilitiesConstructor]
    public NamedPipeServerHost(
        ProtectionEngine protectionEngine,
        IPolicyRepository policyRepository,
        IBlackBoxRecorder recorder,
        ISafeIpcPipeFactory pipeFactory,
        LocalDnsProxyServer localDnsProxy,
        GuardianLockService guardianLockService,
        DiagnosticsBundleExporter diagnosticsExporter,
        ILogger<NamedPipeServerHost> logger,
        ISafeInstalledAppsDiscoveryGateway? appDiscoveryGateway = null,
        IWindowsTeardownManager? teardownManager = null,
        WatchdogPeerMonitorService? watchdogPeerMonitor = null,
        SelfUpdateOrchestrator? updateOrchestrator = null,
        ISafeAppIconExtractorGateway? appIconExtractor = null,
        ProtectionSelfHealService? selfHealService = null,
        ISafeServiceControlGateway? serviceControlGateway = null)
        : this(protectionEngine, policyRepository, recorder, pipeFactory, logger, IpcConstants.PipeName, localDnsProxy, guardianLockService, diagnosticsExporter, appDiscoveryGateway, teardownManager, watchdogPeerMonitor, updateOrchestrator, appIconExtractor)
    {
        _selfHealService = selfHealService;
        _serviceControlGateway = serviceControlGateway;
    }

    public NamedPipeServerHost(
        ProtectionEngine protectionEngine,
        IPolicyRepository policyRepository,
        IBlackBoxRecorder recorder,
        ILogger<NamedPipeServerHost> logger,
        string pipeName)
        : this(protectionEngine, policyRepository, recorder, new StubIpcPipeFactory(), logger, pipeName)
    {
    }

    public NamedPipeServerHost(
        ProtectionEngine protectionEngine,
        IPolicyRepository policyRepository,
        IBlackBoxRecorder recorder,
        ISafeIpcPipeFactory pipeFactory,
        ILogger<NamedPipeServerHost> logger,
        string pipeName,
        LocalDnsProxyServer? localDnsProxy = null,
        GuardianLockService? guardianLockService = null,
        DiagnosticsBundleExporter? diagnosticsExporter = null,
        ISafeInstalledAppsDiscoveryGateway? appDiscoveryGateway = null,
        IWindowsTeardownManager? teardownManager = null,
        WatchdogPeerMonitorService? watchdogPeerMonitor = null,
        SelfUpdateOrchestrator? updateOrchestrator = null,
        ISafeAppIconExtractorGateway? appIconExtractor = null)
    {
        _protectionEngine = protectionEngine ?? throw new ArgumentNullException(nameof(protectionEngine));
        _policyRepository = policyRepository ?? throw new ArgumentNullException(nameof(policyRepository));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _pipeFactory = pipeFactory ?? throw new ArgumentNullException(nameof(pipeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.PipeName : pipeName;
        _localDnsProxy = localDnsProxy;
        _guardianLockService = guardianLockService;
        _diagnosticsExporter = diagnosticsExporter;
        _appDiscoveryGateway = appDiscoveryGateway;
        _teardownManager = teardownManager;
        _watchdogPeerMonitor = watchdogPeerMonitor;
        _updateOrchestrator = updateOrchestrator;
        _appIconExtractor = appIconExtractor;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Named Pipe Server Host listening on '{PipeName}'...", _pipeName);

        if (_appDiscoveryGateway is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _appDiscoveryGateway.DiscoverAppsAsync(forceRefresh: false, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Service shutting down
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Background app discovery warm-up failed.");
                }
            }, CancellationToken.None);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipeServer = null;
            try
            {
                pipeServer = _pipeFactory.CreateServerPipe(_pipeName);

                await pipeServer.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);

                await _clientConcurrencyGate.WaitAsync(stoppingToken).ConfigureAwait(false);
                var connectedPipe = pipeServer;
                pipeServer = null;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAndDisposeAsync(connectedPipe, stoppingToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _clientConcurrencyGate.Release();
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                if (pipeServer is not null)
                {
                    await pipeServer.DisposeAsync().ConfigureAwait(false);
                }
                break;
            }
            catch (Exception ex)
            {
                if (pipeServer is not null)
                {
                    await pipeServer.DisposeAsync().ConfigureAwait(false);
                }

                _logger.LogError(ex, "Error occurred in Named Pipe Server Host listener loop.");
                await Task.Delay(500, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAndDisposeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readCts.CancelAfter(PipeRequestTimeout);

                using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
                await using (writer.ConfigureAwait(false))
                {
                    var (requestLine, oversized) = await ReadBoundedLineAsync(reader, IpcConstants.MaxMessageSizeBytes, readCts.Token).ConfigureAwait(false);
                    if (oversized)
                    {
                        var errorResp = IpcResponse.Fail<object?>(Guid.Empty, $"IPC message exceeds maximum size of {IpcConstants.MaxMessageSizeBytes} bytes.");
                        await writer.WriteLineAsync(JsonSerializer.Serialize(errorResp, JsonOptions).AsMemory(), readCts.Token).ConfigureAwait(false);
                        return;
                    }

                    requestLine = requestLine?.TrimStart('\uFEFF');
                    if (string.IsNullOrWhiteSpace(requestLine))
                    {
                        return;
                    }

                    var responseJson = await RouteCommandAsync(pipe, requestLine, cancellationToken).ConfigureAwait(false);
                    using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    writeCts.CancelAfter(PipeRequestTimeout);
                    await writer.WriteLineAsync(responseJson.AsMemory(), writeCts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Service shutting down
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle incoming IPC client pipe connection.");
        }
    }

    private static async Task<(string? Line, bool Oversized)> ReadBoundedLineAsync(
        StreamReader reader,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var buffer = new char[1024];
        var totalBytes = 0;

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return (sb.ToString(), false);
            }

            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    return (sb.ToString().TrimEnd('\r'), false);
                }

                totalBytes += Encoding.UTF8.GetByteCount(buffer, i, 1);
                if (totalBytes > maxBytes)
                {
                    return (null, true);
                }

                sb.Append(ch);
            }
        }
    }

    private async Task<string> RouteCommandAsync(NamedPipeServerStream pipe, string requestLine, CancellationToken cancellationToken)
    {
        IpcEnvelope<JsonElement>? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<IpcEnvelope<JsonElement>>(requestLine, JsonOptions);
        }
        catch (JsonException ex)
        {
            return JsonSerializer.Serialize(
                IpcResponse.Fail<object?>(Guid.Empty, $"Invalid IPC JSON envelope: {ex.Message}"),
                JsonOptions);
        }

        if (envelope is null)
        {
            return JsonSerializer.Serialize(
                IpcResponse.Fail<object?>(Guid.Empty, "Empty IPC envelope."),
                JsonOptions);
        }

        var commandTimeout = string.Equals(envelope.CommandName, IpcConstants.CommandGetManagedApps, StringComparison.Ordinal)
            ? ManagedAppsPipeRequestTimeout
            : PipeRequestTimeout;
        using var commandCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        commandCts.CancelAfter(commandTimeout);

        return await RouteCommandEnvelopeAsync(pipe, envelope, commandCts.Token).ConfigureAwait(false);
    }

    private async Task<string> RouteCommandEnvelopeAsync(NamedPipeServerStream pipe, IpcEnvelope<JsonElement> envelope, CancellationToken cancellationToken)
    {

        if (envelope.ProtocolVersion != IpcConstants.ProtocolVersion)
        {
            return JsonSerializer.Serialize(
                IpcResponse.Fail<object?>(envelope.CorrelationId, $"Unsupported protocol version: {envelope.ProtocolVersion}."),
                JsonOptions);
        }

        switch (envelope.CommandName)
        {
            case IpcConstants.CommandPing:
                return JsonSerializer.Serialize(IpcResponse.Ok<bool?>(envelope.CorrelationId, true), JsonOptions);

            case IpcConstants.CommandGetSnapshot:
            {
                var statuses = await _protectionEngine.GetShieldStatusesAsync(cancellationToken).ConfigureAwait(false);
                var policy = _protectionEngine.CurrentPolicy;
                var isProtected = HisnServiceMetadata.IsOverallProtected(policy, statuses);
                var lockMode = SelfControlLockMode.Off;
                var hasPendingEmergencyReset = false;
                if (_guardianLockService is not null)
                {
                    var lockState = await _guardianLockService.GetSelfControlStateSnapshotAsync(cancellationToken).ConfigureAwait(false);
                    lockMode = lockState.Mode;
                    hasPendingEmergencyReset = lockState.EmergencyReset is not null;
                }

                var snapshot = new ProtectionSnapshotDto(
                    IsOverallProtected: isProtected,
                    DnsMode: policy.DnsProtectionMode,
                    ActiveProvider: policy.FamilyDnsProvider,
                    ShieldStatuses: statuses,
                    ActivePolicy: policy,
                    SnapshotTimeUtc: DateTimeOffset.UtcNow,
                    ServiceVersion: HisnServiceMetadata.ServiceVersion,
                    TotalDnsQueries: _localDnsProxy?.TotalQueriesCount ?? 0,
                    BlockedDnsQueries: _localDnsProxy?.BlockedQueriesCount ?? 0,
                    IsLocalDnsActive: _localDnsProxy?.IsRunning ?? false,
                    SelfControlLockMode: lockMode,
                    HasPendingEmergencyReset: hasPendingEmergencyReset);

                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, snapshot), JsonOptions);
            }

            case IpcConstants.CommandUpdatePolicy:
            {
                var req = envelope.Payload.Deserialize<UpdatePolicyRequest>(JsonOptions);
                if (req?.Policy is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<IReadOnlyList<ShieldResult>>(envelope.CorrelationId, "Invalid UpdatePolicyRequest payload."),
                        JsonOptions);
                }

                var results = await _protectionEngine.ApplyPolicyAsync(req.Policy, req.TransitionToken, cancellationToken).ConfigureAwait(false);
                if (results.All(r => r.Success))
                {
                    await _policyRepository.SavePolicyAsync(_protectionEngine.CurrentPolicy, CancellationToken.None).ConfigureAwait(false);
                }

                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, results), JsonOptions);
            }

            case IpcConstants.CommandEmergencyRollback:
            {
                var req = envelope.Payload.Deserialize<TriggerEmergencyRollbackRequest>(JsonOptions);
                if (req is null || req.TransitionToken is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<IReadOnlyList<ShieldResult>>(envelope.CorrelationId, "Valid transition token is required for emergency rollback."),
                        JsonOptions);
                }

                var results = await _protectionEngine.RollbackAllAsync(req.TransitionToken, cancellationToken).ConfigureAwait(false);
                if (results.All(r => r.Success))
                {
                    await _policyRepository.SavePolicyAsync(_protectionEngine.CurrentPolicy, CancellationToken.None).ConfigureAwait(false);
                    await _recorder.RecordEventAsync(
                        DiagnosticSeverity.Warning,
                        "NamedPipeServerHost",
                        $"Emergency rollback executed. Reason: {req.AdminReason}",
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }

                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, results), JsonOptions);
            }

            case IpcConstants.CommandGetGuardianStatus:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<GuardianStatusDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var status = await _guardianLockService.GetUnlockStatusAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, status), JsonOptions);
            }

            case IpcConstants.CommandSetGuardianLock:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<SetGuardianLockRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Invalid SetGuardianLockRequest payload."),
                        JsonOptions);
                }

                var result = await _guardianLockService.SetGuardianLockAsync(
                    req.NewPin,
                    req.CooldownMinutes,
                    req.CurrentPin,
                    req.TransitionToken,
                    cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandEnableSelfControlLock:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<EnableSelfControlLockRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Invalid EnableSelfControlLockRequest payload."),
                        JsonOptions);
                }

                var result = await _guardianLockService.EnableSelfControlLockAsync(req.Mode, req.KeyFileContent, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandDisableOrRotateSelfControlLock:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<DisableOrRotateSelfControlLockRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Invalid DisableOrRotateSelfControlLockRequest payload."),
                        JsonOptions);
                }

                var result = await _guardianLockService.DisableOrRotateSelfControlLockAsync(
                    req.CurrentKeyFileContent,
                    req.NextMode,
                    req.NextKeyFileContent,
                    cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandRequestEmergencyReset:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<RequestEmergencyResetRequest>(JsonOptions);
                var result = await _guardianLockService.RequestEmergencyResetAsync(req?.Reason ?? "User requested emergency reset", cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandCancelEmergencyReset:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var result = await _guardianLockService.CancelEmergencyResetAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandCompleteEmergencyReset:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<CompleteEmergencyResetRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<SetGuardianLockResultDto>(envelope.CorrelationId, "Invalid CompleteEmergencyResetRequest payload."),
                        JsonOptions);
                }

                var result = await _guardianLockService.CompleteEmergencyResetAsync(req.NextMode, req.NewKeyFileContent, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandRequestUnlockToken:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UnlockTokenResultDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<RequestUnlockTokenRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UnlockTokenResultDto>(envelope.CorrelationId, "Invalid RequestUnlockTokenRequest payload."),
                        JsonOptions);
                }

                var result = await _guardianLockService.RequestOrClaimUnlockAsync(req.Pin, req.Reason, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandGetUninstallStatus:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UninstallStatusDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var result = await _guardianLockService.GetUninstallStatusAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandRequestUninstall:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UninstallStatusDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<RequestUninstallRequest>(JsonOptions);
                var result = await _guardianLockService.RequestUninstallAsync(
                    req?.Reason ?? "User requested uninstall",
                    req?.Pin,
                    cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandCancelUninstall:
            {
                if (_guardianLockService is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UninstallStatusDto>(envelope.CorrelationId, "Guardian lock service is not configured."),
                        JsonOptions);
                }

                var result = await _guardianLockService.CancelUninstallAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandPrepareUninstall:
            {
                if (_guardianLockService is null || _teardownManager is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UnlockTokenResultDto>(envelope.CorrelationId, "Uninstall preparation services are not configured."),
                        JsonOptions);
                }

                if (!_pipeFactory.IsCallerElevatedAdministrator(pipe))
                {
                    await _recorder.RecordTamperAttemptAsync(
                        "NamedPipeServerHost",
                        "Rejected CommandPrepareUninstall from non-elevated IPC client.",
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(
                            envelope.CorrelationId,
                            new UnlockTokenResultDto(false, "AdminRequired", "Administrator privileges are required to prepare uninstall.", null, 0)),
                        JsonOptions);
                }

                var auth = await _guardianLockService.VerifyUninstallAuthorizationAsync(cancellationToken).ConfigureAwait(false);
                if (!auth.Success)
                {
                    return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, auth), JsonOptions);
                }

                _watchdogPeerMonitor?.SuspendRecoveryForAuthorizedUninstall();
                _selfHealService?.SuspendAclSelfHealForAuthorizedUninstall();
                var aclResults = await _teardownManager.ExecuteAclTeardownAsync(cancellationToken).ConfigureAwait(false);
                var failed = aclResults.Where(r => !r.Success).ToList();
                if (failed.Count > 0)
                {
                    var errors = string.Join("; ", failed.Select(r => r.ErrorMessage ?? r.ShieldName));
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new UnlockTokenResultDto(false, "AclTeardownFailed", errors, null, 0)),
                        JsonOptions);
                }

                // Stop HisnWatchdogService deterministically before MSI StopServices runs,
                // preventing Watchdog from restarting HisnProtectionService during uninstall.
                if (_serviceControlGateway is not null)
                {
                    var watchdogStopped = await _serviceControlGateway.StopServiceAsync(
                        IpcConstants.WatchdogServiceName,
                        TimeSpan.FromSeconds(15),
                        cancellationToken).ConfigureAwait(false);
                    if (!watchdogStopped)
                    {
                        return JsonSerializer.Serialize(
                            IpcResponse.Ok(
                                envelope.CorrelationId,
                                new UnlockTokenResultDto(false, "WatchdogStopFailed", "Failed to stop HisnWatchdogService before uninstall.", null, 0)),
                            JsonOptions);
                    }
                }

                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, auth), JsonOptions);
            }

            case IpcConstants.CommandExportDiagnostics:
            {
                if (_diagnosticsExporter is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<DiagnosticsExportResultDto>(envelope.CorrelationId, "Diagnostics exporter is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<ExportDiagnosticsRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<DiagnosticsExportResultDto>(envelope.CorrelationId, "Invalid ExportDiagnosticsRequest payload."),
                        JsonOptions);
                }

                var result = await _diagnosticsExporter.ExportAsync(req.OutputDirectory, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandGetManagedApps:
            {
                if (_appDiscoveryGateway is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<GetManagedAppsResponseDto>(envelope.CorrelationId, "App discovery gateway is not configured."),
                        JsonOptions);
                }

                var forceRefresh = false;
                if (envelope.Payload.ValueKind == JsonValueKind.Object)
                {
                    var req = envelope.Payload.Deserialize<GetManagedAppsRequest>(JsonOptions);
                    forceRefresh = req?.ForceRefresh ?? false;
                }

                var config = _protectionEngine.CurrentPolicy.EffectiveAppFirewall;
                var discovered = await _appDiscoveryGateway.DiscoverAppsAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
                var rulesByPath = BuildRuleLookup(config.Rules);
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var apps = new List<ManagedAppItemDto>(discovered.Count + config.Rules.Count);

                foreach (var app in discovered)
                {
                    if (!string.IsNullOrWhiteSpace(app.NormalizedPath))
                    {
                        seenPaths.Add(app.NormalizedPath);
                    }

                    rulesByPath.TryGetValue(app.NormalizedPath, out var matchingRule);
                    apps.Add(MapToManagedAppItem(app, matchingRule, config.BlockNewAppsByDefault));
                }

                foreach (var rule in config.Rules)
                {
                    if (string.IsNullOrWhiteSpace(rule.NormalizedPath) || !seenPaths.Add(rule.NormalizedPath))
                    {
                        continue;
                    }

                    var inspected = _appDiscoveryGateway.InspectExecutableFile(rule.NormalizedPath);
                    if (inspected is not null)
                    {
                        apps.Add(MapToManagedAppItem(inspected, rule, config.BlockNewAppsByDefault));
                    }
                    else
                    {
                        var fallbackName = string.IsNullOrWhiteSpace(rule.DisplayName)
                            ? Path.GetFileNameWithoutExtension(rule.NormalizedPath)
                            : rule.DisplayName;
                        var tier = rule.IsDefaultAllowedEntry
                            ? AppTrustTier.DefaultAllowedWithWarning
                            : AppTrustTier.UserManaged;

                        apps.Add(new ManagedAppItemDto(
                            NormalizedPath: rule.NormalizedPath,
                            DisplayName: fallbackName,
                            TrustTier: tier,
                            IsAllowed: rule.IsAllowed,
                            IsRunning: false,
                            SignatureStatus: AppSignatureStatus.NotChecked,
                            PublisherName: rule.PinnedPublisher,
                            WarningReasonKey: null,
                            Category: tier == AppTrustTier.DefaultAllowedWithWarning ? AppCategory.SystemComponent : AppCategory.DesktopApp,
                            IconCachePath: _appIconExtractor?.TryGetCachedIconPath(rule.NormalizedPath),
                            PackageFamilyName: rule.PackageFamilyName));
                    }
                }

                return JsonSerializer.Serialize(
                    IpcResponse.Ok(envelope.CorrelationId, new GetManagedAppsResponseDto(config.BlockNewAppsByDefault, apps)),
                    JsonOptions);
            }

            case IpcConstants.CommandInspectAppFile:
            {
                if (_appDiscoveryGateway is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<InspectAppFileResponseDto>(envelope.CorrelationId, "App discovery gateway is not configured."),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<InspectAppFileRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<InspectAppFileResponseDto>(envelope.CorrelationId, "Invalid InspectAppFileRequest payload."),
                        JsonOptions);
                }

                if (!TryValidateLocalExecutablePath(req.FilePath, out var normalizedPath, out var validationError))
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new InspectAppFileResponseDto(false, null, validationError)),
                        JsonOptions);
                }

                if (!File.Exists(normalizedPath))
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new InspectAppFileResponseDto(false, null, "The specified executable file does not exist.")),
                        JsonOptions);
                }

                var inspected = _appDiscoveryGateway.InspectExecutableFile(normalizedPath);
                if (inspected is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new InspectAppFileResponseDto(false, null, "Unable to inspect executable file.")),
                        JsonOptions);
                }

                var config = _protectionEngine.CurrentPolicy.EffectiveAppFirewall;
                var rulesByPath = BuildRuleLookup(config.Rules);
                if (!rulesByPath.TryGetValue(inspected.NormalizedPath, out var matchingRule))
                {
                    rulesByPath.TryGetValue(normalizedPath, out matchingRule);
                }

                _appIconExtractor?.GetOrExtractIconPath(inspected.NormalizedPath);
                var item = MapToManagedAppItem(inspected, matchingRule, config.BlockNewAppsByDefault);
                return JsonSerializer.Serialize(
                    IpcResponse.Ok(envelope.CorrelationId, new InspectAppFileResponseDto(true, item, null)),
                    JsonOptions);
            }

            case IpcConstants.CommandGetAppIcon:
            {
                if (_appIconExtractor is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new GetAppIconResponseDto(false, null, "Icon extractor is not configured.")),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<GetAppIconRequest>(JsonOptions);
                if (req is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new GetAppIconResponseDto(false, null, "Invalid GetAppIconRequest payload.")),
                        JsonOptions);
                }

                if (!TryValidateLocalExecutablePath(req.NormalizedPath, out var normalizedPath, out var validationError))
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(envelope.CorrelationId, new GetAppIconResponseDto(false, null, validationError)),
                        JsonOptions);
                }

                var iconPath = await Task.Run(
                    () => _appIconExtractor.GetOrExtractIconPath(normalizedPath),
                    cancellationToken).ConfigureAwait(false);

                return JsonSerializer.Serialize(
                    IpcResponse.Ok(envelope.CorrelationId, new GetAppIconResponseDto(iconPath is not null, iconPath)),
                    JsonOptions);
            }

            case IpcConstants.CommandGetUpdateStatus:
            {
                if (_updateOrchestrator is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UpdateStatusDto>(envelope.CorrelationId, "Self-update orchestrator is not configured."),
                        JsonOptions);
                }

                var status = await _updateOrchestrator.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, status), JsonOptions);
            }

            case IpcConstants.CommandCheckForUpdates:
            {
                if (_updateOrchestrator is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UpdateStatusDto>(envelope.CorrelationId, "Self-update orchestrator is not configured."),
                        JsonOptions);
                }

                var status = await _updateOrchestrator.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, status), JsonOptions);
            }

            case IpcConstants.CommandApplyLocalUpdate:
            {
                if (_updateOrchestrator is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UpdateActionResultDto>(envelope.CorrelationId, "Self-update orchestrator is not configured."),
                        JsonOptions);
                }

                if (!_pipeFactory.IsCallerElevatedAdministrator(pipe))
                {
                    await _recorder.RecordTamperAttemptAsync(
                        "NamedPipeServerHost",
                        "Rejected CommandApplyLocalUpdate from non-elevated IPC client.",
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        IpcResponse.Ok(
                            envelope.CorrelationId,
                            new UpdateActionResultDto(false, "Administrator privileges are required to apply updates.", null, false)),
                        JsonOptions);
                }

                var req = envelope.Payload.Deserialize<ApplyLocalUpdateRequestDto>(JsonOptions);
                if (req is null || string.IsNullOrWhiteSpace(req.PackagePath))
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UpdateActionResultDto>(envelope.CorrelationId, "Invalid ApplyLocalUpdateRequestDto payload."),
                        JsonOptions);
                }

                var result = await _updateOrchestrator.ApplyLocalUpdateAsync(req.PackagePath, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            case IpcConstants.CommandDownloadAndApplyUpdate:
            {
                if (_updateOrchestrator is null)
                {
                    return JsonSerializer.Serialize(
                        IpcResponse.Fail<UpdateActionResultDto>(envelope.CorrelationId, "Self-update orchestrator is not configured."),
                        JsonOptions);
                }

                var result = _updateOrchestrator.StartCloudUpdateInBackground(CancellationToken.None);
                return JsonSerializer.Serialize(IpcResponse.Ok(envelope.CorrelationId, result), JsonOptions);
            }

            default:
                return JsonSerializer.Serialize(
                    IpcResponse.Fail<object?>(envelope.CorrelationId, $"Unknown IPC command: {envelope.CommandName}"),
                    JsonOptions);
        }
    }

    private static Dictionary<string, AppNetworkRule> BuildRuleLookup(IReadOnlyList<AppNetworkRule> rules)
    {
        var map = new Dictionary<string, AppNetworkRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (!string.IsNullOrWhiteSpace(rule.NormalizedPath))
            {
                map[rule.NormalizedPath] = rule;
            }
        }

        return map;
    }

    private static bool TryValidateLocalExecutablePath(
        string? rawPath,
        out string normalizedPath,
        out string? errorMessage)
    {
        normalizedPath = string.Empty;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            errorMessage = "Executable path must not be empty.";
            return false;
        }

        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        if (string.IsNullOrWhiteSpace(expanded) ||
            !Path.IsPathFullyQualified(expanded) ||
            expanded.StartsWith(@"\\", StringComparison.Ordinal) ||
            expanded.IndexOf(':', 2) >= 0)
        {
            errorMessage = "Only local fully qualified .exe paths are supported.";
            return false;
        }

        normalizedPath = Hisn.Platform.Windows.Data.AppFirewallDefaults.ExpandAndNormalizePath(expanded);
        if (string.IsNullOrWhiteSpace(normalizedPath) ||
            !Path.IsPathFullyQualified(normalizedPath) ||
            normalizedPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            (Uri.TryCreate(normalizedPath, UriKind.Absolute, out var parsedUri) && parsedUri.IsUnc))
        {
            normalizedPath = string.Empty;
            errorMessage = "Only local fully qualified .exe paths are supported.";
            return false;
        }

        var root = Path.GetPathRoot(normalizedPath);
        if (!string.IsNullOrEmpty(root) &&
            root.Length >= 2 &&
            root[1] == ':')
        {
            try
            {
                if (new DriveInfo(root).DriveType == DriveType.Network)
                {
                    normalizedPath = string.Empty;
                    errorMessage = "Network drive paths are not supported.";
                    return false;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                normalizedPath = string.Empty;
                errorMessage = "Only local fully qualified .exe paths are supported.";
                return false;
            }
        }

        if (!normalizedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            normalizedPath = string.Empty;
            errorMessage = "Only .exe files are supported.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    private ManagedAppItemDto MapToManagedAppItem(
        DiscoveredAppInfo app,
        AppNetworkRule? matchingRule,
        bool blockNewAppsByDefault)
    {
        var isAllowed = ComputeIsAllowed(app.TrustTier, matchingRule, blockNewAppsByDefault);
        var iconCachePath = app.IconCachePath ?? _appIconExtractor?.TryGetCachedIconPath(app.NormalizedPath);
        return new ManagedAppItemDto(
            NormalizedPath: app.NormalizedPath,
            DisplayName: app.DisplayName,
            TrustTier: app.TrustTier,
            IsAllowed: isAllowed,
            IsRunning: app.IsRunning,
            SignatureStatus: app.Signature.Status,
            PublisherName: app.Signature.PublisherName,
            WarningReasonKey: app.WarningReasonKey,
            Category: app.Category,
            IconCachePath: iconCachePath,
            PackageFamilyName: app.PackageFamilyName);
    }

    private static bool ComputeIsAllowed(
        AppTrustTier trustTier,
        AppNetworkRule? matchingRule,
        bool blockNewAppsByDefault)
    {
        if (trustTier == AppTrustTier.ImmutableLifeline)
        {
            return true;
        }

        if (matchingRule is not null)
        {
            return matchingRule.IsAllowed;
        }

        if (trustTier == AppTrustTier.DefaultAllowedWithWarning)
        {
            return true;
        }

        return !blockNewAppsByDefault;
    }

    public override void Dispose()
    {
        _clientConcurrencyGate.Dispose();
        base.Dispose();
    }
}
