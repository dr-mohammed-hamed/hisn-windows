using System.Security.Cryptography;
using System.Text;
using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Data.Repositories;
using Hisn.Ipc.Dtos;

namespace Hisn.Service.Services;

public sealed class GuardianLockService : IDisposable
{
    public const int MandatoryUninstallDelayHours = 48;
    public const long MandatoryUninstallDelayMs = MandatoryUninstallDelayHours * 60L * 60L * 1000L; // 172_800_000 ms

    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;
    private const int Pbkdf2Iterations = 100_000;
    private const int MaxCooldownMinutes = 10080; // 7 days
    private const int MaxFailedPinAttemptsBeforeLockout = 5;
    private static readonly TimeSpan BasePinLockoutDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxPinLockoutDuration = TimeSpan.FromMinutes(15);

    private readonly IGuardianAuthRepository _authRepository;
    private readonly IProtectionTransitionGuard _transitionGuard;
    private readonly ITrustedTimeProvider _trustedTimeProvider;
    private readonly IBlackBoxRecorder _recorder;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    public GuardianLockService(
        IGuardianAuthRepository authRepository,
        IProtectionTransitionGuard transitionGuard,
        ITrustedTimeProvider trustedTimeProvider,
        IBlackBoxRecorder recorder)
    {
        _authRepository = authRepository ?? throw new ArgumentNullException(nameof(authRepository));
        _transitionGuard = transitionGuard ?? throw new ArgumentNullException(nameof(transitionGuard));
        _trustedTimeProvider = trustedTimeProvider ?? throw new ArgumentNullException(nameof(trustedTimeProvider));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    }

    public async Task<SetGuardianLockResultDto> SetGuardianLockAsync(
        string? newPin,
        int cooldownMinutes,
        string? currentPin,
        ProtectionTransitionToken? transitionToken = null,
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var clampedCooldown = Math.Clamp(cooldownMinutes, 0, MaxCooldownMinutes);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var nowUptimeMs = Environment.TickCount64;

            if (existing.HasPin)
            {
                var lockoutSeconds = GetRemainingPinLockoutSeconds(existing, nowUtc, nowUptimeMs);
                if (lockoutSeconds > 0)
                {
                    return new SetGuardianLockResultDto(
                        false,
                        "PinLockedOut",
                        $"Too many failed Guardian PIN attempts. Try again in {lockoutSeconds}s.");
                }

                if (!VerifyPin(currentPin, existing.PinHashBase64, existing.PinSaltBase64))
                {
                    await RecordFailedPinAttemptAsync(existing, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Rejected unauthorized attempt to modify Guardian Lock settings.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return new SetGuardianLockResultDto(false, "InvalidPin", "Invalid current Guardian PIN.");
                }
            }
            else if (existing.CooldownMinutes > 0 && (newPin is not null || clampedCooldown < existing.CooldownMinutes))
            {
                if (transitionToken is null || !_transitionGuard.ValidateTransitionToken(transitionToken, nowUtc))
                {
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Rejected unauthorized attempt to weaken cooldown-only Guardian Lock without a transition token.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return new SetGuardianLockResultDto(
                        false,
                        "TransitionTokenRequired",
                        "Valid transition token is required to lower or replace an active cooldown lock.");
                }
            }

            string? pinHashB64 = existing.PinHashBase64;
            string? pinSaltB64 = existing.PinSaltBase64;
            var hasPin = existing.HasPin;

            if (newPin is not null)
            {
                if (string.IsNullOrWhiteSpace(newPin))
                {
                    pinHashB64 = null;
                    pinSaltB64 = null;
                    hasPin = false;
                }
                else
                {
                    var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
                    var hash = DerivePinHash(newPin.Trim(), salt);
                    pinSaltB64 = Convert.ToBase64String(salt);
                    pinHashB64 = Convert.ToBase64String(hash);
                    hasPin = true;
                }
            }

            var updated = new GuardianLockSettings(
                HasPin: hasPin,
                PinHashBase64: pinHashB64,
                PinSaltBase64: pinSaltB64,
                CooldownMinutes: clampedCooldown,
                UpdatedAtUtc: nowUtc,
                FailedPinAttempts: 0,
                PinLockoutUntilUtc: null,
                PinLockoutUntilUptimeMs: 0);

            await _authRepository.SaveLockSettingsAsync(updated, ct).ConfigureAwait(false);

            if (clampedCooldown == 0)
            {
                var pending = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);
                if (pending is not null)
                {
                    await _authRepository.UpdateUnlockRequestStatusAsync(pending.Id, "Cancelled", ct).ConfigureAwait(false);
                }
            }

            return new SetGuardianLockResultDto(true, "Saved", null);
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
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);

