using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public sealed record LockStateAnchorSnapshot(
    SelfControlLockMode LockMode,
    string? KeyId,
    string? KeyHashBase64,
    string? KeySaltBase64,
    long StateEpoch,
    bool HasPendingEmergencyReset,
    DateTimeOffset? EmergencyResetUnlockAtUtc,
    DateTimeOffset? LastTrustedUtcWatermark,
    DateTimeOffset UpdatedAtUtc,
    int CooldownMinutes = 0,
    DateTimeOffset? PendingUnlockAtUtc = null);

public interface ISafeLockStateAnchorGateway
{
    byte[] ProtectBytes(byte[] plainBytes, string purpose);
    byte[]? UnprotectBytes(byte[] protectedBytes, string purpose);
    Task<LockStateAnchorSnapshot?> ReadAnchorAsync(CancellationToken cancellationToken = default);
    Task<ShieldResult> WriteAnchorAsync(LockStateAnchorSnapshot snapshot, CancellationToken cancellationToken = default);
    Task<ShieldResult> EnforceAnchorAclAsync(CancellationToken cancellationToken = default);
    Task<ShieldResult> DeleteAnchorForAuthorizedUninstallAsync(CancellationToken cancellationToken = default);
}
