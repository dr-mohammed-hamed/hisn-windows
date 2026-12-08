using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Repositories;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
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
    public void ComputeRemainingMilliseconds_AfterReboot_WhenPostBootUptimeExceedsRequestedUptime_WithNetworkTime_CompletesAfter48Hours()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new PendingUnlockRequest(
            Id: "reboot-uptime-catchup",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: 3_600_000, // 1h uptime when requested
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Reboot uptime catchup test",
            Status: "Pending",
            RequestedWithNetworkTime: true);

        // Post-reboot uptime (2h) > RequestedUptimeMs (1h), so uptimeDelta >= 0 even though a reboot occurred
        var remainingMs = GuardianLockService.ComputeRemainingMilliseconds(
            request,
            now,
            nowUptimeMs: 7_200_000,
            hasVerifiedNetworkTime: true);

        Assert.Equal(0L, remainingMs);
    }

    [Fact]
    public void ComputeRemainingMilliseconds_AfterReboot_WithRebootObserved_AndNetworkTime_CompletesAfter48Hours()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new PendingUnlockRequest(
            Id: "reboot-observed-legacy",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: 3_600_000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Legacy reboot observed test",
            Status: "Pending",
            RequestedWithNetworkTime: false,
            RebootObserved: true);

        var remainingMs = GuardianLockService.ComputeRemainingMilliseconds(
            request,
            now,
            nowUptimeMs: 7_200_000,
            hasVerifiedNetworkTime: true);

        Assert.Equal(0L, remainingMs);
    }

    [Fact]
    public void ComputeRemainingMilliseconds_OfflineSpoofedPastClock_WithoutReboot_StillRequiresFullWait()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new PendingUnlockRequest(
            Id: "offline-clock-spoof",
            RequestedAtUtc: now.AddHours(-49),
            UnlockAtUtc: now.AddHours(-1),
            RequestedUptimeMs: 3_600_000,
            RequiredWaitMs: GuardianLockService.MandatoryUninstallDelayMs,
            Reason: "Offline clock spoof test",
            Status: "Pending",
            RequestedWithNetworkTime: false,
            RebootObserved: false);

        // Only 10 seconds elapsed monotonically without a reboot
        var remainingMs = GuardianLockService.ComputeRemainingMilliseconds(
            request,
            now,
            nowUptimeMs: 3_610_000,
            hasVerifiedNetworkTime: true);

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

        public Task<bool> StopServiceAsync(string serviceName, TimeSpan waitTimeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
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

    [Fact]
    public async Task StubLockStateAnchorGateway_RoundTripsProtectedBytesAndAnchor()
    {
        var gateway = new StubLockStateAnchorGateway();
        var plain = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var protectedBytes = gateway.ProtectBytes(plain, "TestPurpose");
        Assert.NotEqual(plain, protectedBytes);

        var unprotected = gateway.UnprotectBytes(protectedBytes, "TestPurpose");
        Assert.Equal(plain, unprotected);

        var snapshot = new LockStateAnchorSnapshot(
            LockMode: SelfControlLockMode.KeyFile,
            KeyId: "abcdef0123456789",
            KeyHashBase64: "hash",
            KeySaltBase64: "salt",
            StateEpoch: 2,
            HasPendingEmergencyReset: true,
            EmergencyResetUnlockAtUtc: DateTimeOffset.UtcNow.AddHours(24),
            LastTrustedUtcWatermark: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var writeResult = await gateway.WriteAnchorAsync(snapshot);
        Assert.True(writeResult.Success);

        var readBack = await gateway.ReadAnchorAsync();
        Assert.Equal(snapshot, readBack);

        var deleteResult = await gateway.DeleteAnchorForAuthorizedUninstallAsync();
        Assert.True(deleteResult.Success);
        Assert.Null(await gateway.ReadAnchorAsync());
    }

    [Fact]
    public void DefaultProtectionTransitionGuard_MigratesPlaintextHmacKeyToProtectedFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hisn_hmac_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "hisn.db");
            var legacyKeyPath = Path.Combine(tempDir, "hmac.key");
            var dpapiKeyPath = Path.Combine(tempDir, "hmac.key.dpapi");

            var originalKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(legacyKeyPath, originalKey);

            var factory = new Hisn.Data.Database.SqliteConnectionFactory(dbPath);
            var anchorGateway = new StubLockStateAnchorGateway();
            var guard1 = new DefaultProtectionTransitionGuard(factory, anchorGateway: anchorGateway);

            Assert.False(File.Exists(legacyKeyPath));
            Assert.True(File.Exists(dpapiKeyPath));

            var sig = guard1.ComputeDataHmacBase64("payload|1");
            Assert.True(guard1.VerifyDataHmacBase64("payload|1", sig));

            // Reloading from hmac.key.dpapi produces the exact same HMAC
            var guard2 = new DefaultProtectionTransitionGuard(factory, anchorGateway: anchorGateway);
            Assert.True(guard2.VerifyDataHmacBase64("payload|1", sig));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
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

    [Fact]
    public async Task TrustedTimeProvider_SetsFallbackIpOptions_AndReadsServerDateHeader()
    {
        var expectedServerUtc = new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
        Uri? capturedUri = null;
        IReadOnlyList<string>? capturedFallbackIps = null;

        using var handler = new StubHttpMessageHandler(request =>
        {
            capturedUri = request.RequestUri;
            request.Options.TryGetValue(
                new HttpRequestOptionsKey<IReadOnlyList<string>>("HisnTimeFallbackIps"),
                out capturedFallbackIps);

            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            response.Headers.Date = expectedServerUtc;
            return response;
        });

        using var httpClient = new HttpClient(handler);
        using var provider = new TrustedTimeProvider(httpClient: httpClient);

        Assert.False(provider.HasVerifiedNetworkTime);

        var actualUtc = await provider.GetCurrentTimeUtcAsync();

        Assert.True(provider.HasVerifiedNetworkTime);
        Assert.Equal(expectedServerUtc, actualUtc);
        Assert.Equal("https://family.cloudflare-dns.com/", capturedUri?.AbsoluteUri);
        Assert.NotNull(capturedFallbackIps);
        Assert.Contains("1.1.1.3", capturedFallbackIps);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    [Fact]
    public async Task RequestUninstallAsync_TieredDelay_48HoursWithoutKey_And_24HoursWithValidKey()
    {
        var repo = new InMemoryGuardianAuthRepository();
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTrustedTimeProvider(now);
        using var service = CreateGuardianLockService(repo, timeProvider);

        var (_, validKey) = Hisn.Core.Security.SelfControlKeyFormat.CreateNewKeyFile();
        var (_, wrongKey) = Hisn.Core.Security.SelfControlKeyFormat.CreateNewKeyFile();
        var setResult = await service.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, validKey);
        Assert.True(setResult.Success);

        // Wrong key is rejected
        var wrongKeyResult = await service.RequestUninstallAsync("Unauthorized attempt", wrongKey);
        Assert.False(wrongKeyResult.HasPendingUninstall);
        Assert.Equal("InvalidKeyFile", wrongKeyResult.ErrorCode);

        // Without key -> 48 hours
        var withoutKey = await service.RequestUninstallAsync("Lost key", null);
        Assert.True(withoutKey.HasPendingUninstall);
        Assert.Equal(48, withoutKey.RequiredDelayHours);
        Assert.Equal(now.AddHours(48), withoutKey.UnlockAtUtc);

        // Providing valid key later upgrades pending 48h timer to 24h
        var withKey = await service.RequestUninstallAsync("Found key", validKey);
        Assert.True(withKey.HasPendingUninstall);
        Assert.Null(withKey.ErrorCode);
        Assert.Equal(24, withKey.RequiredDelayHours);
        Assert.Equal(now.AddHours(24), withKey.UnlockAtUtc);
    }

    [Fact]
    public async Task NamedPipeServerHost_CommandPrepareUninstall_RejectsNonElevatedClient_WithAdminRequired()
    {
        var pipeName = $"Hisn_NonAdmin_Test_{Guid.NewGuid():N}";
        var repo = new InMemoryGuardianAuthRepository();
        var timeProvider = new FakeTrustedTimeProvider(DateTimeOffset.UtcNow);
        using var guardian = CreateGuardianLockService(repo, timeProvider);
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        var recorder = new NoOpBlackBoxRecorder();
        using var engine = new ProtectionEngine([], guard, recorder, DevicePolicyBundle.Default);
        var teardown = new SafeWindowsTeardownManager(
            new StubWfpGateway(),
            new StubNetworkGateway(),
            new StubBrowserPolicyGateway(),
            new StubAppFirewallWfpGateway(),
            new SpySystemAclGateway(),
            @"C:\Program Files\Hisn");

        using var server = new NamedPipeServerHost(
            engine,
            new StubPolicyRepository(),
            recorder,
            new NonElevatedIpcPipeFactory(),
            NullLogger<NamedPipeServerHost>.Instance,
            pipeName,
            guardianLockService: guardian,
            teardownManager: teardown);

        await server.StartAsync(CancellationToken.None);
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000);

            using var ioCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var envelope = IpcEnvelope.Create<object?>(IpcConstants.CommandPrepareUninstall, null);
            var json = JsonSerializer.Serialize(envelope);

            var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
            await using (writer.ConfigureAwait(false))
            {
                using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

                await writer.WriteLineAsync(json.AsMemory(), ioCts.Token);
                await writer.FlushAsync(ioCts.Token);
                var responseLine = await reader.ReadLineAsync(ioCts.Token);
                Assert.NotNull(responseLine);

                var response = JsonSerializer.Deserialize<IpcResponse<UnlockTokenResultDto>>(
                    responseLine,
                    CaseInsensitiveJsonOptions);

                Assert.NotNull(response);
                Assert.True(response.Success);
                Assert.NotNull(response.Data);
                Assert.False(response.Data.Success);
                Assert.Equal("AdminRequired", response.Data.Status);
            }
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class NonElevatedIpcPipeFactory : ISafeIpcPipeFactory
    {
        public NamedPipeServerStream CreateServerPipe(string pipeName) =>
            new(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, inBufferSize: 4096, outBufferSize: 4096);

        public bool IsCallerElevatedAdministrator(NamedPipeServerStream pipe) => false;
    }

    private sealed class StubPolicyRepository : IPolicyRepository
    {
        public Task<DevicePolicyBundle> GetActivePolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(DevicePolicyBundle.Default);

        public Task SavePolicyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
