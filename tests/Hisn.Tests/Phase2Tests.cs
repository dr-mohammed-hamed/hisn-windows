using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Dns;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Hisn.Service.Shields;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public static class DnsTestPacketBuilder
{
    public static byte[] BuildQueryPacket(string domain, ushort qType = DnsWireCodec.TypeA, ushort txId = 0x1234)
    {
        var bytes = new List<byte>(64)
        {
            (byte)(txId >> 8), (byte)(txId & 0xFF),
            0x01, 0x00, // Standard query with RD=1
            0x00, 0x01, // QDCOUNT = 1
            0x00, 0x00, // ANCOUNT = 0
            0x00, 0x00, // NSCOUNT = 0
            0x00, 0x00  // ARCOUNT = 0
        };

        foreach (var label in domain.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var labelBytes = Encoding.ASCII.GetBytes(label);
            bytes.Add((byte)labelBytes.Length);
            bytes.AddRange(labelBytes);
        }

        bytes.Add(0x00); // Root label
        bytes.Add((byte)(qType >> 8));
        bytes.Add((byte)(qType & 0xFF));
        bytes.Add(0x00);
        bytes.Add(0x01); // QCLASS = IN
        return [.. bytes];
    }
}

public sealed class DnsWireCodecTests
{
    [Fact]
    public void TryParseQuestion_ParsesDomainAndQType_AndRejectsMalformedPacketsWithoutThrowing()
    {
        var packet = DnsTestPacketBuilder.BuildQueryPacket("www.reddit.com", DnsWireCodec.TypeA, txId: 0xABCD);

        var parsed = DnsWireCodec.TryParseQuestion(packet, out var question);

        Assert.True(parsed);
        Assert.NotNull(question);
        Assert.Equal((ushort)0xABCD, question.TransactionId);
        Assert.Equal("www.reddit.com", question.QName);
        Assert.Equal(DnsWireCodec.TypeA, question.QType);
        Assert.Equal((ushort)1, question.QClass);
        Assert.Equal(packet.Length, question.QuestionEndOffset);

        // Malformed / truncated / cyclic compression pointer checks
        Assert.False(DnsWireCodec.TryParseQuestion([], out _));
        Assert.False(DnsWireCodec.TryParseQuestion(packet.AsSpan(0, 10), out _));
        Assert.False(DnsWireCodec.TryParseQuestion(packet.AsSpan(0, packet.Length - 2), out _));

        byte[] pointerLoop = [0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01];
        Assert.False(DnsWireCodec.TryParseQuestion(pointerLoop, out _));
    }

    [Fact]
    public void BuildSinkholeResponse_ReturnsZeroIpForAAndAaaa_AndNoDataForHttps()
    {
        var queryA = DnsTestPacketBuilder.BuildQueryPacket("www.reddit.com", DnsWireCodec.TypeA);
        Assert.True(DnsWireCodec.TryParseQuestion(queryA, out var qA));
        Assert.NotNull(qA);
        var respA = DnsWireCodec.BuildSinkholeResponse(queryA, qA);

        Assert.Equal(0x81, respA[2]);
        Assert.Equal(0x80, respA[3]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(respA.AsSpan(6, 2)));
        Assert.Equal([0, 0, 0, 0], respA[^4..]);

        var queryAaaa = DnsTestPacketBuilder.BuildQueryPacket("www.reddit.com", DnsWireCodec.TypeAaaa);
        Assert.True(DnsWireCodec.TryParseQuestion(queryAaaa, out var qAaaa));
        Assert.NotNull(qAaaa);
        var respAaaa = DnsWireCodec.BuildSinkholeResponse(queryAaaa, qAaaa);

        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(respAaaa.AsSpan(6, 2)));
        Assert.All(respAaaa[^16..], b => Assert.Equal((byte)0, b));

