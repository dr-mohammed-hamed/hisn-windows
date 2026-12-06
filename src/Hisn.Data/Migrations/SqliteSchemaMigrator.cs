using System.Globalization;
using Hisn.Data.Database;
using Microsoft.Data.Sqlite;

namespace Hisn.Data.Migrations;

public sealed class SqliteSchemaMigrator : ISchemaMigrator, IDisposable
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _migrateLock = new(1, 1);

    public SqliteSchemaMigrator(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public int TargetVersion => 6;

    public async Task<int> GetCurrentVersionAsync(CancellationToken cancellationToken = default)
    {
        var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await GetCurrentVersionInternalAsync(connection, transaction: null, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<int> GetCurrentVersionInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var checkTableCmd = connection.CreateCommand();
        await using (checkTableCmd.ConfigureAwait(false))
        {
            checkTableCmd.Transaction = transaction;
            checkTableCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='schema_migrations';";
            var scalarResult = await checkTableCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var tableExists = scalarResult is not null && Convert.ToInt64(scalarResult, CultureInfo.InvariantCulture) > 0;

            if (!tableExists)
            {
                return 0;
            }
        }

        var versionCmd = connection.CreateCommand();
        await using (versionCmd.ConfigureAwait(false))
        {
            versionCmd.Transaction = transaction;
            versionCmd.CommandText = "SELECT IFNULL(MAX(version), 0) FROM schema_migrations;";
            var versionResult = await versionCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (versionResult is null)
            {
                return 0;
            }

            return Convert.ToInt32(versionResult, CultureInfo.InvariantCulture);
        }
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await _migrateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    try
                    {
                        var currentVersion = await GetCurrentVersionInternalAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                        if (currentVersion >= TargetVersion)
                        {
                            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                            return;
                        }

                        if (currentVersion < 1)
                        {
                            await ApplyMigrationV1Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        if (currentVersion < 2)
                        {
                            await ApplyMigrationV2Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        if (currentVersion < 3)
                        {
                            await ApplyMigrationV3Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        if (currentVersion < 4)
                        {
                            await ApplyMigrationV4Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        if (currentVersion < 5)
                        {
                            await ApplyMigrationV5Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        if (currentVersion < 6)
                        {
                            await ApplyMigrationV6Async(connection, transaction, cancellationToken).ConfigureAwait(false);
                        }

                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                }
            }
        }
        finally
        {
            _migrateLock.Release();
        }
    }

    public void Dispose()
    {
        _migrateLock.Dispose();
    }

    private static async Task ApplyMigrationV1Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v1Sql = @"
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                applied_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS device_policies (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                raw_json TEXT NOT NULL,
                version INTEGER NOT NULL,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS diagnostic_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                severity TEXT NOT NULL,
                source TEXT NOT NULL,
                message TEXT NOT NULL,
                metadata_json TEXT
            );

            CREATE TABLE IF NOT EXISTS in_app_notifications (
                id TEXT PRIMARY KEY,
                created_at_utc TEXT NOT NULL,
                title TEXT NOT NULL,
                body TEXT NOT NULL,
                is_read INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS partners (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                email TEXT NOT NULL,
                role TEXT NOT NULL,
                paired_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS pending_approvals (
                id TEXT PRIMARY KEY,
                requested_at_utc TEXT NOT NULL,
                action_type TEXT NOT NULL,
                status TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS waqfa_sessions (
                id TEXT PRIMARY KEY,
                started_at_utc TEXT NOT NULL,
                ended_at_utc TEXT,
                duration_seconds INTEGER NOT NULL,
                completed INTEGER NOT NULL
            );

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (1, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v1Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV2Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v2Sql = @"
            CREATE TABLE IF NOT EXISTS guardian_auth (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                pin_hash_b64 TEXT,
                pin_salt_b64 TEXT,
                cooldown_minutes INTEGER NOT NULL DEFAULT 0,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS unlock_requests (
                id TEXT PRIMARY KEY,
                requested_at_utc TEXT NOT NULL,
                unlock_at_utc TEXT NOT NULL,
                requested_uptime_ms INTEGER NOT NULL,
                required_wait_ms INTEGER NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL
            );

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (2, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v2Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV3Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v3Sql = @"
            UPDATE unlock_requests
            SET status = 'Cancelled'
            WHERE status = 'Pending'
              AND id NOT IN (
                  SELECT id FROM unlock_requests
                  WHERE status = 'Pending'
                  ORDER BY requested_at_utc DESC
                  LIMIT 1
              );

            CREATE UNIQUE INDEX IF NOT EXISTS idx_unlock_requests_single_pending
                ON unlock_requests (status)
                WHERE status = 'Pending';

            ALTER TABLE guardian_auth ADD COLUMN failed_pin_attempts INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE guardian_auth ADD COLUMN pin_lockout_until_utc TEXT;
            ALTER TABLE guardian_auth ADD COLUMN pin_lockout_until_uptime_ms INTEGER NOT NULL DEFAULT 0;

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (3, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v3Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV4Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v4Sql = @"
            CREATE TABLE IF NOT EXISTS uninstall_requests (
                id TEXT PRIMARY KEY,
                requested_at_utc TEXT NOT NULL,
                unlock_at_utc TEXT NOT NULL,
                requested_uptime_ms INTEGER NOT NULL,
                required_wait_ms INTEGER NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_uninstall_requests_single_pending
                ON uninstall_requests(status)
                WHERE status = 'Pending';

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (4, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v4Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV5Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v5Sql = @"
            ALTER TABLE unlock_requests ADD COLUMN requested_with_network_time INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE unlock_requests ADD COLUMN reboot_observed INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE uninstall_requests ADD COLUMN requested_with_network_time INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE uninstall_requests ADD COLUMN reboot_observed INTEGER NOT NULL DEFAULT 0;

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (5, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v5Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV6Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string v6Sql = @"
            ALTER TABLE guardian_auth ADD COLUMN lock_mode INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE guardian_auth ADD COLUMN key_id TEXT;
            ALTER TABLE guardian_auth ADD COLUMN state_epoch INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE guardian_auth ADD COLUMN hmac_signature_b64 TEXT;
            ALTER TABLE guardian_auth ADD COLUMN last_trusted_utc_watermark TEXT;

            CREATE TABLE IF NOT EXISTS emergency_reset_requests (
                id TEXT PRIMARY KEY,
                requested_at_utc TEXT NOT NULL,
                unlock_at_utc TEXT NOT NULL,
                requested_uptime_ms INTEGER NOT NULL,
                required_wait_ms INTEGER NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL,
                requested_with_network_time INTEGER NOT NULL DEFAULT 0,
                reboot_observed INTEGER NOT NULL DEFAULT 0
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_emergency_reset_requests_single_pending
                ON emergency_reset_requests(status)
                WHERE status = 'Pending';

            INSERT OR REPLACE INTO schema_migrations (version, applied_at_utc)
            VALUES (6, $appliedAt);
        ";

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = v6Sql;
            command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
