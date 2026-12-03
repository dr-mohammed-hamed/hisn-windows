using Hisn.Core.Models;

namespace Hisn.Core.Contracts;

public interface IBlackBoxRecorder
{
    Task RecordEventAsync(
        DiagnosticSeverity severity,
        string source,
        string message,
        string? metadataJson = null,
        CancellationToken cancellationToken = default);

    Task RecordTamperAttemptAsync(
        string source,
        string description,
        string? forensicPayload = null,
        CancellationToken cancellationToken = default);
}