        var queryHttps = DnsTestPacketBuilder.BuildQueryPacket("www.reddit.com", DnsWireCodec.TypeHttps);
        Assert.True(DnsWireCodec.TryParseQuestion(queryHttps, out var qHttps));
        Assert.NotNull(qHttps);
        var respHttps = DnsWireCodec.BuildSinkholeResponse(queryHttps, qHttps);

        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(respHttps.AsSpan(6, 2)));
    }

    [Fact]
    public void BuildStaticIpResponse_ReturnsGoogleSafeSearchVip()
    {
        var query = DnsTestPacketBuilder.BuildQueryPacket("www.google.com", DnsWireCodec.TypeA);
        Assert.True(DnsWireCodec.TryParseQuestion(query, out var q));
        Assert.NotNull(q);
        Assert.True(SafeSearchVipCatalog.TryGetVip(q.QName, q.QType, YouTubeRestrictedLevel.Strict, out var vip));

        var response = DnsWireCodec.BuildStaticIpResponse(query, q, vip);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6, 2)));
        Assert.Equal(IPAddress.Parse("216.239.38.120").GetAddressBytes(), response[^4..]);
    }

    [Fact]
    public void DomainMatchesRule_MatchesSubdomainsSafely_WithoutSuffixFalsePositives()
    {
        Assert.True(DnsWireCodec.DomainMatchesRule("reddit.com", "reddit.com"));
        Assert.True(DnsWireCodec.DomainMatchesRule("old.reddit.com", "reddit.com"));
        Assert.True(DnsWireCodec.DomainMatchesRule("WWW.OLD.REDDIT.COM", "https://*.reddit.com/r/all"));
        Assert.False(DnsWireCodec.DomainMatchesRule("myreddit.com", "reddit.com"));
    }
}

public sealed class ProcessGuardTests
{
    [Fact]
    public void EvaluateProcessNameAndPath_DetectsTorAndBypassTools_AndHonorsAllowlist()
    {
        var defaultConfig = ProcessGuardConfig.Default;

        Assert.True(ProcessGuardShield.EvaluateProcessNameAndPath(
            "tor",
            @"C:\Users\X\Desktop\Tor Browser\Browser\TorBrowser\Tor\tor.exe",
            defaultConfig));

        Assert.False(ProcessGuardShield.EvaluateProcessNameAndPath(
            "firefox",
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
            defaultConfig));

        Assert.True(ProcessGuardShield.EvaluateProcessNameAndPath(
            "firefox",
            @"C:\Users\X\Desktop\Tor Browser\Browser\firefox.exe",
            defaultConfig));

        Assert.True(ProcessGuardShield.EvaluateProcessNameAndPath(
            "psiphon3",
            null,
            defaultConfig));

        var allowlistedConfig = defaultConfig with
        {
            AllowlistedProcessNames = ["psiphon3"]
        };

        Assert.False(ProcessGuardShield.EvaluateProcessNameAndPath(
            "psiphon3",
            null,
            allowlistedConfig));
    }
}

