using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Core.Security;
using Hisn.Data.Repositories;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Services;
using Xunit;

namespace Hisn.Tests.Service;

public class SelfControlLockServiceTests
{
    [Fact]
    public async Task EnableKeyFileLock_StoresHashOnlyAndRejectsWeakeningWithoutKey()
    {
        var repo = new InMemoryAuthRepo();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var anchor = new StubLockStateAnchorGateway();
        var service = CreateService(repo, time, anchor);

        var (keyId, keyContent) = SelfControlKeyFormat.CreateNewKeyFile();
        var enableResult = await service.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, keyContent);
        Assert.True(enableResult.Success);

        var saved = await repo.GetLockSettingsAsync();
        Assert.Equal((int)SelfControlLockMode.KeyFile, saved.LockMode);
        Assert.Equal(keyId, saved.KeyId);
        Assert.DoesNotContain(keyContent, saved.PinHashBase64 ?? string.Empty);

        var missingKeyUnlock = await service.RequestOrClaimUnlockAsync(null, "Disable DNS");
        Assert.False(missingKeyUnlock.Success);
        Assert.Equal("KeyFileRequired", missingKeyUnlock.Status);
        Assert.Null(missingKeyUnlock.Token);

        var anchorSnapshot = await anchor.ReadAnchorAsync();
        Assert.NotNull(anchorSnapshot);
        Assert.Equal(SelfControlLockMode.KeyFile, anchorSnapshot.LockMode);
        Assert.Equal(keyId, anchorSnapshot.KeyId);
    }

    [Fact]
    public async Task RequestUnlockToken_ValidKeyIssuesSingleUseToken_InvalidKeyTriggersLockout()
    {
        var repo = new InMemoryAuthRepo();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var guard = new DefaultProtectionTransitionGuard(secretKey: System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var service = new GuardianLockService(repo, guard, time, new NoOpRecorder(), new StubLockStateAnchorGateway());

        var (_, validKey) = SelfControlKeyFormat.CreateNewKeyFile();
        var (_, wrongKey) = SelfControlKeyFormat.CreateNewKeyFile();
        await service.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, validKey);

        var unlock = await service.RequestOrClaimUnlockAsync(validKey, "Unblock site");
        Assert.True(unlock.Success);
        Assert.Equal("Granted", unlock.Status);
        Assert.NotNull(unlock.Token);

        // Token is single-use
        Assert.True(guard.TryConsumeTransitionToken(unlock.Token, time.CurrentUtc));
        Assert.False(guard.TryConsumeTransitionToken(unlock.Token, time.CurrentUtc));

        // 5 invalid attempts trigger exponential lockout
        for (var i = 0; i < 5; i++)
        {
            var bad = await service.RequestOrClaimUnlockAsync(wrongKey, "Attempt");
            Assert.False(bad.Success);
            Assert.Equal("InvalidKeyFile", bad.Status);
        }

        var lockedOut = await service.RequestOrClaimUnlockAsync(validKey, "Attempt during lockout");
        Assert.False(lockedOut.Success);
        Assert.Equal("KeyLockedOut", lockedOut.Status);
        Assert.True(lockedOut.RemainingSeconds > 0);
    }

    [Fact]
    public async Task KeylessEmergencyOnly_RejectsDirectUnlock_Allows24hEmergencyResetAndCancel()
    {
        var repo = new InMemoryAuthRepo();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(repo, time);

        var enable = await service.EnableSelfControlLockAsync(SelfControlLockMode.KeylessEmergencyOnly, null);
        Assert.True(enable.Success);

        var directUnlock = await service.RequestOrClaimUnlockAsync(null, "Try bypass");
        Assert.False(directUnlock.Success);
        Assert.Equal("EmergencyResetRequired", directUnlock.Status);

        var directDisable = await service.DisableOrRotateSelfControlLockAsync(null, SelfControlLockMode.Off, null);
        Assert.False(directDisable.Success);
        Assert.Equal("EmergencyResetRequired", directDisable.Status);

        var startReset = await service.RequestEmergencyResetAsync("Need to adjust");
        Assert.True(startReset.Success);
        Assert.Equal("EmergencyResetStarted", startReset.Status);

        var cancelReset = await service.CancelEmergencyResetAsync();
        Assert.True(cancelReset.Success);
        Assert.Null(await repo.GetActiveEmergencyResetRequestAsync());
    }

    [Fact]
    public async Task EmergencyReset_CannotCompleteOfflineOrBefore24Hours()
    {
        var repo = new InMemoryAuthRepo();
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var service = CreateService(repo, time);

        await service.EnableSelfControlLockAsync(SelfControlLockMode.KeylessEmergencyOnly, null);
        await service.RequestEmergencyResetAsync("Lost key");

        // Before 24h: denied
        time.Advance(TimeSpan.FromHours(23));
        var early = await service.CompleteEmergencyResetAsync(SelfControlLockMode.Off, null);
        Assert.False(early.Success);
        Assert.Equal("EmergencyResetPending", early.Status);

        // After 24h but offline: denied
        time.Advance(TimeSpan.FromHours(2));
        time.HasNetwork = false;
        var offline = await service.CompleteEmergencyResetAsync(SelfControlLockMode.Off, null);
        Assert.False(offline.Success);
        Assert.Equal("NetworkTimeRequired", offline.Status);

        // After 24h and online: succeeds
        time.HasNetwork = true;
        var completed = await service.CompleteEmergencyResetAsync(SelfControlLockMode.Off, null);
        Assert.True(completed.Success);
        Assert.Equal("Completed", completed.Status);

        var settings = await repo.GetLockSettingsAsync();
        Assert.Equal((int)SelfControlLockMode.Off, settings.LockMode);
    }

    [Fact]
    public async Task RequestUninstall_WithValidKeySets24Hours_WithoutKeySets48Hours_AndKeyUpgradesPending48hTo24h()
    {
        var repo = new InMemoryAuthRepo();
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var service = CreateService(repo, time);

        var (_, validKey) = SelfControlKeyFormat.CreateNewKeyFile();
        await service.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, validKey);

        // Without key -> 48 hours
        var status48 = await service.RequestUninstallAsync("Lost key");
        Assert.True(status48.HasPendingUninstall);
        Assert.Equal(now.AddHours(48), status48.UnlockAtUtc);

        // Providing valid key upgrades pending 48h request to 24h from RequestedAtUtc
        var status24 = await service.RequestUninstallAsync("Found key", validKey);
        Assert.True(status24.HasPendingUninstall);
        Assert.Equal(now.AddHours(24), status24.UnlockAtUtc);
    }

    [Fact]
    public async Task ReconcileStateWithAnchor_DetectsSqliteRollbackAndRestoresLockFailClosed()
    {
        var repo = new InMemoryAuthRepo();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var anchor = new StubLockStateAnchorGateway();
        var recorder = new SpyRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var service = new GuardianLockService(repo, guard, time, recorder, anchor);

        var (keyId, keyContent) = SelfControlKeyFormat.CreateNewKeyFile();
        await service.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, keyContent);

        // Simulate offline SQLite rollback to LockMode = Off (epoch = 0)
        await repo.SaveLockSettingsAsync(new GuardianLockSettings(false, null, null, 0, DateTimeOffset.UtcNow));

        await service.ReconcileStateWithAnchorAsync();

        Assert.True(service.ReplayTamperDetected);
        Assert.True(recorder.TamperEvents > 0);
        var restored = await repo.GetLockSettingsAsync();
        Assert.Equal((int)SelfControlLockMode.KeyFile, restored.LockMode);
        Assert.Equal(keyId, restored.KeyId);
    }

    [Fact]
    public async Task SetGuardianLock_WithPositiveCooldownMinutes_PersistsAndEnforcesDelay()
    {
        var repo = new InMemoryAuthRepo();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));
        var anchor = new StubLockStateAnchorGateway();
        var service = CreateService(repo, time, anchor);
        var (_, keyContent) = SelfControlKeyFormat.CreateNewKeyFile();

        var setResult = await service.SetGuardianLockAsync(keyContent, cooldownMinutes: 15, currentPin: null);
        Assert.True(setResult.Success);

        var statusBefore = await service.GetUnlockStatusAsync();
        Assert.Equal(15, statusBefore.CooldownMinutes);

        // First unlock request starts the 15-minute cooldown
        var firstRequest = await service.RequestOrClaimUnlockAsync(keyContent, "Cooldown test");
        Assert.False(firstRequest.Success);
        Assert.Equal("CooldownPending", firstRequest.Status);
        Assert.True(firstRequest.RemainingSeconds > 0);

        // 5 minutes later -> still pending
        time.Advance(TimeSpan.FromMinutes(5));
        var midRequest = await service.RequestOrClaimUnlockAsync(keyContent, "Cooldown test");
        Assert.False(midRequest.Success);
        Assert.Equal("CooldownPending", midRequest.Status);

        // 11 more minutes (16 total) -> cooldown elapsed, token granted
        time.Advance(TimeSpan.FromMinutes(11));
        var finalRequest = await service.RequestOrClaimUnlockAsync(keyContent, "Cooldown test");
        Assert.True(finalRequest.Success);
        Assert.Equal("Granted", finalRequest.Status);
        Assert.NotNull(finalRequest.Token);
    }

    private static GuardianLockService CreateService(
        InMemoryAuthRepo repo,
        FakeTimeProvider time,
        StubLockStateAnchorGateway? anchor = null)
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return new GuardianLockService(repo, guard, time, new NoOpRecorder(), anchor ?? new StubLockStateAnchorGateway());
    }

    private sealed class FakeTimeProvider : ITrustedTimeProvider
    {
        public DateTimeOffset CurrentUtc { get; private set; }
        public bool HasNetwork { get; set; } = true;
        public bool HasVerifiedNetworkTime => HasNetwork;

        public FakeTimeProvider(DateTimeOffset startUtc) => CurrentUtc = startUtc;
        public void Advance(TimeSpan delta) => CurrentUtc = CurrentUtc.Add(delta);
        public Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentUtc);
        public Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class SpyRecorder : IBlackBoxRecorder
    {
        public int TamperEvents { get; private set; }
        public Task RecordEventAsync(DiagnosticSeverity severity, string source, string message, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecordTamperAttemptAsync(string source, string description, string? metadataJson = null, CancellationToken cancellationToken = default)
        {
            TamperEvents++;
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpRecorder : IBlackBoxRecorder
    {
        public Task RecordEventAsync(DiagnosticSeverity severity, string source, string message, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecordTamperAttemptAsync(string source, string description, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class InMemoryAuthRepo : IGuardianAuthRepository
    {
        private GuardianLockSettings _settings = new(false, null, null, 0, DateTimeOffset.UtcNow);
        private PendingUnlockRequest? _unlock;
        private PendingUnlockRequest? _uninstall;
        private PendingUnlockRequest? _emergency;

        public Task<GuardianLockSettings> GetLockSettingsAsync(CancellationToken ct = default) => Task.FromResult(_settings);
        public Task SaveLockSettingsAsync(GuardianLockSettings settings, CancellationToken ct = default) { _settings = settings; return Task.CompletedTask; }
        public Task<PendingUnlockRequest?> GetActiveUnlockRequestAsync(CancellationToken ct = default) => Task.FromResult(_unlock?.Status == "Pending" ? _unlock : null);
        public Task SaveUnlockRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) { _unlock = request; return Task.CompletedTask; }
        public Task UpdateUnlockRequestStatusAsync(string id, string status, CancellationToken ct = default) { if (_unlock?.Id == id) { _unlock = _unlock with { Status = status }; } return Task.CompletedTask; }
        public Task<PendingUnlockRequest?> GetActiveUninstallRequestAsync(CancellationToken ct = default) => Task.FromResult(_uninstall?.Status == "Pending" ? _uninstall : null);
        public Task SaveUninstallRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) { _uninstall = request; return Task.CompletedTask; }
        public Task UpdateUninstallRequestStatusAsync(string id, string status, CancellationToken ct = default) { if (_uninstall?.Id == id) { _uninstall = _uninstall with { Status = status }; } return Task.CompletedTask; }
        public Task<PendingUnlockRequest?> GetActiveEmergencyResetRequestAsync(CancellationToken ct = default) => Task.FromResult(_emergency?.Status == "Pending" ? _emergency : null);
        public Task SaveEmergencyResetRequestAsync(PendingUnlockRequest request, CancellationToken ct = default) { _emergency = request; return Task.CompletedTask; }
        public Task UpdateEmergencyResetRequestStatusAsync(string id, string status, CancellationToken ct = default) { if (_emergency?.Id == id) { _emergency = _emergency with { Status = status }; } return Task.CompletedTask; }
    }
}