            if (pending is null)
            {
                return new GuardianStatusDto(
                    HasPin: settings.HasPin,
                    CooldownMinutes: settings.CooldownMinutes,
                    HasPendingUnlock: false,
                    UnlockAtUtc: null,
                    RemainingSeconds: 0,
                    IsReadyToClaim: false,
                    ClockTamperDetected: !clockOk);
            }

            var nowUptimeMs = Environment.TickCount64;
            pending = await MarkRebootObservedIfNeededAsync(pending, nowUptimeMs, _authRepository.SaveUnlockRequestAsync, ct).ConfigureAwait(false);
            var remainingMs = ComputeRemainingMilliseconds(pending, nowUtc, nowUptimeMs, _trustedTimeProvider.HasVerifiedNetworkTime);
            var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);

            return new GuardianStatusDto(
                HasPin: settings.HasPin,
                CooldownMinutes: settings.CooldownMinutes,
                HasPendingUnlock: true,
                UnlockAtUtc: pending.UnlockAtUtc,
                RemainingSeconds: remainingSeconds,
                IsReadyToClaim: remainingMs == 0,
                ClockTamperDetected: !clockOk);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UnlockTokenResultDto> RequestOrClaimUnlockAsync(
        string? pin,
        string reason,
        CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            var safeReason = string.IsNullOrWhiteSpace(reason) ? "Authorized protection adjustment" : reason.Trim();

            // Case A: No PIN and Cooldown == 0 ("Standard / Easy Test Mode")
            if (!settings.HasPin && settings.CooldownMinutes == 0)
            {
                var token = _transitionGuard.IssueSignedToken("User", safeReason, TimeSpan.FromMinutes(10));
                return new UnlockTokenResultDto(true, "Granted", null, token, 0);
            }

            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var nowUptimeMs = Environment.TickCount64;

            // Case B / D: PIN provided
            if (!string.IsNullOrEmpty(pin))
            {
                if (settings.HasPin)
                {
                    var lockoutSeconds = GetRemainingPinLockoutSeconds(settings, nowUtc, nowUptimeMs);
                    if (lockoutSeconds > 0)
                    {
                        return new UnlockTokenResultDto(
                            false,
                            "PinLockedOut",
                            $"Too many failed PIN attempts. Try again in {lockoutSeconds}s.",
                            null,
                            lockoutSeconds);
                    }

                    if (VerifyPin(pin, settings.PinHashBase64, settings.PinSaltBase64))
                    {
                        if (settings.FailedPinAttempts > 0 || settings.PinLockoutUntilUtc is not null)
                        {
                            await _authRepository.SaveLockSettingsAsync(
                                settings with { FailedPinAttempts = 0, PinLockoutUntilUtc = null, PinLockoutUntilUptimeMs = 0, UpdatedAtUtc = nowUtc },
                                ct).ConfigureAwait(false);
                        }

                        var pending = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);
                        if (pending is not null)
                        {
                            await _authRepository.UpdateUnlockRequestStatusAsync(pending.Id, "Completed", ct).ConfigureAwait(false);
                        }

                        var token = _transitionGuard.IssueSignedToken("Guardian", safeReason, TimeSpan.FromMinutes(10));
                        return new UnlockTokenResultDto(true, "Granted", null, token, 0);
                    }

                    await RecordFailedPinAttemptAsync(settings, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
                }

                await _recorder.RecordTamperAttemptAsync(
                    "GuardianLockService",
                    "Invalid Guardian PIN entered during unlock attempt.",
                    cancellationToken: ct).ConfigureAwait(false);

                return new UnlockTokenResultDto(false, "InvalidPin", "Invalid Guardian PIN.", null, 0);
            }

            // Case C: Cooldown > 0 and no PIN provided
            if (settings.CooldownMinutes > 0)
            {
                var existing = await _authRepository.GetActiveUnlockRequestAsync(ct).ConfigureAwait(false);

                if (existing is null)
                {
                    var waitMs = settings.CooldownMinutes * 60_000L;
                    var newRequest = new PendingUnlockRequest(
                        Id: Guid.NewGuid().ToString("N"),
                        RequestedAtUtc: nowUtc,
                        UnlockAtUtc: nowUtc.AddMilliseconds(waitMs),
                        RequestedUptimeMs: nowUptimeMs,
                        RequiredWaitMs: waitMs,
                        Reason: safeReason,
                        Status: "Pending",
                        RequestedWithNetworkTime: _trustedTimeProvider.HasVerifiedNetworkTime);

                    await _authRepository.SaveUnlockRequestAsync(newRequest, ct).ConfigureAwait(false);
                    return new UnlockTokenResultDto(false, "CooldownStarted", null, null, settings.CooldownMinutes * 60L);
                }

                existing = await MarkRebootObservedIfNeededAsync(existing, nowUptimeMs, _authRepository.SaveUnlockRequestAsync, ct).ConfigureAwait(false);
                var remainingMs = ComputeRemainingMilliseconds(existing, nowUtc, nowUptimeMs, _trustedTimeProvider.HasVerifiedNetworkTime);
                if (remainingMs == 0)
                {
                    await _authRepository.UpdateUnlockRequestStatusAsync(existing.Id, "Completed", ct).ConfigureAwait(false);
                    var token = _transitionGuard.IssueSignedToken("Cooldown", safeReason, TimeSpan.FromMinutes(10));
                    return new UnlockTokenResultDto(true, "Granted", null, token, 0);
                }

                var remainingSeconds = (long)Math.Ceiling(remainingMs / 1000.0);
                return new UnlockTokenResultDto(false, "CooldownPending", null, null, remainingSeconds);
            }

            return new UnlockTokenResultDto(false, "PinRequired", "Guardian PIN is required.", null, 0);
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
            var pending = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);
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
        RequestUninstallAsync(reason, pin: null, ct);

    public async Task<UninstallStatusDto> RequestUninstallAsync(string reason, string? pin, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);
            var existing = await _authRepository.GetActiveUninstallRequestAsync(ct).ConfigureAwait(false);

            if (existing is not null)
            {
                existing = await MarkRebootObservedIfNeededAsync(
                    existing,
                    Environment.TickCount64,
                    _authRepository.SaveUninstallRequestAsync,
                    ct).ConfigureAwait(false);
                return BuildUninstallStatus(existing, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
            }

            var settings = await _authRepository.GetLockSettingsAsync(ct).ConfigureAwait(false);
            if (settings.HasPin)
            {
                var nowUptimeMs = Environment.TickCount64;
                var lockoutSeconds = GetRemainingPinLockoutSeconds(settings, nowUtc, nowUptimeMs);
                if (lockoutSeconds > 0)
                {
                    return BuildUninstallStatus(null, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime) with
                    {
                        ErrorCode = "PinLockedOut",
                        ErrorMessage = $"Too many failed Guardian PIN attempts. Try again in {lockoutSeconds}s."
                    };
                }

                if (!VerifyPin(pin, settings.PinHashBase64, settings.PinSaltBase64))
                {
                    await RecordFailedPinAttemptAsync(settings, nowUtc, nowUptimeMs, ct).ConfigureAwait(false);
                    await _recorder.RecordTamperAttemptAsync(
                        "GuardianLockService",
                        "Rejected unauthorized uninstall request due to missing or invalid Guardian PIN.",
                        cancellationToken: ct).ConfigureAwait(false);
                    return BuildUninstallStatus(null, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime) with
                    {
                        ErrorCode = "InvalidPin",
                        ErrorMessage = "Valid Guardian PIN is required to start the 48-hour uninstall timer."
                    };
                }

                if (settings.FailedPinAttempts > 0 || settings.PinLockoutUntilUtc is not null)
                {
                    await _authRepository.SaveLockSettingsAsync(
                        settings with { FailedPinAttempts = 0, PinLockoutUntilUtc = null, PinLockoutUntilUptimeMs = 0, UpdatedAtUtc = nowUtc },
                        ct).ConfigureAwait(false);
                }
            }

            var safeReason = string.IsNullOrWhiteSpace(reason) ? "User requested uninstall" : reason.Trim();
            var newRequest = new PendingUnlockRequest(
                Id: Guid.NewGuid().ToString("N"),
                RequestedAtUtc: nowUtc,
                UnlockAtUtc: nowUtc.AddMilliseconds(MandatoryUninstallDelayMs),
                RequestedUptimeMs: Environment.TickCount64,
                RequiredWaitMs: MandatoryUninstallDelayMs,
                Reason: safeReason,
                Status: "Pending",
                RequestedWithNetworkTime: _trustedTimeProvider.HasVerifiedNetworkTime);

            await _authRepository.SaveUninstallRequestAsync(newRequest, ct).ConfigureAwait(false);
            await _recorder.RecordEventAsync(
                DiagnosticSeverity.Warning,
                "GuardianLockService",
                "48-hour mandatory uninstall delay started.",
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
                    "Pending 48-hour uninstall request was cancelled.",
                    cancellationToken: ct).ConfigureAwait(false);
            }

            var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
            var clockOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);
            return BuildUninstallStatus(null, nowUtc, clockOk, _trustedTimeProvider.HasVerifiedNetworkTime);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Verifies that the mandatory 48-hour uninstall delay and clock integrity checks have passed
    /// WITHOUT consuming the pending uninstall request (used by --prepare-uninstall before stopping services).
    /// </summary>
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
                "No uninstall request exists. Start a 48-hour uninstall request in Hisn Settings first.",
                null,
                MandatoryUninstallDelayHours * 3600L);
        }

        var nowUtc = await _trustedTimeProvider.GetCurrentTimeUtcAsync(ct).ConfigureAwait(false);
        var clockOk = await _trustedTimeProvider.VerifyClockIntegrityAsync(ct).ConfigureAwait(false);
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
                "Mandatory 48-hour uninstall delay is still active.",
                null,
                (long)Math.Ceiling(remainingMs / 1000.0));
        }

        if (!consumeRequest)
        {
            return new UnlockTokenResultDto(true, "Verified", null, null, 0);
        }

        await _authRepository.UpdateUninstallRequestStatusAsync(pending.Id, "Completed", ct).ConfigureAwait(false);
        var token = _transitionGuard.IssueSignedToken("UninstallDelay48h", "AuthorizedUninstall", TimeSpan.FromMinutes(15));
        await _recorder.RecordEventAsync(
            DiagnosticSeverity.Warning,
            "GuardianLockService",
            "48-hour mandatory uninstall delay completed; uninstall authorization granted.",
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

        return new UninstallStatusDto(
            HasPendingUninstall: true,
            RequestedAtUtc: pending.RequestedAtUtc,
            UnlockAtUtc: pending.UnlockAtUtc,
            RemainingSeconds: remainingSeconds,
            IsReadyToUninstall: remainingMs == 0 && clockOk && hasVerifiedNetworkTime,
            ClockTamperDetected: !clockOk);
    }

    public static long ComputeRemainingMilliseconds(
        PendingUnlockRequest request,
        DateTimeOffset nowUtc,
        long nowUptimeMs,
        bool hasVerifiedNetworkTime = false)
    {
        var trustedRemainingMs = (long)Math.Ceiling((request.UnlockAtUtc - nowUtc).TotalMilliseconds);

        // When both request creation and current evaluation are backed by verified HTTPS network time,
        // wall-clock spoofing is impossible and reboots must never reset or extend the countdown.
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

        // A reboot reset Environment.TickCount64 (either observed earlier or uptimeDelta < 0).
        // If we have verified HTTPS network time, trust it so normal daily reboots
        // do not trap users in an endless 48h continuous-uptime requirement.
        // If offline (no verified network anchor), fall back to post-boot uptime to block wall-clock spoofing.
        if (hasVerifiedNetworkTime)
        {
            return Math.Max(0L, trustedRemainingMs);
        }

        var offlineMonotonicRemainingMs = Math.Max(0L, request.RequiredWaitMs - Math.Max(0L, nowUptimeMs));
        return Math.Max(0L, Math.Max(trustedRemainingMs, offlineMonotonicRemainingMs));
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

    private static long GetRemainingPinLockoutSeconds(GuardianLockSettings settings, DateTimeOffset nowUtc, long nowUptimeMs)
    {
        if (settings.PinLockoutUntilUtc is not { } untilUtc)
        {
            return 0;
        }

        var utcRemainingMs = (long)Math.Ceiling((untilUtc - nowUtc).TotalMilliseconds);
        var monotonicRemainingMs = settings.PinLockoutUntilUptimeMs > 0 && nowUptimeMs <= settings.PinLockoutUntilUptimeMs
            ? settings.PinLockoutUntilUptimeMs - nowUptimeMs
            : 0L;

        var remainingMs = Math.Max(0L, Math.Max(utcRemainingMs, monotonicRemainingMs));
        return remainingMs > 0 ? (long)Math.Ceiling(remainingMs / 1000.0) : 0;
    }

    private async Task RecordFailedPinAttemptAsync(
        GuardianLockSettings existing,
        DateTimeOffset nowUtc,
        long nowUptimeMs,
        CancellationToken ct)
    {
        var nextAttempts = existing.FailedPinAttempts + 1;
        DateTimeOffset? lockoutUntilUtc = existing.PinLockoutUntilUtc;
        var lockoutUntilUptimeMs = existing.PinLockoutUntilUptimeMs;

        if (nextAttempts >= MaxFailedPinAttemptsBeforeLockout)
        {
            var exponent = Math.Min(6, nextAttempts - MaxFailedPinAttemptsBeforeLockout);
            var lockoutMs = Math.Min(
                (long)MaxPinLockoutDuration.TotalMilliseconds,
                (long)BasePinLockoutDuration.TotalMilliseconds * (1L << exponent));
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

    private static bool VerifyPin(string? candidatePin, string? storedHashB64, string? storedSaltB64)
    {
        if (string.IsNullOrWhiteSpace(candidatePin) ||
            string.IsNullOrWhiteSpace(storedHashB64) ||
            string.IsNullOrWhiteSpace(storedSaltB64))
        {
            return false;
        }

        byte[] expectedHash;
        byte[] salt;
        try
        {
            expectedHash = Convert.FromBase64String(storedHashB64);
            salt = Convert.FromBase64String(storedSaltB64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expectedHash.Length != HashSizeBytes || salt.Length == 0)
        {
            return false;
        }

        var candidateHash = DerivePinHash(candidatePin.Trim(), salt);
        return CryptographicOperations.FixedTimeEquals(candidateHash, expectedHash);
    }

    private static byte[] DerivePinHash(string pin, byte[] salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pin),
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