public sealed class GuardianLockAndMigrationV2Tests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly SqliteConnectionFactory _connectionFactory;

    public GuardianLockAndMigrationV2Tests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"hisn_phase2_test_{Guid.NewGuid():N}.db");
        _connectionFactory = new SqliteConnectionFactory(_tempDbPath);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _tempDbPath, $"{_tempDbPath}-wal", $"{_tempDbPath}-shm" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore temp cleanup errors
            }
        }
    }

    [Fact]
    public async Task MigrationV2_AndGuardianPinAndCooldown_EnforceSecurityContracts()
    {
        var migrator = new SqliteSchemaMigrator(_connectionFactory);
        await migrator.MigrateAsync();
        Assert.Equal(migrator.TargetVersion, await migrator.GetCurrentVersionAsync());

        var authRepo = new SqliteGuardianAuthRepository(_connectionFactory);
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        var timeProvider = new StubTrustedTimeProvider(DateTimeOffset.UtcNow);
        var recorder = new SpyRecorder();
        var lockService = new GuardianLockService(authRepo, guard, timeProvider, recorder);

        // 1. Set PIN + Cooldown
        var setOk = await lockService.SetGuardianLockAsync("4829", cooldownMinutes: 15, currentPin: null);
        Assert.True(setOk.Success);

        // 1b. Raising cooldown when PIN is set without currentPin is rejected
        var raiseWithoutPin = await lockService.SetGuardianLockAsync(null, cooldownMinutes: 60, currentPin: null);
        Assert.False(raiseWithoutPin.Success);

        // 2. Wrong PIN rejected and logs CriticalTamper
        var wrongPinResult = await lockService.RequestOrClaimUnlockAsync("0000", "Test wrong PIN");
        Assert.False(wrongPinResult.Success);
        Assert.Equal("InvalidPin", wrongPinResult.Status);
        Assert.Null(wrongPinResult.Token);
        Assert.Equal(2, recorder.TamperEvents.Count);

        // 3. Correct PIN issues valid HMAC-signed ProtectionTransitionToken
        var rightPinResult = await lockService.RequestOrClaimUnlockAsync("4829", "Guardian override");
        Assert.True(rightPinResult.Success);
        Assert.NotNull(rightPinResult.Token);
        Assert.True(guard.ValidateTransitionToken(rightPinResult.Token, DateTimeOffset.UtcNow));

        // 4. Cooldown mode starts pending request and blocks early claim
        var cooldownStart = await lockService.RequestOrClaimUnlockAsync(pin: null, "User cooldown request");
        Assert.False(cooldownStart.Success);
        Assert.Equal("CooldownStarted", cooldownStart.Status);
        Assert.True(cooldownStart.RemainingSeconds > 0);

        var earlyClaim = await lockService.RequestOrClaimUnlockAsync(pin: null, "Early claim attempt");
        Assert.False(earlyClaim.Success);
        Assert.Equal("CooldownPending", earlyClaim.Status);
        Assert.Null(earlyClaim.Token);

        // 5. Switch to Cooldown-only mode using valid PIN, then verify unauthenticated bypass is blocked
        var cooldownOnly = await lockService.SetGuardianLockAsync(string.Empty, cooldownMinutes: 15, currentPin: "4829");
        Assert.True(cooldownOnly.Success);

        var bypassAttempt = await lockService.SetGuardianLockAsync(null, cooldownMinutes: 0, currentPin: null);
        Assert.False(bypassAttempt.Success);
        Assert.Equal("TransitionTokenRequired", bypassAttempt.Status);

        var validBypassWithToken = await lockService.SetGuardianLockAsync(
            null,
            cooldownMinutes: 0,
            currentPin: null,
            transitionToken: rightPinResult.Token);
        Assert.True(validBypassWithToken.Success);

        // 6. PIN brute-force lockout after 5 failed attempts
        var setPinAgain = await lockService.SetGuardianLockAsync("7391", cooldownMinutes: 0, currentPin: null);
        Assert.True(setPinAgain.Success);
        for (var i = 0; i < 5; i++)
        {
            var bad = await lockService.RequestOrClaimUnlockAsync("9999", "Brute force test");
            Assert.False(bad.Success);
        }

        var lockedOut = await lockService.RequestOrClaimUnlockAsync("7391", "Should be locked out");
        Assert.False(lockedOut.Success);
        Assert.Equal("PinLockedOut", lockedOut.Status);
    }

    [Fact]
    public void ComputeRemainingMilliseconds_ResistsRebootUptimeReset()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var req = new PendingUnlockRequest(
            Id: "req1",
            RequestedAtUtc: nowUtc.AddMinutes(-1),
            UnlockAtUtc: nowUtc.AddMinutes(14),
            RequestedUptimeMs: 500_000,
            RequiredWaitMs: 900_000,
            Reason: "Test reboot",
            Status: "Pending");

        // Simulated reboot where uptime reset to 10_000ms and clock was moved past UnlockAtUtc
        var remaining = GuardianLockService.ComputeRemainingMilliseconds(req, nowUtc.AddMinutes(30), nowUptimeMs: 10_000);
        Assert.Equal(890_000, remaining);
    }

    [Fact]
    public void DiagnosticsBundleExporter_RejectsUncTraversalAndSystemPaths()
    {
        Assert.False(DiagnosticsBundleExporter.TryResolveSafeOutputDirectory(@"\\attacker\share", out _, out _));
        Assert.False(DiagnosticsBundleExporter.TryResolveSafeOutputDirectory(@"C:\Temp\..\Windows", out _, out _));
        Assert.False(DiagnosticsBundleExporter.TryResolveSafeOutputDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out _, out _));
        Assert.True(DiagnosticsBundleExporter.TryResolveSafeOutputDirectory(string.Empty, out var defaultDir, out _));
        Assert.EndsWith("exports", defaultDir, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubTrustedTimeProvider(DateTimeOffset initialUtc) : ITrustedTimeProvider
    {
        public Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(initialUtc);

        public Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class SpyRecorder : IBlackBoxRecorder
    {
        public List<DiagnosticEvent> TamperEvents { get; } = [];

        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default)
        {
            TamperEvents.Add(DiagnosticEvent.Create(DiagnosticSeverity.CriticalTamper, source, description, forensicPayload));
            return Task.CompletedTask;
        }
    }
}

