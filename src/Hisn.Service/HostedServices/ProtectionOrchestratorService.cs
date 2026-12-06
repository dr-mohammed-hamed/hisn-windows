using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Service.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.HostedServices;

public sealed class ProtectionOrchestratorService : BackgroundService
{
    private readonly ISchemaMigrator _migrator;
    private readonly IPolicyRepository _policyRepository;
    private readonly ProtectionEngine _protectionEngine;
    private readonly IBlackBoxRecorder _recorder;
    private readonly GuardianLockService? _guardianLockService;
    private readonly ILogger<ProtectionOrchestratorService> _logger;

    public ProtectionOrchestratorService(
        ISchemaMigrator migrator,
        IPolicyRepository policyRepository,
        ProtectionEngine protectionEngine,
        IBlackBoxRecorder recorder,
        ILogger<ProtectionOrchestratorService> logger,
        GuardianLockService? guardianLockService = null)
    {
        _migrator = migrator ?? throw new ArgumentNullException(nameof(migrator));
        _policyRepository = policyRepository ?? throw new ArgumentNullException(nameof(policyRepository));
        _protectionEngine = protectionEngine ?? throw new ArgumentNullException(nameof(protectionEngine));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _guardianLockService = guardianLockService;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Hisn Protection Orchestrator initializing in Session 0...");

        // 1. Initialize & verify SQLite schema (WAL mode)
        await _migrator.MigrateAsync(stoppingToken).ConfigureAwait(false);
        _logger.LogInformation("Database migration verified at version {Version}.", _migrator.TargetVersion);

        // 1b. Reconcile Self-Control Lock state against protected Registry anchor (anti-replay)
        if (_guardianLockService is not null)
        {
            await _guardianLockService.ReconcileStateWithAnchorAsync(stoppingToken).ConfigureAwait(false);
        }

        // 2. Load active device policy
        var policy = await _policyRepository.GetActivePolicyAsync(stoppingToken).ConfigureAwait(false);
        _logger.LogInformation("Loaded policy version {Version}, DNS Provider: {Provider}.", policy.Version, policy.FamilyDnsProvider);

        // 3. Apply policy across all registered shields via ProtectionEngine
        var results = await _protectionEngine.BootstrapPolicyAsync(policy, stoppingToken).ConfigureAwait(false);
        var failed = results.Where(r => !r.Success).ToList();

        if (failed.Count == 0)
        {
            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Info,
                "ProtectionOrchestrator",
                $"Protection engine activated {results.Count} shield(s) successfully.",
                cancellationToken: stoppingToken).ConfigureAwait(false);
        }
        else
        {
            var errorSummary = string.Join("; ", failed.Select(f => $"{f.ShieldName}: {f.ErrorMessage}"));
            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Error,
                "ProtectionOrchestrator",
                $"One or more shields failed during startup: {errorSummary}",
                cancellationToken: stoppingToken).ConfigureAwait(false);
        }

        // Wait strictly on cancellation token (Zero-polling law)
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Protection orchestrator received shutdown signal.");
        }
        finally
        {
            // FAIL-CLOSED: Do NOT deactivate or rollback protection on service stop/kill/reboot.
            _logger.LogWarning("Hisn Protection Service stopping. Protection remains enforced (fail-closed).");
            try
            {
                await _recorder.RecordEventAsync(
                    DiagnosticSeverity.Warning,
                    "ProtectionOrchestrator",
                    "Hisn Protection Service stopping. Protection remains enforced (fail-closed).",
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to record fail-closed shutdown event.");
            }
        }
    }
}
