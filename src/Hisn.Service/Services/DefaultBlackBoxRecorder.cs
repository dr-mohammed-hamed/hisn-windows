using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Data.Repositories;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Services;

public sealed class DefaultBlackBoxRecorder : IBlackBoxRecorder
{
    private readonly IDiagnosticRepository _repository;
    private readonly ILogger<DefaultBlackBoxRecorder> _logger;

    public DefaultBlackBoxRecorder(
        IDiagnosticRepository repository,
        ILogger<DefaultBlackBoxRecorder> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task RecordEventAsync(
        DiagnosticSeverity severity,
        string source,
        string message,
        string? metadataJson = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("[{Severity}] {Source}: {Message}", severity, source, message);

        var diagnosticEvent = DiagnosticEvent.Create(severity, source, message, metadataJson);
        await _repository.AppendEventAsync(diagnosticEvent, cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordTamperAttemptAsync(
        string source,
        string description,
        string? forensicPayload = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogWarning("[TAMPER] {Source}: {Description}", source, description);

        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.CriticalTamper,
            source,
            description,
            forensicPayload);

        await _repository.AppendEventAsync(diagnosticEvent, cancellationToken).ConfigureAwait(false);
    }
}