public sealed class LocalDnsProxyLoopbackTests
{
    [Fact]
    public async Task LocalDnsProxy_BlocksCustomBlocklistDomain_AndEnforcesSafeSearchVipOverUdp()
    {
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["blocked-test.example"]
        };
        proxy.UpdateRuntimePolicy(policy);

        var started = await proxy.TryStartAsync();
        Assert.True(started);
        Assert.True(proxy.BoundPort > 0);

        try
        {
            using var client = new UdpClient();
            var serverEp = new IPEndPoint(IPAddress.Loopback, proxy.BoundPort);

            // 1. Custom Blocklist query -> 0.0.0.0
            var blockedQuery = DnsTestPacketBuilder.BuildQueryPacket("blocked-test.example", DnsWireCodec.TypeA, txId: 0x4242);
            await client.SendAsync(blockedQuery, serverEp);
            var blockedResp = (await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;

            Assert.Equal([0, 0, 0, 0], blockedResp[^4..]);
            Assert.Equal(1, proxy.BlockedQueriesCount);

            // 2. Universal SafeSearch query -> 216.239.38.120
            var googleQuery = DnsTestPacketBuilder.BuildQueryPacket("www.google.com", DnsWireCodec.TypeA, txId: 0x4343);
            await client.SendAsync(googleQuery, serverEp);
            var googleResp = (await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;

            Assert.Equal(IPAddress.Parse("216.239.38.120").GetAddressBytes(), googleResp[^4..]);
            Assert.Equal(2, proxy.TotalQueriesCount);

            // 3. Multi-question smuggling packet (QDCOUNT = 2) -> dropped (no TotalQueries increment)
            var smuggled = DnsTestPacketBuilder.BuildQueryPacket("allowed.example", DnsWireCodec.TypeA, txId: 0x4444);
            smuggled[5] = 0x02;
            await client.SendAsync(smuggled, serverEp);
            await Task.Delay(100);
            Assert.Equal(2, proxy.TotalQueriesCount);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task LocalDnsProxyServer_TcpBlockedDomain_ReturnsSinkholeResponse()
    {
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["blocked-tcp-test.example"]
        };
        proxy.UpdateRuntimePolicy(policy);

        var started = await proxy.TryStartAsync();
        Assert.True(started);
        Assert.True(proxy.BoundPort > 0);

        try
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(IPAddress.Loopback, proxy.BoundPort).WaitAsync(TimeSpan.FromSeconds(3));
            var stream = tcpClient.GetStream();

            var queryPacket = DnsTestPacketBuilder.BuildQueryPacket("blocked-tcp-test.example", DnsWireCodec.TypeA, txId: 0x5151);
            var lengthPrefix = new byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(lengthPrefix, (ushort)queryPacket.Length);

            await stream.WriteAsync(lengthPrefix);
            await stream.WriteAsync(queryPacket);
            await stream.FlushAsync();

            var replyLengthBuffer = new byte[2];
            await stream.ReadExactlyAsync(replyLengthBuffer).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            var replyLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(replyLengthBuffer);
            Assert.True(replyLength >= 12);

            var reply = new byte[replyLength];
            await stream.ReadExactlyAsync(reply).AsTask().WaitAsync(TimeSpan.FromSeconds(3));

            Assert.True(DnsWireCodec.IsSinkholeResponse(reply));
            Assert.Equal([0, 0, 0, 0], reply[^4..]);
            Assert.Equal(1, proxy.BlockedQueriesCount);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task LocalDnsProxyServer_TcpMalformedFrameLength_ClosesCleanlyWithoutCrashing()
    {
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);

        var started = await proxy.TryStartAsync();
        Assert.True(started);
        Assert.True(proxy.BoundPort > 0);

        try
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(IPAddress.Loopback, proxy.BoundPort).WaitAsync(TimeSpan.FromSeconds(3));
            var stream = tcpClient.GetStream();

            // Send invalid 2-byte length (< 12 bytes)
            var invalidLengthPrefix = new byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(invalidLengthPrefix, 4);
            await stream.WriteAsync(invalidLengthPrefix);
            await stream.FlushAsync();

            var readBuffer = new byte[16];
            var bytesRead = await stream.ReadAsync(readBuffer).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, bytesRead);
            Assert.True(proxy.IsRunning);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }
}

public sealed class ProcessGuardThrottleTests
{
    [Fact]
    public async Task ProtectionSelfHealService_RunHealAsync_ThrottlesProcessGuardWithin500Ms()
    {
        var spyProcessGateway = new SpyProcessGuardGateway();
        var recorder = new NoOpBlackBoxRecorder();
        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        var policy = DevicePolicyBundle.Default with
        {
            ProcessGuard = ProcessGuardConfig.Default with { Enabled = true }
        };

        using var engine = new ProtectionEngine([], guard, recorder, policy);
        var processGuardShield = new ProcessGuardShield(
            spyProcessGateway,
            recorder,
            NullLogger<ProcessGuardShield>.Instance);

        using var selfHeal = new ProtectionSelfHealService(
            engine,
            new StubNetworkGateway(),
            new StubWfpGateway(),
            new StubBrowserPolicyGateway(),
            new StubPlatformTamperMonitor(),
            guard,
            recorder,
            localDnsProxy: null,
            processGuardShield: processGuardShield,
            logger: NullLogger<ProtectionSelfHealService>.Instance);

        await selfHeal.RunHealAsync(HealTrigger.ProcessGuard);
        await selfHeal.RunHealAsync(HealTrigger.ProcessGuard);

        Assert.Equal(1, spyProcessGateway.GetRunningProcessesCallCount);
    }

