using Hisn.Core.Models;

namespace Hisn.Data.Repositories;

public interface IDiagnosticRepository
{
    Task AppendEventAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken cancellationToken = default);
}
