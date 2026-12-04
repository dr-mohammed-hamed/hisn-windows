namespace Hisn.Data.Repositories;

public sealed record GuardianLockSettings(
    bool HasPin,
    string? PinHashBase64,
    string? PinSaltBase64,
    int CooldownMinutes,
    DateTimeOffset UpdatedAtUtc,
    int FailedPinAttempts = 0,
    DateTimeOffset? PinLockoutUntilUtc = null,
    long PinLockoutUntilUptimeMs = 0);

public sealed record PendingUnlockRequest(
    string Id,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset UnlockAtUtc,
    long RequestedUptimeMs,
    long RequiredWaitMs,
    string Reason,
    string Status,
    bool RequestedWithNetworkTime = false,
    bool RebootObserved = false);

public interface IGuardianAuthRepository
{
    Task<GuardianLockSettings> GetLockSettingsAsync(CancellationToken ct = default);

    Task SaveLockSettingsAsync(GuardianLockSettings settings, CancellationToken ct = default);

    Task<PendingUnlockRequest?> GetActiveUnlockRequestAsync(CancellationToken ct = default);

    Task SaveUnlockRequestAsync(PendingUnlockRequest request, CancellationToken ct = default);

    Task UpdateUnlockRequestStatusAsync(string id, string status, CancellationToken ct = default);

    Task<PendingUnlockRequest?> GetActiveUninstallRequestAsync(CancellationToken ct = default);

    Task SaveUninstallRequestAsync(PendingUnlockRequest request, CancellationToken ct = default);

    Task UpdateUninstallRequestStatusAsync(string id, string status, CancellationToken ct = default);
}
