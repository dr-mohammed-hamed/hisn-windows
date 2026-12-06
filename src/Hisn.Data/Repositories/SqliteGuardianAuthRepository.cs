using System.Globalization;
using Hisn.Data.Database;
using Microsoft.Data.Sqlite;

namespace Hisn.Data.Repositories;

public sealed class SqliteGuardianAuthRepository : IGuardianAuthRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteGuardianAuthRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<GuardianLockSettings> GetLockSettingsAsync(CancellationToken ct = default)
    {
        var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = @"
                    SELECT pin_hash_b64, pin_salt_b64, cooldown_minutes, updated_at_utc,
                           failed_pin_attempts, pin_lockout_until_utc, pin_lockout_until_uptime_ms,
                           lock_mode, key_id, state_epoch, hmac_signature_b64, last_trusted_utc_watermark
                    FROM guardian_auth
                    WHERE id = 1
                    LIMIT 1;
                ";

                var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var pinHash = reader.IsDBNull(0) ? null : reader.GetString(0);
                        var pinSalt = reader.IsDBNull(1) ? null : reader.GetString(1);
                        var cooldown = reader.GetInt32(2);
                        var updatedStr = reader.GetString(3);
                        var updated = DateTimeOffset.TryParse(updatedStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                            ? parsed
                            : DateTimeOffset.UtcNow;
                        var failedAttempts = reader.IsDBNull(4) ? 0 : reader.GetInt32(4);
                        DateTimeOffset? lockoutUntilUtc = null;
                        if (!reader.IsDBNull(5) && DateTimeOffset.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedLockout))
                        {
                            lockoutUntilUtc = parsedLockout;
                        }
                        var lockoutUntilUptimeMs = reader.IsDBNull(6) ? 0L : reader.GetInt64(6);
                        var lockMode = reader.IsDBNull(7) ? 0 : reader.GetInt32(7);
                        var keyId = reader.IsDBNull(8) ? null : reader.GetString(8);
                        var stateEpoch = reader.IsDBNull(9) ? 0L : reader.GetInt64(9);
                        var hmacSignature = reader.IsDBNull(10) ? null : reader.GetString(10);
                        DateTimeOffset? lastTrustedUtcWatermark = null;
                        if (!reader.IsDBNull(11) && DateTimeOffset.TryParse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedWatermark))
                        {
                            lastTrustedUtcWatermark = parsedWatermark;
                        }

                        var hasPin = !string.IsNullOrWhiteSpace(pinHash) && !string.IsNullOrWhiteSpace(pinSalt);
                        return new GuardianLockSettings(
                            hasPin,
                            pinHash,
                            pinSalt,
                            cooldown,
                            updated,
                            failedAttempts,
                            lockoutUntilUtc,
                            lockoutUntilUptimeMs,
                            lockMode,
                            keyId,
                            stateEpoch,
                            hmacSignature,
                            lastTrustedUtcWatermark);
                    }
                }
            }
        }

        return new GuardianLockSettings(
            HasPin: false,
            PinHashBase64: null,
            PinSaltBase64: null,
            CooldownMinutes: 0,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    public async Task SaveLockSettingsAsync(GuardianLockSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = @"
                    INSERT INTO guardian_auth (
                        id, pin_hash_b64, pin_salt_b64, cooldown_minutes, updated_at_utc,
                        failed_pin_attempts, pin_lockout_until_utc, pin_lockout_until_uptime_ms,
                        lock_mode, key_id, state_epoch, hmac_signature_b64, last_trusted_utc_watermark)
                    VALUES (
                        1, $pinHash, $pinSalt, $cooldown, $updatedAt,
                        $failedPinAttempts, $pinLockoutUntilUtc, $pinLockoutUntilUptimeMs,
                        $lockMode, $keyId, $stateEpoch, $hmacSignature, $lastTrustedUtcWatermark)
                    ON CONFLICT(id) DO UPDATE SET
                        pin_hash_b64 = excluded.pin_hash_b64,
                        pin_salt_b64 = excluded.pin_salt_b64,
                        cooldown_minutes = excluded.cooldown_minutes,
                        updated_at_utc = excluded.updated_at_utc,
                        failed_pin_attempts = excluded.failed_pin_attempts,
                        pin_lockout_until_utc = excluded.pin_lockout_until_utc,
                        pin_lockout_until_uptime_ms = excluded.pin_lockout_until_uptime_ms,
                        lock_mode = excluded.lock_mode,
                        key_id = excluded.key_id,
                        state_epoch = excluded.state_epoch,
                        hmac_signature_b64 = excluded.hmac_signature_b64,
                        last_trusted_utc_watermark = excluded.last_trusted_utc_watermark;
                ";

                command.Parameters.AddWithValue("$pinHash", (object?)settings.PinHashBase64 ?? DBNull.Value);
                command.Parameters.AddWithValue("$pinSalt", (object?)settings.PinSaltBase64 ?? DBNull.Value);
                command.Parameters.AddWithValue("$cooldown", settings.CooldownMinutes);
                command.Parameters.AddWithValue("$updatedAt", settings.UpdatedAtUtc.ToString("O"));
                command.Parameters.AddWithValue("$failedPinAttempts", settings.FailedPinAttempts);
                command.Parameters.AddWithValue("$pinLockoutUntilUtc", (object?)settings.PinLockoutUntilUtc?.ToString("O") ?? DBNull.Value);
                command.Parameters.AddWithValue("$pinLockoutUntilUptimeMs", settings.PinLockoutUntilUptimeMs);
                command.Parameters.AddWithValue("$lockMode", settings.LockMode);
                command.Parameters.AddWithValue("$keyId", (object?)settings.KeyId ?? DBNull.Value);
                command.Parameters.AddWithValue("$stateEpoch", settings.StateEpoch);
                command.Parameters.AddWithValue("$hmacSignature", (object?)settings.HmacSignatureBase64 ?? DBNull.Value);
                command.Parameters.AddWithValue("$lastTrustedUtcWatermark", (object?)settings.LastTrustedUtcWatermark?.ToString("O") ?? DBNull.Value);

                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    public Task<PendingUnlockRequest?> GetActiveUnlockRequestAsync(CancellationToken ct = default) =>
        GetActiveRequestFromTableAsync("unlock_requests", ct);

    public Task SaveUnlockRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) =>
        SaveRequestToTableAsync("unlock_requests", request, ct);

    public Task UpdateUnlockRequestStatusAsync(string id, string status, CancellationToken ct = default) =>
        UpdateRequestStatusInTableAsync("unlock_requests", id, status, ct);

    public Task<PendingUnlockRequest?> GetActiveUninstallRequestAsync(CancellationToken ct = default) =>
        GetActiveRequestFromTableAsync("uninstall_requests", ct);

    public Task SaveUninstallRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) =>
        SaveRequestToTableAsync("uninstall_requests", request, ct);

    public Task UpdateUninstallRequestStatusAsync(string id, string status, CancellationToken ct = default) =>
        UpdateRequestStatusInTableAsync("uninstall_requests", id, status, ct);

    public Task<PendingUnlockRequest?> GetActiveEmergencyResetRequestAsync(CancellationToken ct = default) =>
        GetActiveRequestFromTableAsync("emergency_reset_requests", ct);

    public Task SaveEmergencyResetRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) =>
        SaveRequestToTableAsync("emergency_reset_requests", request, ct);

    public Task UpdateEmergencyResetRequestStatusAsync(string id, string status, CancellationToken ct = default) =>
        UpdateRequestStatusInTableAsync("emergency_reset_requests", id, status, ct);

    private static string ValidateRequestTableName(string tableName) => tableName switch
    {
        "unlock_requests" or "uninstall_requests" or "emergency_reset_requests" => tableName,
        _ => throw new ArgumentOutOfRangeException(nameof(tableName), tableName, "Unsupported request table name.")
    };

    private async Task<PendingUnlockRequest?> GetActiveRequestFromTableAsync(string tableName, CancellationToken ct)
    {
        var safeTable = ValidateRequestTableName(tableName);
        var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = $@"
                    SELECT id, requested_at_utc, unlock_at_utc, requested_uptime_ms, required_wait_ms, reason, status,
                           requested_with_network_time, reboot_observed
                    FROM {safeTable}
                    WHERE status = 'Pending'
                    ORDER BY requested_at_utc DESC
                    LIMIT 1;
                ";

                var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        return null;
                    }

                    var id = reader.GetString(0);
                    if (!DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var requestedAt))
                    {
                        throw new FormatException($"Invalid requested_at_utc timestamp in '{safeTable}' for request '{id}'.");
                    }

                    if (!DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var unlockAt))
                    {
                        throw new FormatException($"Invalid unlock_at_utc timestamp in '{safeTable}' for request '{id}'.");
                    }
                    var requestedUptimeMs = reader.GetInt64(3);
                    var requiredWaitMs = reader.GetInt64(4);
                    var reason = reader.GetString(5);
                    var status = reader.GetString(6);
                    var requestedWithNetworkTime = !reader.IsDBNull(7) && reader.GetInt64(7) != 0;
                    var rebootObserved = !reader.IsDBNull(8) && reader.GetInt64(8) != 0;

                    return new PendingUnlockRequest(
                        id,
                        requestedAt,
                        unlockAt,
                        requestedUptimeMs,
                        requiredWaitMs,
                        reason,
                        status,
                        requestedWithNetworkTime,
                        rebootObserved);
                }
            }
        }
    }

    private async Task SaveRequestToTableAsync(string tableName, PendingUnlockRequest request, CancellationToken ct)
    {
        var safeTable = ValidateRequestTableName(tableName);
        ArgumentNullException.ThrowIfNull(request);

        var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                try
                {
                    if (string.Equals(request.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                    {
                        var cancelCmd = connection.CreateCommand();
                        await using (cancelCmd.ConfigureAwait(false))
                        {
                            cancelCmd.Transaction = transaction;
                            cancelCmd.CommandText = $@"
                                UPDATE {safeTable}
                                SET status = 'Cancelled'
                                WHERE status = 'Pending' AND id <> $id;
                            ";
                            cancelCmd.Parameters.AddWithValue("$id", request.Id);
                            await cancelCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                    }

                    var command = connection.CreateCommand();
                    await using (command.ConfigureAwait(false))
                    {
                        command.Transaction = transaction;
                        command.CommandText = $@"
                            INSERT OR REPLACE INTO {safeTable}
                                (id, requested_at_utc, unlock_at_utc, requested_uptime_ms, required_wait_ms, reason, status,
                                 requested_with_network_time, reboot_observed)
                            VALUES
                                ($id, $requestedAt, $unlockAt, $requestedUptimeMs, $requiredWaitMs, $reason, $status,
                                 $requestedWithNetworkTime, $rebootObserved);
                        ";

                        command.Parameters.AddWithValue("$id", request.Id);
                        command.Parameters.AddWithValue("$requestedAt", request.RequestedAtUtc.ToString("O"));
                        command.Parameters.AddWithValue("$unlockAt", request.UnlockAtUtc.ToString("O"));
                        command.Parameters.AddWithValue("$requestedUptimeMs", request.RequestedUptimeMs);
                        command.Parameters.AddWithValue("$requiredWaitMs", request.RequiredWaitMs);
                        command.Parameters.AddWithValue("$reason", request.Reason);
                        command.Parameters.AddWithValue("$status", request.Status);
                        command.Parameters.AddWithValue("$requestedWithNetworkTime", request.RequestedWithNetworkTime ? 1 : 0);
                        command.Parameters.AddWithValue("$rebootObserved", request.RebootObserved ? 1 : 0);

                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
        }
    }

    private async Task UpdateRequestStatusInTableAsync(string tableName, string id, string status, CancellationToken ct)
    {
        var safeTable = ValidateRequestTableName(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(status);

        var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = $@"
                    UPDATE {safeTable}
                    SET status = $status
                    WHERE id = $id;
                ";

                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$status", status);

                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
