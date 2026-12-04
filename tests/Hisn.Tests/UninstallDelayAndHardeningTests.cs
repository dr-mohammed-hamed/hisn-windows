using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Data.Repositories;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Services;
using Xunit;

namespace Hisn.Tests;

public sealed class UninstallDelayAndHardeningTests
{
    [Fact]
    public async Task RequestUninstallAsync_Creates48HourPendingRequest_AndIsIdempotent()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var timeProvider = new FakeTrustedTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateGuardianLockService(repo, timeProvider);

        var first = await service.RequestUninstallAsync("Testing uninstall");
        Assert.True(first.HasPendingUninstall);
        Assert.False(first.IsReadyToUninstall);
        Assert.NotNull(first.RequestedAtUtc);
        Assert.NotNull(first.UnlockAtUtc);
        Assert.Equal(GuardianLockService.MandatoryUninstallDelayHours * 3600L, first.RemainingSeconds);

        var stored = await repo.GetActiveUninstallRequestAsync();
        Assert.NotNull(stored);
        Assert.Equal(GuardianLockService.MandatoryUninstallDelayMs, stored.RequiredWaitMs);

        // Advance time and call RequestUninstallAsync again — must NOT reset or shorten timer
        timeProvider.Advance(TimeSpan.FromHours(5));
        var second = await service.RequestUninstallAsync("Second request");
        Assert.Equal(first.RequestedAtUtc, second.RequestedAtUtc);
        Assert.Equal(first.UnlockAtUtc, second.UnlockAtUtc);
    }

    [Fact]
    public async Task TryClaimUninstallAuthorizationAsync_RejectsWhenNoRequestExists()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var timeProvider = new FakeTrustedTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateGuardianLockService(repo, timeProvider);

        var result = await service.TryClaimUninstallAuthorizationAsync();

        Assert.False(result.Success);
        Assert.Equal("UninstallNotRequested", result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task TryClaimUninstallAuthorizationAsync_RejectsWhilePending()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var timeProvider = new FakeTrustedTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateGuardianLockService(repo, timeProvider);

        await service.RequestUninstallAsync("Pending test");
        timeProvider.Advance(TimeSpan.FromHours(24));

        var result = await service.TryClaimUninstallAuthorizationAsync();

        Assert.False(result.Success);
        Assert.Equal("UninstallDelayPending", result.Status);
        Assert.True(result.RemainingSeconds > 0);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task TryClaimUninstallAuthorizationAsync_RejectsWhenClockTamperingDetected()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var now = DateTimeOffset.UtcNow;
        var timeProvider = new FakeTrustedTimeProvider(now) { ClockIntegrityValid = false };
        var service = CreateGuardianLockService(repo, timeProvider);

        await repo.SaveUninstallRequestAsync(new PendingUnlockRequest(
            Id: "tamper-test",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: Environment.TickCount64 - GuardianLockService.MandatoryUninstallDelayMs - 5000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Tamper test",
            Status: "Pending"));

        var result = await service.TryClaimUninstallAuthorizationAsync();

        Assert.False(result.Success);
        Assert.Equal("ClockTamperDetected", result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task TryClaimUninstallAuthorizationAsync_SucceedsOnlyAfter48HoursAndValidClock()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var now = DateTimeOffset.UtcNow;
        var timeProvider = new FakeTrustedTimeProvider(now) { ClockIntegrityValid = true };
        var service = CreateGuardianLockService(repo, timeProvider);

        await repo.SaveUninstallRequestAsync(new PendingUnlockRequest(
            Id: "ready-test",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: Environment.TickCount64 - GuardianLockService.MandatoryUninstallDelayMs - 5000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Ready test",
            Status: "Pending"));

        var status = await service.GetUninstallStatusAsync();
        Assert.True(status.HasPendingUninstall);
        Assert.True(status.IsReadyToUninstall);
        Assert.Equal(0, status.RemainingSeconds);

        var claim = await service.TryClaimUninstallAuthorizationAsync();
        Assert.True(claim.Success);
        Assert.Equal("Granted", claim.Status);
        Assert.NotNull(claim.Token);

        // Request should now be marked Completed so it cannot be reused
        Assert.Null(await repo.GetActiveUninstallRequestAsync());
    }

    [Fact]
    public void ComputeRemainingMilliseconds_AfterReboot_WithVerifiedNetworkTime_CompletesAfter48Hours()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new PendingUnlockRequest(
            Id: "reboot-online",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: 500_000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Reboot online test",
            Status: "Pending");

        // Post-reboot uptime (10_000ms) < RequestedUptimeMs (500_000ms) => uptimeDelta < 0
        var remainingMs = GuardianLockService.ComputeRemainingMilliseconds(
            request,
            now,
            nowUptimeMs: 10_000,
            hasVerifiedNetworkTime: true);

        Assert.Equal(0L, remainingMs);
    }

    [Fact]
    public void ComputeRemainingMilliseconds_AfterReboot_Offline_RequiresPostBootUptime()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new PendingUnlockRequest(
            Id: "reboot-offline",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: 500_000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Reboot offline test",
            Status: "Pending");

        var remainingMs = GuardianLockService.ComputeRemainingMilliseconds(
            request,
            now,
            nowUptimeMs: 10_000,
            hasVerifiedNetworkTime: false);

        Assert.Equal(GuardianLockService.MandatoryUninstallDelayMs - 10_000L, remainingMs);
    }

    [Fact]
    public async Task TryClaimUninstallAuthorizationAsync_RejectsWhenOfflineWithoutNetworkAnchor()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var now = DateTimeOffset.UtcNow;
        var timeProvider = new FakeTrustedTimeProvider(now)
        {
            ClockIntegrityValid = true,
            HasVerifiedNetworkTime = false
        };
        var service = CreateGuardianLockService(repo, timeProvider);

        await repo.SaveUninstallRequestAsync(new PendingUnlockRequest(
            Id: "offline-claim",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: Environment.TickCount64 - GuardianLockService.MandatoryUninstallDelayMs - 5000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Offline claim test",
            Status: "Pending"));

        var result = await service.TryClaimUninstallAuthorizationAsync();

        Assert.False(result.Success);
        Assert.Equal("NetworkTimeRequired", result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task CancelUninstallAsync_CancelsPendingRequest_SoSubsequentClaimFails()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var timeProvider = new FakeTrustedTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateGuardianLockService(repo, timeProvider);

        await service.RequestUninstallAsync("Cancel test");
        var cancelled = await service.CancelUninstallAsync();

        Assert.False(cancelled.HasPendingUninstall);
        Assert.False(cancelled.IsReadyToUninstall);

        var claim = await service.TryClaimUninstallAuthorizationAsync();
        Assert.False(claim.Success);
        Assert.Equal("UninstallNotRequested", claim.Status);
    }

    [Fact]
    public async Task SafeWindowsTeardownManager_ExecuteFullTeardownAsync_RestoresAclsAndSafeBoot()
    {
        var aclSpy = new SpySystemAclGateway();
        var teardown = new SafeWindowsTeardownManager(
            new StubWfpGateway(),
            new StubNetworkGateway(),
            new StubBrowserPolicyGateway(),
            new StubAppFirewallWfpGateway(),
            aclSpy,
            @"C:\Program Files\Hisn",
            @"C:\ProgramData\Hisn\data");

        var results = await teardown.ExecuteFullTeardownAsync();

        Assert.All(results, r => Assert.True(r.Success));
        Assert.Contains("HisnProtectionService", aclSpy.UnregisteredSafeBootServices);
        Assert.Contains("HisnWatchdogService", aclSpy.UnregisteredSafeBootServices);
        Assert.Contains("HisnWatchdogService", aclSpy.RestoredServices);
        Assert.Contains("HisnProtectionService", aclSpy.RestoredServices);
        Assert.Contains(@"C:\Program Files\Hisn", aclSpy.RestoredInstallDirectories);
        Assert.Contains(@"C:\ProgramData\Hisn\data", aclSpy.RestoredDataDirectories);
        Assert.True(await teardown.VerifyCleanStateAsync());
    }

    [Fact]
    public async Task WatchdogPeerMonitorService_SuspendRecoveryForAuthorizedUninstall_PreventsRestart()
    {
        var serviceControl = new SpyServiceControlGateway();
        var monitor = new Hisn.Service.HostedServices.WatchdogPeerMonitorService(
            serviceControl,
            new NoOpBlackBoxRecorder(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Hisn.Service.HostedServices.WatchdogPeerMonitorService>.Instance);

        await monitor.CheckAndRecoverWatchdogAsync(CancellationToken.None);
        Assert.Equal(1, serviceControl.EnsureRunningCalls);

        monitor.SuspendRecoveryForAuthorizedUninstall();
        await monitor.CheckAndRecoverWatchdogAsync(CancellationToken.None);
        Assert.Equal(1, serviceControl.EnsureRunningCalls);
    }

    private sealed class SpyServiceControlGateway : ISafeServiceControlGateway
    {
        public int EnsureRunningCalls { get; private set; }

        public Task<ServiceRecoveryOutcome> EnsureServiceRunningAsync(string serviceName, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            EnsureRunningCalls++;
            return Task.FromResult(ServiceRecoveryOutcome.AlreadyRunning);
        }

        public Task WaitForServiceStateChangeAsync(string serviceName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task VerifyUninstallAuthorizationAsync_DoesNotConsumePendingRequest_SoTeardownCanClaimLater()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var now = DateTimeOffset.UtcNow;
        var time = new FakeTrustedTimeProvider(now);
        var service = CreateGuardianLockService(repo, time);

        await service.RequestUninstallAsync("Prepare then teardown test");

        // Before 48h: denied
        var earlyVerify = await service.VerifyUninstallAuthorizationAsync();
        Assert.False(earlyVerify.Success);
        Assert.Equal("UninstallDelayPending", earlyVerify.Status);

        // Simulate 48h elapsed on both trusted UTC and monotonic uptime
        await service.CancelUninstallAsync();
        await repo.SaveUninstallRequestAsync(new PendingUnlockRequest(
            Id: "prepare-ready-test",
            RequestedAtUtc: now.AddHours(-48),
            UnlockAtUtc: now,
            RequestedUptimeMs: Environment.TickCount64 - GuardianLockService.MandatoryUninstallDelayMs - 1000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Prepare then teardown test",
            Status: "Pending"));

        var verify = await service.VerifyUninstallAuthorizationAsync();
        Assert.True(verify.Success);
        Assert.Equal("Verified", verify.Status);

        // Pending request is still active so --teardown can claim it after stopping services
        var claim = await service.TryClaimUninstallAuthorizationAsync();
        Assert.True(claim.Success);
        Assert.Equal("Granted", claim.Status);
    }

    [Fact]
    public async Task ExecuteAclTeardownAsync_OnlyRestoresAclsAndSafeBoot()
    {
        var aclSpy = new SpySystemAclGateway();
        var teardown = new SafeWindowsTeardownManager(
            new StubWfpGateway(),
            new StubNetworkGateway(),
            new StubBrowserPolicyGateway(),
            new StubAppFirewallWfpGateway(),
            aclSpy,
            @"C:\Program Files\Hisn");

        var results = await teardown.ExecuteAclTeardownAsync();

        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.True(r.Success));
        Assert.Contains("HisnWatchdogService", aclSpy.RestoredServices);
        Assert.Contains("HisnProtectionService", aclSpy.RestoredServices);
        Assert.Contains(@"C:\Program Files\Hisn", aclSpy.RestoredInstallDirectories);
    }

    private static GuardianLockService CreateGuardianLockService(
        InMemoryGuardianAuthRepository repo,
        FakeTrustedTimeProvider timeProvider)
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var recorder = new NoOpBlackBoxRecorder();
        return new GuardianLockService(repo, guard, timeProvider, recorder);
    }

    private sealed class InMemoryGuardianAuthRepository : IGuardianAuthRepository
    {
        private GuardianLockSettings _settings = new(false, null, null, 0, DateTimeOffset.UtcNow);
        private readonly List<PendingUnlockRequest> _unlockRequests = [];
        private readonly List<PendingUnlockRequest> _uninstallRequests = [];

        public Task<GuardianLockSettings> GetLockSettingsAsync(CancellationToken ct = default) => Task.FromResult(_settings);

        public Task SaveLockSettingsAsync(GuardianLockSettings settings, CancellationToken ct = default)
        {
            _settings = settings;
            return Task.CompletedTask;
        }

        public Task<PendingUnlockRequest?> GetActiveUnlockRequestAsync(CancellationToken ct = default) =>
            Task.FromResult(_unlockRequests.FirstOrDefault(r => r.Status == "Pending"));

        public Task SaveUnlockRequestAsync(PendingUnlockRequest request, CancellationToken ct = default)
        {
            _unlockRequests.Add(request);
            return Task.CompletedTask;
        }

        public Task UpdateUnlockRequestStatusAsync(string id, string status, CancellationToken ct = default)
        {
            var idx = _unlockRequests.FindIndex(r => r.Id == id);
            if (idx >= 0)
            {
                _unlockRequests[idx] = _unlockRequests[idx] with { Status = status };
            }
            return Task.CompletedTask;
        }

        public Task<PendingUnlockRequest?> GetActiveUninstallRequestAsync(CancellationToken ct = default) =>
            Task.FromResult(_uninstallRequests.FirstOrDefault(r => r.Status == "Pending"));

        public Task SaveUninstallRequestAsync(PendingUnlockRequest request, CancellationToken ct = default)
        {
            _uninstallRequests.Add(request);
            return Task.CompletedTask;
        }

        public Task UpdateUninstallRequestStatusAsync(string id, string status, CancellationToken ct = default)
        {
            var idx = _uninstallRequests.FindIndex(r => r.Id == id);
            if (idx >= 0)
            {
                _uninstallRequests[idx] = _uninstallRequests[idx] with { Status = status };
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTrustedTimeProvider(DateTimeOffset initialUtc) : ITrustedTimeProvider
    {
        private DateTimeOffset _nowUtc = initialUtc;
        public bool ClockIntegrityValid { get; set; } = true;
        public bool HasVerifiedNetworkTime { get; set; } = true;

        public void Advance(TimeSpan delta) => _nowUtc = _nowUtc.Add(delta);

        public Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_nowUtc);

        public Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ClockIntegrityValid);
    }

    private sealed class NoOpBlackBoxRecorder : IBlackBoxRecorder
    {
        public Task RecordEventAsync(DiagnosticSeverity severity, string source, string message, string? metadataJson = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RecordTamperAttemptAsync(string source, string description, string? forensicPayload = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class SpySystemAclGateway : ISafeSystemAclGateway
    {
        public List<string> RestoredServices { get; } = [];
        public List<string> RestoredInstallDirectories { get; } = [];
        public List<string> RestoredDataDirectories { get; } = [];
        public List<string> UnregisteredSafeBootServices { get; } = [];

        public Task<ShieldResult> LockDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(ShieldResult.Ok("Spy"));

        public Task<ShieldResult> RestoreDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            RestoredDataDirectories.Add(directoryPath);
            return Task.FromResult(ShieldResult.Ok("Spy"));
        }

        public Task<ShieldResult> LockServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default) =>
            Task.FromResult(ShieldResult.Ok("Spy"));

        public Task<ShieldResult> RestoreServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
        {
            RestoredServices.Add(serviceName);
            return Task.FromResult(ShieldResult.Ok("Spy"));
        }

        public Task<ShieldResult> LockInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(ShieldResult.Ok("Spy"));

        public Task<ShieldResult> RestoreInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            RestoredInstallDirectories.Add(directoryPath);
            return Task.FromResult(ShieldResult.Ok("Spy"));
        }

        public Task<ShieldResult> RegisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default) =>
            Task.FromResult(ShieldResult.Ok("Spy"));

        public Task<ShieldResult> UnregisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
        {
            UnregisteredSafeBootServices.AddRange(serviceNames);
            return Task.FromResult(ShieldResult.Ok("Spy"));
        }

        public Task<bool> AreSafeBootServicesRegisteredAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
