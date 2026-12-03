using System.Text.Json;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Microsoft.Data.Sqlite;

namespace Hisn.Data.Repositories;

public sealed class SqlitePolicyRepository : IPolicyRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqlitePolicyRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<DevicePolicyBundle> GetActivePolicyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT raw_json FROM device_policies WHERE id = 1 LIMIT 1;";

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is string json && !string.IsNullOrWhiteSpace(json))
        {
            var parsed = JsonSerializer.Deserialize<DevicePolicyBundle>(json, JsonOptions);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return DevicePolicyBundle.Default;
    }

    public async Task SavePolicyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var json = JsonSerializer.Serialize(policy, JsonOptions);

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO device_policies (id, raw_json, version, updated_at_utc)
            VALUES (1, $rawJson, $version, $updatedAt)
            ON CONFLICT(id) DO UPDATE SET
                raw_json = excluded.raw_json,
                version = excluded.version,
                updated_at_utc = excluded.updated_at_utc;
        ";

        command.Parameters.AddWithValue("$rawJson", json);
        command.Parameters.AddWithValue("$version", policy.Version);
        command.Parameters.AddWithValue("$updatedAt", policy.UpdatedAtUtc.ToString("O"));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
