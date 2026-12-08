using System.Security.Cryptography;
using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Core.Security;
using Hisn.Data.Repositories;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Service.Services;

public sealed class GuardianLockService : IDisposable
{
    public const int MandatoryEmergencyResetDelayHours = 24;
    public const long MandatoryEmergencyResetDelayMs = MandatoryEmergencyResetDelayHours * 60L * 60L * 1000L; // 86_400_000 ms
    public const int KeyAuthorizedUninstallDelayHours = 24;
    public const long KeyAuthorizedUninstallDelayMs = KeyAuthorizedUninstallDelayHours * 60L * 60L * 1000L; // 86_400_000 ms
    public const int MandatoryUninstallDelayHours = 48;
    public const long MandatoryUninstallDelayMs = MandatoryUninstallDelayHours * 60L * 60L * 1000L; // 172_800_000 ms

    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;
    private const int Pbkdf2Iterations = 100_000;
    private const int MaxFailedAttemptsBeforeLockout = 5;
    private static readonly TimeSpan BaseLockoutDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxLockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan OfflineWatermarkSkewTolerance = TimeSpan.FromMinutes(10);

    private readonly IGuardianAuthRepository _authRepository;
    private readonly IProtectionTransitionGuard _transitionGuard;
    private readonly ITrustedTimeProvider _trustedTimeProvider;
    private readonly IBlackBoxRecorder _recorder;
    private readonly ISafeLockStateAnchorGateway? _anchorGateway;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    private volatile bool _replayTamperDetected;

    public bool ReplayTamperDetected => _replayTamperDetected;

    public GuardianLockService(
        IGuardianAuthRepository authRepository,
        IProtectionTransitionGuard transitionGuard,
        ITrustedTimeProvider trustedTimeProvider,
        IBlackBoxRecorder recorder,
        ISafeLockStateAnchorGateway? anchorGateway = null)
    {
        _authRepository = authRepository ?? throw new ArgumentNullException(nameof(authRepository));
        _transitionGuard = transitionGuard ?? throw new ArgumentNullException(nameof(transitionGuard));
        _trustedTimeProvider = trustedTimeProvider ?? throw new ArgumentNullException(nameof(trustedTimeProvider));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _anchorGateway = anchorGateway;
    }

    public async Task ReconcileStateWithAnchorAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_anchorGateway is null)
            {
                return;
            }

            var db = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var anchor = await _anchorGateway.ReadAnchorAsync(ct).ConfigureAwait(false);

            var dbMode = NormalizeLockMode(db);
            var hmacValid = db.StateEpoch == 0 ||
                            _transitionGuard.VerifyDataHmacBase64(
                                BuildSettingsHmacPayload(dbMode, db.KeyId, db.PinHashBase64, db.PinSaltBase64, db.StateEpoch),
                                db.HmacSignatureBase64);

            if (anchor is not null)
            {
                var isRollback = anchor.StateEpoch > db.StateEpoch ||
                                 (anchor.LockMode != SelfControlLockMode.Off && dbMode == SelfControlLockMode.Off) ||
                                 !hmacValid;

                if (isRollback)
                {
                    _replayTamperDetected = true;
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Replay or database rollback detected; restored stricter lock state from protected anchor.",
                        cancellationToken: ct).ConfigureAwait(false);

                    var restoredEpoch = Math.Max(anchor.StateEpoch, db.StateEpoch) + 1;
                    var restoredHmac = _transitionGuard.ComputeDataHmacBase64(
                        BuildSettingsHmacPayload(anchor.LockMode, anchor.KeyId, anchor.KeyHashBase64, anchor.KeySaltBase64, restoredEpoch));

                    var restored = db with
                    {
                        HasPin = anchor.LockMode == SelfControlLockMode.KeyFile,
                        PinHashBase64 = anchor.KeyHashBase64,
                        PinSaltBase64 = anchor.KeySaltBase64,
                        CooldownMinutes = Math.Clamp(anchor.CooldownMinutes, 0, 1440),
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                        LockMode = (int)anchor.LockMode,
                        KeyId = anchor.KeyId,
                        StateEpoch = restoredEpoch,
                        HmacSignatureBase64 = restoredHmac,
                        LastTrustedUtcWatermark = MaxDateTimeOffset(db.LastTrustedUtcWatermark, anchor.LastTrustedUtcWatermark)
                    };

                    await _authRepository.SaveLockSettingsAsync(restored, ct).ConfigureAwait(false);

                    if (anchor.PendingUnlockAtUtc is { } pendingUnlockAtUtc)
                    {
                        var existingUnlock = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);
                        if (existingUnlock is null)
                        {
                            var cooldownWaitMs = Math.Max(0L, restored.CooldownMinutes * 60_000L);
                            var recreatedUnlock = new PendingUnlockRequest(
                                Id: Guid.NewGuid().ToString("N"),
                                RequestedAtUtc: pendingUnlockAtUtc.AddMinutes(-restored.CooldownMinutes),
                                UnlockAtUtc: pendingUnlockAtUtc,
                                RequestedUptimeMs: Environment.TickCount64,
                                RequiredWaitMs: cooldownWaitMs,
                                Reason: "Restored cooldown from protected lock state anchor",
                                Status: "Pending",
                                RequestedWithNetworkTime: true);
                            await _authRepository.SaveUnlockRequestAsync(recreatedUnlock, ct).ConfigureAwait(false);
                        }
                    }

                    if (anchor.HasPendingEmergencyReset && anchor.EmergencyResetUnlockAtUtc is { } unlockAtUtc)
                    {
                        var existingReset = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
                        if (existingReset is null)
                        {
                            var recreated = new PendingUnlockRequest(
                                Id: Guid.NewGuid().ToString("N"),
                                RequestedAtUtc: unlockAtUtc.AddHours(-MandatoryEmergencyResetDelayHours),
                                UnlockAtUtc: unlockAtUtc,
                                RequestedUptimeMs: Environment.TickCount64,
                                RequiredWaitMs: MandatoryEmergencyResetDelayMs,
                                Reason: "Restored from protected lock state anchor",
                                Status: "Pending",
                                RequestedWithNetworkTime: true);
                            await _authRepository.SaveEmergencyResetRequestAsync(recreated, ct).ConfigureAwait(false);
                        }
                    }

                    await SyncAnchorAsync(restored, ct).ConfigureAwait(false);
                }
            }
            else if (db.StateEpoch > 0 || dbMode != SelfControlLockMode.Off)
            {
                if (dbMode != SelfControlLockMode.Off)
                {
                    _replayTamperDetected = true;
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Protected lock state anchor was missing; restored anchor from database.",
                        cancellationToken: ct).ConfigureAwait(false);
                }

                await SyncAnchorAsync(db, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public Task<SetGuardianLockResultDto> EnableSelfControlLockAsync(
        SelfControlLockMode mode,
        string? keyFileContent,
        CancellationToken ct = default) =>
        EnableSelfControlLockAsync(mode, keyFileContent, cooldownMinutes: 0, ct);

    public async Task<SetGuardianLockResultDto> EnableSelfControlLockAsync(
        SelfControlLockMode mode,
        string? keyFileContent,
        int cooldownMinutes,
        CancellationToken ct = default)
    {
        if (cooldownMinutes is < 0 or > 1440)
        {
            return new SetGuardianLockResultDto(false, "InvalidCooldown", "Cooldown must be between 0 and 1440 minutes.");
        }

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (mode == SelfControlLockMode.Off)
            {
                return new SetGuardianLockResultDto(false, "InvalidLockMode", "Specify KeyFile or KeylessEmergencyOnly to enable lock.");
            }

            var existing = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var currentMode = NormalizeLockMode(existing);
            if (currentMode != SelfControlLockMode.Off)
            {
                return new SetGuardianLockResultDto(
                    false,
                    "LockAlreadyActive",
                    "Self-Control Lock is already active. Use DisableOrRotateSelfControlLockAsync to change it.");
            }

            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var watermark = ComputeUpdatedWatermark(existing.LastTrustedUtcWatermark, nowUtc);
            var nextEpoch = existing.StateEpoch + 1;

            string? keyId = null;
            string? keyHashB64 = null;
            string? keySaltB64 = null;

            if (mode == SelfControlLockMode.KeyFile)
            {
                if (!SelfControlKeyFormat.TryParse(keyFileContent, out var parsed, out var errorCode) || parsed is null)
                {
                    return new SetGuardianLockResultDto(false, errorCode ?? "KeyFileInvalidFormat", "A valid .hisnkey file is required.");
                }

                try
                {
                    var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
                    var hash = DeriveSecretHash(parsed.SecretBytes, salt);
                    keyId = parsed.KeyId;
                    keySaltB64 = Convert.ToBase64String(salt);
                    keyHashB64 = Convert.ToBase64String(hash);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(parsed.SecretBytes);
                }
            }

            var hmac = _transitionGuard.ComputeDataHmacBase64(
                BuildSettingsHmacPayload(mode, keyId, keyHashB64, keySaltB64, nextEpoch));

            var updated = new GuardianLockSettings(
                HasPin: mode == SelfControlLockMode.KeyFile,
                PinHashBase64: keyHashB64,
                PinSaltBase64: keySaltB64,
                CooldownMinutes: cooldownMinutes,
                UpdatedAtUtc: nowUtc,
                FailedPinAttempts: 0,
                PinLockoutUntilUtc: null,
                PinLockoutUntilUptimeMs: 0,
                LockMode: (int)mode,
                KeyId: keyId,
                StateEpoch: nextEpoch,
                HmacSignatureBase64: hmac,
                LastTrustedUtcWatermark: watermark);

            await _authRepository.SaveLockSettingsAsync(updated, ct).ConfigureAwait(false);
            await SyncAnchorAsync(updated, ct).ConfigureAwait(false);

            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Info,
                "GuardianLockService",
                $"Self-Control Lock enabled in {mode} mode.",
                cancellationToken: ct).ConfigureAwait(false);

            return new SetGuardianLockResultDto(true, "Saved", null);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SetGuardianLockResultDto> DisableOrRotateSelfControlLockAsync(
        string? currentKeyFileContent,
        SelfControlLockMode nextMode,
        string? nextKeyFileContent,
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var currentMode = NormalizeLockMode(existing);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var nowUptimeMs = Environment.TickCount64;

            if (currentMode == SelfControlLockMode.KeylessEmergencyOnly)
            {
                await _recorder.RecordTamperAttemptAsync(
                    "GuardianLockService",
                    "Rejected direct disable/rotate attempt while KeylessEmergencyOnly mode is active.",
                    cancellationToken: ct).ConfigureAwait(false);
                return new SetGuardianLockResultDto(
                    false,
                    "EmergencyResetRequired",
                    "Keyless mode is active. Complete the 24-hour Emergency Reset to disable or change the lock.");
            }

            if (currentMode == SelfControlLockMode.KeyFile)
            {
                var lockoutSeconds = GetRemainingLockoutSeconds(existing, nowUtc, nowUptimeMs);
                if (lockoutSeconds > 0)
                {
                    return new SetGuardianLockResultDto(
                        false,
                        "KeyLockedOut",
                        $"Too many failed key file attempts. Try again in {lockoutSeconds}s.");
                }

                if (!VerifyKeyFileContent(currentKeyFileContent, existing))
                {
                    await RecordFailedAttemptAsync(existing, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Rejected unauthorized attempt to disable or rotate Self-Control Lock with invalid .hisnkey.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return new SetGuardianLockResultDto(false, "InvalidKeyFile", "The selected .hisnkey file does not match the active lock.");
                }
            }

            string? nextKeyId = null;
            string? nextHashB64 = null;
            string? nextSaltB64 = null;

            if (nextMode == SelfControlLockMode.KeyFile)
            {
                if (!SelfControlKeyFormat.TryParse(nextKeyFileContent, out var parsedNext, out var nextErr) || parsedNext is null)
                {
                    return new SetGuardianLockResultDto(false, nextErr ?? "KeyFileInvalidFormat", "A valid new .hisnkey file is required.");
                }

                try
                {
                    var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
                    var hash = DeriveSecretHash(parsedNext.SecretBytes, salt);
                    nextKeyId = parsedNext.KeyId;
                    nextSaltB64 = Convert.ToBase64String(salt);
                    nextHashB64 = Convert.ToBase64String(hash);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(parsedNext.SecretBytes);
                }
            }

            var pendingReset = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);

            var nextEpoch = existing.StateEpoch + 1;
            var watermark = ComputeUpdatedWatermark(existing.LastTrustedUtcWatermark, nowUtc);
            var hmac = _transitionGuard.ComputeDataHmacBase64(
                BuildSettingsHmacPayload(nextMode, nextKeyId, nextHashB64, nextSaltB64, nextEpoch));

            var updated = new GuardianLockSettings(
                HasPin: nextMode == SelfControlLockMode.KeyFile,
                PinHashBase64: nextHashB64,
                PinSaltBase64: nextSaltB64,
                CooldownMinutes: nextMode == SelfControlLockMode.Off ? 0 : existing.CooldownMinutes,
                UpdatedAtUtc: nowUtc,
                FailedPinAttempts: 0,
                PinLockoutUntilUtc: null,
                PinLockoutUntilUptimeMs: 0,
                LockMode: (int)nextMode,
                KeyId: nextKeyId,
                StateEpoch: nextEpoch,
                HmacSignatureBase64: hmac,
                LastTrustedUtcWatermark: watermark);

            await _authRepository.SaveLockSettingsAsync(updated, ct).ConfigureAwait(false);
            await SyncAnchorAsync(updated, ct, explicitResetOverride: null, clearReset: pendingReset is not null).ConfigureAwait(false);

            if (pendingReset is not null)
            {
                await _authRepository.UpdateEmergencyResetRequestStatusAsync(pendingReset.Id, "Cancelled", CancellationToken.None).ConfigureAwait(false);
            }

            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Info,
                "GuardianLockService",
                $"Self-Control Lock transitioned from {currentMode} to {nextMode}.",
                cancellationToken: ct).ConfigureAwait(false);

            return new SetGuardianLockResultDto(true, "Saved", null);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SetGuardianLockResultDto> RequestEmergencyResetAsync(string reason, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var mode = NormalizeLockMode(settings);
            if (mode == SelfControlLockMode.Off)
            {
                return new SetGuardianLockResultDto(false, "LockNotActive", "Self-Control Lock is already Off.");
            }

            var existing = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return new SetGuardianLockResultDto(true, "EmergencyResetPending", null);
            }

            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var updatedSettings = await AdvanceWatermarkIfNeededAsync(settings, nowUtc, ct).ConfigureAwait(false);

            var safeReason = string.IsNullOrWhiteSpace(reason) ? "User requested 24-hour emergency reset" : reason.Trim();
            var request = new PendingUnlockRequest(
                Id: Guid.NewGuid().ToString("N"),
                RequestedAtUtc: nowUtc,
                UnlockAtUtc: nowUtc.AddMilliseconds(MandatoryEmergencyResetDelayMs),
                RequestedUptimeMs: Environment.TickCount64,
                RequiredWaitMs: MandatoryEmergencyResetDelayMs,
                Reason: safeReason,
                Status: "Pending",
                RequestedWithNetworkTime: _trustedTimeProvider.HasVerifiedNetworkTime);

            await _authRepository.SaveEmergencyResetRequestAsync(request, ct).ConfigureAwait(false);
            await SyncAnchorAsync(updatedSettings, ct, request).ConfigureAwait(false);

            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Warning,
                "GuardianLockService",
                "24-hour Emergency Reset timer started.",
                cancellationToken: ct).ConfigureAwait(false);

            return new SetGuardianLockResultDto(true, "EmergencyResetStarted", null);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SetGuardianLockResultDto> CancelEmergencyResetAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
            if (pending is not null)
            {
                await _authRepository.UpdateEmergencyResetRequestStatusAsync(pending.Id, "Cancelled", ct).ConfigureAwait(false);
                var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
                await SyncAnchorAsync(settings, ct, explicitResetOverride: null, clearReset: true).ConfigureAwait(false);

                await _recorder.RecordEventAsync(
                    DiagnosticSeverity.Info,
                    "GuardianLockService",
                    "Pending 24-hour Emergency Reset was cancelled.",
                    cancellationToken: ct).ConfigureAwait(false);
            }

            return new SetGuardianLockResultDto(true, "Cancelled", null);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SetGuardianLockResultDto> CompleteEmergencyResetAsync(
        SelfControlLockMode nextMode,
        string? newKeyFileContent,
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
            if (pending is null)
            {
                return new SetGuardianLockResultDto(false, "EmergencyResetNotRequested", "No active emergency reset request exists.");
            }

            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            var hasNetworkTime = _trustedTimeProvider.HasVerifiedNetworkTime;
            var nowUptimeMs = Environment.TickCount64;
            pending = await MarkRebootObservedIfNeededAsync(pending, nowUptimeMs, _authRepository.SaveEmergencyResetRequestAsync, ct).ConfigureAwait(false);
            var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, nowUptimeMs, hasNetworkTime);

            if (!hasNetworkTime)
            {
                return new SetGuardianLockResultDto(
                    false,
                    "NetworkTimeRequired",
                    "Internet connection is required to verify trusted network time before completing emergency reset.");
            }

            if (!clockOk)
            {
                await _recorder.RecordTamperAttemptAsync(
                    "GuardianLockService",
                    "Rejected emergency reset completion due to clock tamper detection.",
                    cancellationToken: ct).ConfigureAwait(false);
                return new SetGuardianLockResultDto(
                    false,
                    "ClockTamperDetected",
                    "System clock tampering detected. Restore accurate time and internet connection.");
            }

            if (remainingMs > 0)
            {
                var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);
                return new SetGuardianLockResultDto(
                    false,
                    "EmergencyResetPending",
                    $"24-hour Emergency Reset delay is still active ({remainingSeconds}s remaining).");
            }

            string? nextKeyId = null;
            string? nextHashB64 = null;
            string? nextSaltB64 = null;

            if (nextMode == SelfControlLockMode.KeyFile)
            {
                if (!SelfControlKeyFormat.TryParse(newKeyFileContent, out var parsed, out var errCode) || parsed is null)
                {
                    return new SetGuardianLockResultDto(false, errCode ?? "KeyFileInvalidFormat", "A valid new .hisnkey file is required.");
                }

                try
                {
                    var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
                    var hash = DeriveSecretHash(parsed.SecretBytes, salt);
                    nextKeyId = parsed.KeyId;
                    nextSaltB64 = Convert.ToBase64String(salt);
                    nextHashB64 = Convert.ToBase64String(hash);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(parsed.SecretBytes);
                }
            }

            var nextEpoch = settings.StateEpoch + 1;
            var watermark = ComputeUpdatedWatermark(settings.LastTrustedUtcWatermark, nowUtc);
            var hmac = _transitionGuard.ComputeDataHmacBase64(
                BuildSettingsHmacPayload(nextMode, nextKeyId, nextHashB64, nextSaltB64, nextEpoch));

            var updated = new GuardianLockSettings(
                HasPin: nextMode == SelfControlLockMode.KeyFile,
                PinHashBase64: nextHashB64,
                PinSaltBase64: nextSaltB64,
                CooldownMinutes: nextMode == SelfControlLockMode.Off ? 0 : settings.CooldownMinutes,
                UpdatedAtUtc: nowUtc,
                FailedPinAttempts: 0,
                PinLockoutUntilUtc: null,
                PinLockoutUntilUptimeMs: 0,
                LockMode: (int)nextMode,
                KeyId: nextKeyId,
                StateEpoch: nextEpoch,
                HmacSignatureBase64: hmac,
                LastTrustedUtcWatermark: watermark);

            await _authRepository.SaveLockSettingsAsync(updated, ct).ConfigureAwait(false);
            await SyncAnchorAsync(updated, ct, explicitResetOverride: null, clearReset: true).ConfigureAwait(false);
            await _authRepository.UpdateEmergencyResetRequestStatusAsync(pending.Id, "Completed", CancellationToken.None).ConfigureAwait(false);

            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Warning,
                "GuardianLockService",
                $"24-hour Emergency Reset completed; lock transitioned to {nextMode}.",
                cancellationToken: ct).ConfigureAwait(false);

            return new SetGuardianLockResultDto(true, "Completed", null);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<SetGuardianLockResultDto> SetGuardianLockAsync(
        string? newPin,
        int cooldownMinutes,
        string? currentPin,
        ProtectionTransitionToken? transitionToken = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPin))
        {
            return await DisableOrRotateSelfControlLockAsync(currentPin, SelfControlLockMode.Off, null, ct).ConfigureAwait(false);
        }

        return await EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, newPin, cooldownMinutes, ct).ConfigureAwait(false);
    }

    public async Task<(SelfControlLockMode Mode, string? KeyId, PendingUnlockRequest? EmergencyReset, long EmergencyRemainingMs, bool ClockOk, bool HasNetworkTime)> GetSelfControlStateSnapshotAsync(
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var mode = NormalizeLockMode(settings);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            var hasNetworkTime = _trustedTimeProvider.HasVerifiedNetworkTime;
            var emergencyReset = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
            long remainingMs = 0;

            if (emergencyReset is not null)
            {
                var nowUptimeMs = Environment.TickCount64;
                emergencyReset = await MarkRebootObservedIfNeededAsync(
                    emergencyReset,
                    nowUptimeMs,
                    _authRepository.SaveEmergencyResetRequestAsync,
                    ct).ConfigureAwait(false);
                remainingMs = ComputeRemainingMilliseconds(emergencyReset, nowUtc, nowUptimeMs, hasNetworkTime);
            }

            return (mode, settings.KeyId, emergencyReset, remainingMs, clockOk, hasNetworkTime);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<GuardianStatusDto> GetUnlockStatusAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var pending = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);
            var emergencyReset = await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            var hasNetworkTime = _trustedTimeProvider.HasVerifiedNetworkTime;
            await AdvanceWatermarkIfNeededAsync(settings, nowUtc, ct).ConfigureAwait(false);

            var mode = NormalizeLockMode(settings);
            var nowUptimeMs = Environment.TickCount64;

            long emergencyRemainingSeconds = 0;
            var isEmergencyReady = false;
            if (emergencyReset is not null)
            {
                emergencyReset = await MarkRebootObservedIfNeededAsync(
                    emergencyReset,
                    nowUptimeMs,
                    _authRepository.SaveEmergencyResetRequestAsync,
                    ct).ConfigureAwait(false);
                var emergencyRemainingMs = ComputeRemainingMilliseconds(emergencyReset, nowUtc, nowUptimeMs, hasNetworkTime);
                emergencyRemainingSeconds = (long)Math.Ceiling(emergencyRemainingMs / 1000.0);
                isEmergencyReady = emergencyRemainingMs == 0 && clockOk && hasNetworkTime;
            }

            if (pending is null)
            {
                return new GuardianStatusDto(
                    HasPin: mode == SelfControlLockMode.KeyFile,
                    CooldownMinutes: settings.CooldownMinutes,
                    HasPendingUnlock: false,
                    UnlockAtUtc: null,
                    RemainingSeconds: 0,
                    IsReadyToClaim: false,
                    ClockTamperDetected: !clockOk,
                    LockMode: mode,
                    KeyId: settings.KeyId,
                    HasPendingEmergencyReset: emergencyReset is not null,
                    EmergencyResetUnlockAtUtc: emergencyReset?.UnlockAtUtc,
                    EmergencyResetRemainingSeconds: emergencyRemainingSeconds,
                    IsEmergencyResetReady: isEmergencyReady,
                    ReplayTamperDetected: _replayTamperDetected);
            }

            pending = await MarkRebootObservedIfNeededAsync(pending, nowUptimeMs, _authRepository.SaveUnlockRequestAsync, ct).ConfigureAwait(false);
            var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, nowUptimeMs, hasNetworkTime);
            var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);

            return new GuardianStatusDto(
                HasPin: mode == SelfControlLockMode.KeyFile,
                CooldownMinutes: settings.CooldownMinutes,
                HasPendingUnlock: true,
                UnlockAtUtc: pending.UnlockAtUtc,
                RemainingSeconds: remainingSeconds,
                IsReadyToClaim: remainingMs == 0,
                ClockTamperDetected: !clockOk,
                LockMode: mode,
                KeyId: settings.KeyId,
                HasPendingEmergencyReset: emergencyReset is not null,
                EmergencyResetUnlockAtUtc: emergencyReset?.UnlockAtUtc,
                EmergencyResetRemainingSeconds: emergencyRemainingSeconds,
                IsEmergencyResetReady: isEmergencyReady,
                ReplayTamperDetected: _replayTamperDetected);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UnlockTokenResultDto> RequestOrClaimUnlockAsync(
        string? keyFileContent,
        string reason,
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var mode = NormalizeLockMode(settings);
            var safeReason = string.IsNullOrWhiteSpace(reason) ? "Authorized protection adjustment" : reason.Trim();

            if (mode == SelfControlLockMode.Off)
            {
                var token = _transitionGuard.IssueSignedToken("User", safeReason, TimeSpan.FromMinutes(10));
                return new UnlockTokenResultDto(true, "Granted", null, token, 0);
            }

            if (mode == SelfControlLockMode.KeylessEmergencyOnly)
            {
                return new UnlockTokenResultDto(
                    false,
                    "EmergencyResetRequired",
                    "Keyless Self-Control Lock is active. Complete the 24-hour Emergency Reset in Settings to weaken protection.",
                    null,
                    0);
            }

            if (string.IsNullOrWhiteSpace(keyFileContent))
            {
                return new UnlockTokenResultDto(false, "KeyFileRequired", "Select your .hisnkey file to authorize this change.", null, 0);
            }

            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var nowUptimeMs = Environment.TickCount64;

            var lockoutSeconds = GetRemainingLockoutSeconds(settings, nowUtc, nowUptimeMs);
            if (lockoutSeconds > 0)
            {
                return new UnlockTokenResultDto(
                    false,
                    "KeyLockedOut",
                    $"Too many failed key file attempts. Try again in {lockoutSeconds}s.",
                    null,
                    lockoutSeconds);
            }

            if (VerifyKeyFileContent(keyFileContent, settings))
            {
                if (settings.FailedPinAttempts > 0 || settings.PinLockoutUntilUtc is not null)
                {
                    var resetAttempts = settings with
                    {
                        FailedPinAttempts = 0,
                        PinLockoutUntilUtc = null,
                        PinLockoutUntilUptimeMs = 0,
                        UpdatedAtUtc = nowUtc
                    };
                    await _authRepository.SaveLockSettingsAsync(resetAttempts, ct).ConfigureAwait(false);
                }

                if (settings.CooldownMinutes > 0)
                {
                    var pending = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);
                    var hasNetworkTime = _trustedTimeProvider.HasVerifiedNetworkTime;
                    if (pending is null)
                    {
                        var waitMs = settings.CooldownMinutes * 60_000L;
                        pending = new PendingUnlockRequest(
                            Id: Guid.NewGuid().ToString("N"),
                            RequestedAtUtc: nowUtc,
                            UnlockAtUtc: nowUtc.AddMinutes(settings.CooldownMinutes),
                            RequestedUptimeMs: nowUptimeMs,
                            RequiredWaitMs: waitMs,
                            Reason: safeReason,
                            Status: "Pending",
                            RequestedWithNetworkTime: hasNetworkTime);
                        await _authRepository.SaveUnlockRequestAsync(pending, ct).ConfigureAwait(false);
                        await SyncAnchorAsync(settings, ct).ConfigureAwait(false);

                        return new UnlockTokenResultDto(
                            false,
                            "CooldownPending",
                            $"Cooldown active. Unlock available in {settings.CooldownMinutes} minute(s).",
                            null,
                            settings.CooldownMinutes * 60L);
                    }

                    pending = await MarkRebootObservedIfNeededAsync(pending, nowUptimeMs, _authRepository.SaveUnlockRequestAsync, ct).ConfigureAwait(false);
                    var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, nowUptimeMs, hasNetworkTime);
                    if (remainingMs > 0)
                    {
                        var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);
                        return new UnlockTokenResultDto(
                            false,
                            "CooldownPending",
                            $"Cooldown active. Try again in {remainingSeconds}s.",
                            null,
                            remainingSeconds);
                    }

                    await _authRepository.UpdateUnlockRequestStatusAsync(pending.Id, "Completed", ct).ConfigureAwait(false);
                    await SyncAnchorAsync(settings, ct).ConfigureAwait(false);
                }

                var token = _transitionGuard.IssueSignedToken("SelfControlKey", safeReason, TimeSpan.FromMinutes(10));
                return new UnlockTokenResultDto(true, "Granted", null, token, 0);
            }

            await RecordFailedAttemptAsync(settings, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
            await _recorder.RecordTamperAttemptAsync(
                "GuardianLockService",
                "Invalid .hisnkey file presented during unlock attempt.",
                cancellationToken: ct).ConfigureAwait(false);

            return new UnlockTokenResultDto(false, "InvalidKeyFile", "The selected .hisnkey file does not match the active lock.", null, 0);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UninstallStatusDto> GetUninstallStatusAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var pending = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            await AdvanceWatermarkIfNeededAsync(settings, nowUtc, ct).ConfigureAwait(false);

            if (pending is not null)
            {
                pending = await MarkRebootObservedIfNeededAsync(
                    pending,
                    Environment.TickCount64,
                    _authRepository.SaveUninstallRequestAsync,
                    ct).ConfigureAwait(false);
            }

            return BuildUninstallStatus(pending, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public Task<UninstallStatusDto> RequestUninstallAsync(string reason, CancellationToken ct = default) =>
        RequestUninstallAsync(reason, keyFileContent: null, ct);

    public async Task<UninstallStatusDto> RequestUninstallAsync(string reason, string? keyFileContent, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            settings = await AdvanceWatermarkIfNeededAsync(settings, nowUtc, ct).ConfigureAwait(false);

            var mode = NormalizeLockMode(settings);
            var existing = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);
            var nowUptimeMs = Environment.TickCount64;

            var delayMs = MandatoryUninstallDelayMs;
            var delayHours = MandatoryUninstallDelayHours;
            var usedValidKey = false;

            if (mode == SelfControlLockMode.KeyFile && !string.IsNullOrWhiteSpace(keyFileContent))
            {
                var lockoutSeconds = GetRemainingLockoutSeconds(settings, nowUtc, nowUptimeMs);
                if (lockoutSeconds > 0)
                {
                    return BuildUninstallStatus(existing, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime) with
                    {
                        ErrorCode = "KeyLockedOut",
                        ErrorMessage = $"Too many failed key file attempts. Try again in {lockoutSeconds}s."
                    };
                }

                if (!VerifyKeyFileContent(keyFileContent, settings))
                {
                    await RecordFailedAttemptAsync(settings, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Rejected key-accelerated uninstall request due to invalid .hisnkey file.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return BuildUninstallStatus(existing, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime) with
                    {
                        ErrorCode = "InvalidKeyFile",
                        ErrorMessage = "The selected .hisnkey file does not match the active lock."
                    };
                }

                if (settings.FailedPinAttempts > 0 || settings.PinLockoutUntilUtc is not null)
                {
                    await _authRepository.SaveLockSettingsAsync(
                        settings with { FailedPinAttempts = 0, PinLockoutUntilUtc = null, PinLockoutUntilUptimeMs = 0, UpdatedAtUtc = nowUtc },
                        ct).ConfigureAwait(false);
                }

                delayMs = KeyAuthorizedUninstallDelayMs;
                delayHours = KeyAuthorizedUninstallDelayHours;
                usedValidKey = true;
            }

            if (existing is not null)
            {
                existing = await MarkRebootObservedIfNeededAsync(
                    existing,
                    nowUptimeMs,
                    _authRepository.SaveUninstallRequestAsync,
                    ct).ConfigureAwait(false);

                if (usedValidKey && existing.RequiredWaitMs > KeyAuthorizedUninstallDelayMs)
                {
                    var upgraded = existing with
                    {
                        RequiredWaitMs = KeyAuthorizedUninstallDelayMs,
                        UnlockAtUtc = existing.RequestedAtUtc.AddHours(KeyAuthorizedUninstallDelayHours)
                    };
                    await _authRepository.SaveUninstallRequestAsync(upgraded, ct).ConfigureAwait(false);
                    await _recorder.RecordEventAsync(
                        DiagnosticSeverity.Warning,
                        "GuardianLockService",
                        "Pending 48-hour uninstall timer upgraded to 24 hours via valid .hisnkey.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return BuildUninstallStatus(upgraded, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
                }

                return BuildUninstallStatus(existing, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
            }

            var safeReason = string.IsNullOrWhiteSpace(reason) ? "User requested uninstall" : reason.Trim();
            var newRequest = new PendingUnlockRequest(
                Id: Guid.NewGuid().ToString("N"),
                RequestedAtUtc: nowUtc,
                UnlockAtUtc: nowUtc.AddMilliseconds(delayMs),
                RequestedUptimeMs: nowUptimeMs,
                RequiredWaitMs: delayMs,
                Reason: safeReason,
                Status: "Pending",
                RequestedWithNetworkTime: _trustedTimeProvider.HasVerifiedNetworkTime);

            await _authRepository.SaveUninstallRequestAsync(newRequest, ct).ConfigureAwait(false);
            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Warning,
                "GuardianLockService",
                $"{delayHours}-hour mandatory uninstall delay started.",
                cancellationToken: ct).ConfigureAwait(false);

            return BuildUninstallStatus(newRequest, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UninstallStatusDto> CancelUninstallAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);
            if (pending is not null)
            {
                await _authRepository.UpdateUninstallRequestStatusAsync(pending.Id, "Cancelled", ct).ConfigureAwait(false);
                await _recorder.RecordEventAsync(
                    DiagnosticSeverity.Info,
                    "GuardianLockService",
                    "Pending uninstall request was cancelled.",
                    cancellationToken: ct).ConfigureAwait(false);
            }

            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
            return BuildUninstallStatus(null, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UnlockTokenResultDto> VerifyUninstallAuthorizationAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await EvaluateUninstallAuthorizationCoreAsync(consumeRequest: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UnlockTokenResultDto> TryClaimUninstallAuthorizationAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await EvaluateUninstallAuthorizationCoreAsync(consumeRequest: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task<UnlockTokenResultDto> EvaluateUninstallAuthorizationCoreAsync(bool consumeRequest, CancellationToken ct)
    {
        var pending = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);
        if (pending is null)
        {
            return new UnlockTokenResultDto(
                false,
                "UninstallNotRequested",
                "No uninstall request exists. Start an uninstall request in Hisn Settings first.",
                null,
                MandatoryUninstallDelayHours * 3600L);
        }

        var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
        var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
        var clockOk = await EvaluateClockIntegrityAsync(settings, nowUtc, ct).ConfigureAwait(false);
        var hasNetworkTime = _trustedTimeProvider.HasVerifiedNetworkTime;
        var nowUptimeMs = Environment.TickCount64;
        pending = await MarkRebootObservedIfNeededAsync(pending, nowUptimeMs, _authRepository.SaveUninstallRequestAsync, ct).ConfigureAwait(false);
        var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, nowUptimeMs, hasNetworkTime);

        if (!hasNetworkTime)
        {
            await _recorder.RecordTamperAttemptAsync(
                "GuardianLockService",
                "Rejected uninstall claim because trusted network time could not be verified (offline).",
                cancellationToken: ct).ConfigureAwait(false);
            return new UnlockTokenResultDto(
                false,
                "NetworkTimeRequired",
                "Internet connection is required to verify trusted network time before uninstalling.",
                null,
                Math.Max(1L, (long)Math.Ceiling(remainingMs / 1000.0)));
        }

        if (!clockOk)
        {
            await _recorder.RecordTamperAttemptAsync(
                "GuardianLockService",
                "Rejected uninstall claim due to system clock integrity failure.",
                cancellationToken: ct).ConfigureAwait(false);
            return new UnlockTokenResultDto(
                false,
                "ClockTamperDetected",
                "System clock tampering detected. Restore accurate time and internet connection.",
                null,
                Math.Max(1L, (long)Math.Ceiling(remainingMs / 1000.0)));
        }

        if (remainingMs > 0)
        {
            return new UnlockTokenResultDto(
                false,
                "UninstallDelayPending",
                "Mandatory uninstall delay is still active.",
                null,
                (long)Math.Ceiling(remainingMs / 1000.0));
        }

        if (!consumeRequest)
        {
            return new UnlockTokenResultDto(true, "Verified", null, null, 0);
        }

        await _authRepository.UpdateUninstallRequestStatusAsync(pending.Id, "Completed", ct).ConfigureAwait(false);
        var token = _transitionGuard.IssueSignedToken("UninstallDelay", "AuthorizedUninstall", TimeSpan.FromMinutes(15));
        await _recorder.RecordEventAsync(
            DiagnosticSeverity.Warning,
            "GuardianLockService",
            "Mandatory uninstall delay completed; uninstall authorization granted.",
            cancellationToken: ct).ConfigureAwait(false);

        return new UnlockTokenResultDto(true, "Granted", null, token, 0);
    }

    private static UninstallStatusDto BuildUninstallStatus(
        PendingUnlockRequest? pending,
        DateTimeOffset nowUtc,
        bool clockOk,
        bool hasVerifiedNetworkTime)
    {
        if (pending is null)
        {
            return new UninstallStatusDto(
                HasPendingUninstall: false,
                RequestedAtUtc: null,
                UnlockAtUtc: null,
                RemainingSeconds: 0,
                IsReadyToUninstall: false,
                ClockTamperDetected: !clockOk);
        }

        var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, Environment.TickCount64, hasVerifiedNetworkTime);
        var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);
        var requiredHours = pending.RequiredWaitMs <= KeyAuthorizedUninstallDelayMs
            ? KeyAuthorizedUninstallDelayHours
            : MandatoryUninstallDelayHours;

        return new UninstallStatusDto(
            HasPendingUninstall: true,
            RequestedAtUtc: pending.RequestedAtUtc,
            UnlockAtUtc: pending.UnlockAtUtc,
            RemainingSeconds: remainingSeconds,
            IsReadyToUninstall: remainingMs == 0 && clockOk && hasVerifiedNetworkTime,
            ClockTamperDetected: !clockOk,
            RequiredDelayHours: requiredHours);
    }

    public static long ComputeRemainingMilliseconds(
        PendingUnlockRequest request,
        DateTimeOffset nowUtc,
        long nowUptimeMs,
        bool hasVerifiedNetworkTime = false)
    {
        var trustedRemainingMs = (long)Math.Ceiling((request.UnlockAtUtc - nowUtc).TotalMilliseconds);

        if (hasVerifiedNetworkTime && request.RequestedWithNetworkTime)
        {
            return Math.Max(0L, trustedRemainingMs);
        }

        var uptimeDelta = nowUptimeMs - request.RequestedUptimeMs;
        var hasRebooted = request.RebootObserved || uptimeDelta < 0;

        if (!hasRebooted)
        {
            var monotonicRemainingMs = request.RequiredWaitMs - uptimeDelta;
            return Math.Max(0L, Math.Max(trustedRemainingMs, monotonicRemainingMs));
        }

        if (hasVerifiedNetworkTime)
        {
            return Math.Max(0L, trustedRemainingMs);
        }

        var offlineMonotonicRemainingMs = Math.Max(0L, request.RequiredWaitMs - Math.Max(0L, nowUptimeMs));
        return Math.Max(0L, Math.Max(trustedRemainingMs, offlineMonotonicRemainingMs));
    }

    private async Task<bool> EvaluateClockIntegrityAsync(GuardianLockSettings settings, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var providerOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);
        if (!providerOk)
        {
            return false;
        }

        if (!_trustedTimeProvider.HasVerifiedNetworkTime &&
            settings.LastTrustedUtcWatermark is { } watermark &&
            DateTimeOffset.UtcNow < watermark - OfflineWatermarkSkewTolerance)
        {
            return false;
        }

        return true;
    }

    private async Task<GuardianLockSettings> AdvanceWatermarkIfNeededAsync(
        GuardianLockSettings settings,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!_trustedTimeProvider.HasVerifiedNetworkTime)
        {
            return settings;
        }

        if (settings.LastTrustedUtcWatermark is { } existingWatermark && nowUtc <= existingWatermark)
        {
            return settings;
        }

        var updated = settings with { LastTrustedUtcWatermark = nowUtc };
        await _authRepository.SaveLockSettingsAsync(updated, ct).ConfigureAwait(false);
        await SyncAnchorAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private async Task SyncAnchorAsync(
        GuardianLockSettings settings,
        CancellationToken ct,
        PendingUnlockRequest? explicitResetOverride = null,
        bool clearReset = false)
    {
        if (_anchorGateway is null)
        {
            return;
        }

        var pendingReset = clearReset
            ? null
            : explicitResetOverride ?? await _authRepository.GetActiveEmergencyResetRequestAsync(ct).ConfigureAwait(false);
        var pendingUnlock = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);

        var snapshot = new LockStateAnchorSnapshot(
            LockMode: NormalizeLockMode(settings),
            KeyId: settings.KeyId,
            KeyHashBase64: settings.PinHashBase64,
            KeySaltBase64: settings.PinSaltBase64,
            StateEpoch: settings.StateEpoch,
            HasPendingEmergencyReset: pendingReset is not null,
            EmergencyResetUnlockAtUtc: pendingReset?.UnlockAtUtc,
            LastTrustedUtcWatermark: settings.LastTrustedUtcWatermark,
            UpdatedAtUtc: settings.UpdatedAtUtc,
            CooldownMinutes: settings.CooldownMinutes,
            PendingUnlockAtUtc: pendingUnlock?.UnlockAtUtc);

        var anchorResult = await _anchorGateway.WriteAnchorAsync(snapshot, ct).ConfigureAwait(false);
        if (!anchorResult.Success)
        {
            throw new InvalidOperationException(
                $"Failed to synchronize protected lock state anchor: {anchorResult.ErrorMessage ?? "Unknown error"}");
        }
    }

    private static SelfControlLockMode NormalizeLockMode(GuardianLockSettings settings)
    {
        if (Enum.IsDefined(typeof(SelfControlLockMode), settings.LockMode))
        {
            var mode = (SelfControlLockMode)settings.LockMode;
            if (mode != SelfControlLockMode.Off)
            {
                return mode;
            }
        }

        return settings.HasPin ? SelfControlLockMode.KeyFile : SelfControlLockMode.Off;
    }

    private static DateTimeOffset? ComputeUpdatedWatermark(DateTimeOffset? existingWatermark, DateTimeOffset nowUtc)
    {
        if (existingWatermark is null)
        {
            return nowUtc;
        }

        return nowUtc > existingWatermark.Value ? nowUtc : existingWatermark.Value;
    }

    private static DateTimeOffset? MaxDateTimeOffset(DateTimeOffset? a, DateTimeOffset? b)
    {
        if (a is null)
        {
            return b;
        }

        if (b is null)
        {
            return a;
        }

        return a.Value >= b.Value ? a : b;
    }

    private static string BuildSettingsHmacPayload(
        SelfControlLockMode lockMode,
        string? keyId,
        string? hashBase64,
        string? saltBase64,
        long stateEpoch)
    {
        return $"{(int)lockMode}|{keyId ?? string.Empty}|{hashBase64 ?? string.Empty}|{saltBase64 ?? string.Empty}|{stateEpoch}";
    }

    private static async Task<PendingUnlockRequest> MarkRebootObservedIfNeededAsync(
        PendingUnlockRequest pending,
        long nowUptimeMs,
        Func<PendingUnlockRequest, CancellationToken, Task> saveAsync,
        CancellationToken ct)
    {
        if (pending.RebootObserved || nowUptimeMs >= pending.RequestedUptimeMs)
        {
            return pending;
        }

        var updated = pending with { RebootObserved = true };
        await saveAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private static long GetRemainingLockoutSeconds(GuardianLockSettings settings, DateTimeOffset nowUtc, long nowUptimeMs)
    {
        if (settings.PinLockoutUntilUtc is not { } untilUtc)
        {
            return 0;
        }

        var utcRemainingMs = (long)Math.Ceiling((untilUtc - nowUtc).TotalMilliseconds);
        var rawMonotonicRemainingMs = settings.PinLockoutUntilUptimeMs > 0 && nowUptimeMs <= settings.PinLockoutUntilUptimeMs
            ? settings.PinLockoutUntilUptimeMs - nowUptimeMs
            : 0L;
        var monotonicRemainingMs = Math.Min(rawMonotonicRemainingMs, (long)MaxLockoutDuration.TotalMilliseconds);

        var remainingMs = Math.Max(0L, Math.Max(utcRemainingMs, monotonicRemainingMs));
        return remainingMs > 0 ? (long)Math.Ceiling(remainingMs / 1000.0) : 0;
    }

    private async Task RecordFailedAttemptAsync(
        GuardianLockSettings existing,
        DateTimeOffset nowUtc,
        long nowUptimeMs,
        CancellationToken ct)
    {
        var nextAttempts = existing.FailedPinAttempts + 1;
        DateTimeOffset? lockoutUntilUtc = existing.PinLockoutUntilUtc;
        var lockoutUntilUptimeMs = existing.PinLockoutUntilUptimeMs;

        if (nextAttempts >= MaxFailedAttemptsBeforeLockout)
        {
            var exponent = Math.Min(6, nextAttempts - MaxFailedAttemptsBeforeLockout);
            var lockoutMs = Math.Min(
                (long)MaxLockoutDuration.TotalMilliseconds,
                (long)BaseLockoutDuration.TotalMilliseconds * (1L << exponent));
            lockoutUntilUtc = nowUtc.AddMilliseconds(lockoutMs);
            lockoutUntilUptimeMs = nowUptimeMs + lockoutMs;
        }

        await _authRepository.SaveLockSettingsAsync(
            existing with
            {
                FailedPinAttempts = nextAttempts,
                PinLockoutUntilUtc = lockoutUntilUtc,
                PinLockoutUntilUptimeMs = lockoutUntilUptimeMs,
                UpdatedAtUtc = nowUtc
            },
            ct).ConfigureAwait(false);
    }

    private static bool VerifyKeyFileContent(string? keyFileContent, GuardianLockSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.PinHashBase64) ||
            string.IsNullOrWhiteSpace(settings.PinSaltBase64) ||
            !SelfControlKeyFormat.TryParse(keyFileContent, out var parsed, out _) ||
            parsed is null)
        {
            return false;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(settings.KeyId) &&
                !string.Equals(parsed.KeyId, settings.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            byte[] expectedHash;
            byte[] salt;
            try
            {
                expectedHash = Convert.FromBase64String(settings.PinHashBase64);
                salt = Convert.FromBase64String(settings.PinSaltBase64);
            }
            catch (FormatException)
            {
                return false;
            }

            if (expectedHash.Length != HashSizeBytes || salt.Length == 0)
            {
                return false;
            }

            var candidateHash = DeriveSecretHash(parsed.SecretBytes, salt);
            return CryptographicOperations.FixedTimeEquals(candidateHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parsed.SecretBytes);
        }
    }

    private static byte[] DeriveSecretHash(byte[] secretBytes, byte[] salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            secretBytes,
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);
    }

    public void Dispose()
    {
        _stateLock.Dispose();
    }
}