    private sealed class SpyProcessGuardGateway : ISafeProcessGuardGateway
    {
        private int _getRunningProcessesCallCount;

        public int GetRunningProcessesCallCount => Volatile.Read(ref _getRunningProcessesCallCount);

        public IReadOnlyList<RunningProcessSnapshot> GetRunningProcesses(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _getRunningProcessesCallCount);
            return [];
        }

        public bool TryTerminateProcessTree(int processId, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }

    private sealed class NoOpBlackBoxRecorder : IBlackBoxRecorder
    {
        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}

public sealed class DiagnosticsBundleExporterHardeningTests
{
    [Fact]
    public async Task ExportAsync_RejectsBlockedRoot_AndProducesUniqueZipFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"HisnDiagExportTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
            var recorder = new NoOpRecorder();
            using var engine = new ProtectionEngine([], guard, recorder, DevicePolicyBundle.Default);
            using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
            await using var proxy = new LocalDnsProxyServer(forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);
            var exporter = new DiagnosticsBundleExporter(engine, new StubDiagnosticRepo(), new StubEnvironmentAuditor(), proxy);

            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var blockedResult = await exporter.ExportAsync(windowsDir);
            Assert.False(blockedResult.Success);
            Assert.Null(blockedResult.ZipFilePath);

            var first = await exporter.ExportAsync(tempRoot);
            var second = await exporter.ExportAsync(tempRoot);

            Assert.True(first.Success);
            Assert.True(second.Success);
            Assert.NotNull(first.ZipFilePath);
            Assert.NotNull(second.ZipFilePath);
            Assert.NotEqual(first.ZipFilePath, second.ZipFilePath);
            Assert.True(File.Exists(first.ZipFilePath));
            Assert.True(File.Exists(second.ZipFilePath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class NoOpRecorder : IBlackBoxRecorder
    {
        public Task RecordEventAsync(DiagnosticSeverity severity, string source, string message, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecordTamperAttemptAsync(string source, string description, string? forensicPayload = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubDiagnosticRepo : IDiagnosticRepository
    {
        public Task AppendEventAsync(DiagnosticEvent evt, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DiagnosticEvent>> GetRecentEventsAsync(int maxCount = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DiagnosticEvent>>([]);
    }

    private sealed class StubEnvironmentAuditor : IOsEnvironmentAuditor
    {
        public OsEnvironmentReport AuditEnvironment() =>
            new("Windows Test", new Version(10, 0, 22621), true, false, false, "TestUser");
    }
}
