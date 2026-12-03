# C# & Microsoft.Data.Sqlite Patterns for Hisn Windows

This reference provides idiomatic patterns for embedded SQLite database development using `Microsoft.Data.Sqlite` in .NET 10 LTS for Hisn Windows.

---

## 1. Connection Initialization & WAL Mode

Every opened connection must enable WAL mode and foreign key enforcement:

```csharp
public async Task<SqliteConnection> CreateAndOpenConnectionAsync(CancellationToken cancellationToken = default)
{
    var connection = new SqliteConnection(_connectionString);
    await connection.OpenAsync(cancellationToken);

    using var command = connection.CreateCommand();
    command.CommandText = """
        PRAGMA journal_mode = WAL;
        PRAGMA synchronous = NORMAL;
        PRAGMA foreign_keys = ON;
        PRAGMA busy_timeout = 5000;
        """;
    await command.ExecuteNonQueryAsync(cancellationToken);

    return connection;
}
```

---

## 2. Secure Parameterized Queries

Never interpolate user or dynamic values into query strings. Always bind via `SqliteParameter`:

```csharp
// ❌ Vulnerable to SQL Injection:
// cmd.CommandText = $"SELECT * FROM Events WHERE Type = '{eventType}'";

// ✅ 100% Parameterized:
using var cmd = connection.CreateCommand();
cmd.CommandText = """
    SELECT Id, Timestamp, EventType, PayloadJson 
    FROM SecurityEvents 
    WHERE EventType = @EventType 
    ORDER BY Timestamp DESC 
    LIMIT @Limit;
    """;

cmd.Parameters.AddWithValue("@EventType", eventType);
cmd.Parameters.AddWithValue("@Limit", limit);

using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
while (await reader.ReadAsync(cancellationToken))
{
    // Read columns safely
}
```

---

## 3. Forward-Only Schema Migration Pattern

Schema migrations in `Hisn.Data` are versioned and strictly forward-only:

```csharp
public sealed class SqliteSchemaMigrator(SqliteConnection connection)
{
    public async Task MigrateToLatestAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        // Ensure schema_version table exists
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_version (
                    version INTEGER PRIMARY KEY,
                    applied_at_utc TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        long currentVersion = await GetCurrentVersionAsync(transaction, cancellationToken);

        if (currentVersion < 1)
        {
            await ApplyMigrationV1Async(transaction, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
```

---

## 4. Atomic Transactions & Rollback

Multi-table writes or state updates must be atomic:

```csharp
await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
try
{
    // Operation 1
    // Operation 2
    await transaction.CommitAsync(cancellationToken);
}
catch
{
    await transaction.RollbackAsync(cancellationToken);
    throw;
}
```
