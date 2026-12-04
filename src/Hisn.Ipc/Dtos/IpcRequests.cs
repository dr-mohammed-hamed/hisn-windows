using Hisn.Core.Models;

namespace Hisn.Ipc.Dtos;

public sealed record PingRequest();

public sealed record GetSnapshotRequest();

public sealed record UpdatePolicyRequest(
    DevicePolicyBundle Policy,
    ProtectionTransitionToken? TransitionToken);

public sealed record TriggerEmergencyRollbackRequest(
    string AdminReason,
    ProtectionTransitionToken? TransitionToken);

public sealed record GetGuardianStatusRequest();

public sealed record SetGuardianLockRequest(
    string? NewPin,
    int CooldownMinutes,
    string? CurrentPin,
    ProtectionTransitionToken? TransitionToken = null);

public sealed record SetGuardianLockResultDto(
    bool Success,
    string Status,
    string? ErrorMessage);

public sealed record RequestUnlockTokenRequest(
    string? Pin,
    string Reason);

public sealed record GetUninstallStatusRequest();

public sealed record RequestUninstallRequest(string Reason, string? Pin = null);

public sealed record CancelUninstallRequest();

public sealed record ExportDiagnosticsRequest(
    string OutputDirectory);

public sealed record GuardianStatusDto(
    bool HasPin,
    int CooldownMinutes,
    bool HasPendingUnlock,
    DateTimeOffset? UnlockAtUtc,
    long RemainingSeconds,
    bool IsReadyToClaim,
    bool ClockTamperDetected);

public sealed record UnlockTokenResultDto(
    bool Success,
    string Status,
    string? ErrorMessage,
    ProtectionTransitionToken? Token,
    long RemainingSeconds);

public sealed record DiagnosticsExportResultDto(
    bool Success,
    string? ZipFilePath,
    string? ErrorMessage);
