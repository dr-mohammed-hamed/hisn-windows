using Hisn.Core.Models;
using Hisn.Data.Database;
using Microsoft.Data.Sqlite;

namespace Hisn.Data.Repositories;

public sealed class SqliteDiagnosticRepository : IDiagnosticRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteDiagnosticRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task AppendEventAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO diagnostic_events (timestamp_utc, severity, source, message, metadata_json)
            VALUES ($timestamp, $severity, $source, $message, $metadata);
        ";

        command.Parameters.AddWithValue("$timestamp", diagnosticEvent.TimestampUtc.ToString("O"));
        command.Parameters.AddWithValue("$severity", diagnosticEvent.Severity.ToString());
        command.Parameters.AddWithValue("$source", diagnosticEvent.Source);
        command.Parameters.AddWithValue("$message", diagnosticEvent.Message);
        command.Parameters.AddWithValue("$metadata", (object?)diagnosticEvent.MetadataJson ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiagnosticEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            limit = 50;
        }

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, timestamp_utc, severity, source, message, metadata_json
            FROM diagnostic_events
            ORDER BY id DESC
            LIMIT $limit;
        ";
        command.Parameters.AddWithValue("$limit", limit);

        var events = new List<DiagnosticEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            var timestampStr = reader.GetString(1);
            var severityStr = reader.GetString(2);
            var source = reader.GetString(3);
            var message = reader.GetString(4);
            var metadata = reader.IsDBNull(5) ? null : reader.GetString(5);

            var timestamp = DateTimeOffset.TryParse(timestampStr, out var ts) ? ts : DateTimeOffset.UtcNow;
            var severity = Enum.TryParse<DiagnosticSeverity>(severityStr, true, out var sev) ? sev : DiagnosticSeverity.Info;

            events.Add(new DiagnosticEvent(id, timestamp, severity, source, message, metadata));
        }

        return events;
    }
}
