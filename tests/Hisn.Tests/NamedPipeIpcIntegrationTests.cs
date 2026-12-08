using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Dns;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Hisn.Service.Shields;
using Hisn.Service.Strategies;
using Hisn.UI.Services;
using Hisn.Watchdog.HostedServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public sealed class NamedPipeIpcIntegrationTests : IAsyncLifetime, IDisposable
{
    private static readonly JsonSerializerOptions BomTestJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _tempDir;
    private readonly string _pipeName;
    private readonly ProtectionEngine _engine;
    private readonly GuardianLockService _guardianLockService;
    private readonly TrustedTimeProvider _trustedTimeProvider;
    private readonly UpstreamDnsForwarder _forwarder;
    private readonly LocalDnsProxyServer _dnsProxy;
    private readonly NamedPipeServerHost _server;
    private readonly NamedPipeIpcClient _client;

    public NamedPipeIpcIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"HisnIpcTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _pipeName = $"Hisn_Test_Pipe_{Guid.NewGuid():N}";

        var dbPath = Path.Combine(_tempDir, "hisn_ipc_test.db");
        var factory = new SqliteConnectionFactory(dbPath);
        var migrator = new SqliteSchemaMigrator(factory);
        migrator.MigrateAsync().GetAwaiter().GetResult();

        var policyRepo = new SqlitePolicyRepository(factory);
        var diagRepo = new SqliteDiagnosticRepository(factory);
        var authRepo = new SqliteGuardianAuthRepository(factory);
        var recorder = new DefaultBlackBoxRecorder(diagRepo, NullLogger<DefaultBlackBoxRecorder>.Instance);
        var guard = new DefaultProtectionTransitionGuard(factory, RandomNumberGenerator.GetBytes(32));
        _trustedTimeProvider = new TrustedTimeProvider(NullLogger<TrustedTimeProvider>.Instance);
        _guardianLockService = new GuardianLockService(authRepo, guard, _trustedTimeProvider, recorder);

        var strategy = new SystemAdapterDnsEngine(
            new StubNetworkGateway(),
            new StubWfpGateway(),
            new StubBrowserPolicyGateway());
        var dnsShield = new DnsProtectionShield(strategy);
        var processShield = new ProcessGuardShield(new StubProcessGuardGateway(), recorder);

        _engine = new ProtectionEngine([dnsShield, processShield], guard, recorder, DevicePolicyBundle.Default);
        _engine.ApplyPolicyAsync(DevicePolicyBundle.Default).GetAwaiter().GetResult();

        _forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        _dnsProxy = new LocalDnsProxyServer(_forwarder, NullLogger<LocalDnsProxyServer>.Instance, listenPort: 0);
        var exporter = new DiagnosticsBundleExporter(_engine, diagRepo, new StubEnvironmentAuditor(), _dnsProxy);

        _server = new NamedPipeServerHost(
            _engine,
            policyRepo,
            recorder,
            new StubIpcPipeFactory(),
            NullLogger<NamedPipeServerHost>.Instance,
            _pipeName,
            _dnsProxy,
            _guardianLockService,
            exporter);

        _client = new NamedPipeIpcClient(_pipeName);
    }

    public async Task InitializeAsync()
    {
        await _server.StartAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _server.Dispose();
        _engine.Dispose();
        _guardianLockService.Dispose();
        _trustedTimeProvider.Dispose();
        _dnsProxy.Dispose();
        _forwarder.Dispose();
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.StopAsync(CancellationToken.None);
        Dispose();

        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PingServiceAsync_ReturnsTrue()
    {
        var alive = await _client.PingServiceAsync();
        Assert.True(alive);
    }

    [Fact]
    public async Task WatchdogPingProtectionServiceAsync_SucceedsAgainstNamedPipeServerHost()
    {
        var alive = await WatchdogMonitoringService.PingProtectionServiceAsync(
            CancellationToken.None,
            _pipeName,
            NullLogger.Instance);

        Assert.True(alive);
    }

    [Fact]
    public async Task WatchdogPingProtectionServiceAsync_SucceedsWhenServerEmitsUtf8Bom()
    {
        var bomPipeName = $"Hisn_Watchdog_Bom_Test_{Guid.NewGuid():N}";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var pipeServer = new NamedPipeServerStream(
            bomPipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var serverTask = Task.Run(async () =>
        {
            await pipeServer.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(pipeServer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(requestLine);
            var envelope = JsonSerializer.Deserialize<IpcEnvelope<PingRequest>>(requestLine, BomTestJsonOptions);
            Assert.NotNull(envelope);

            var response = IpcResponse.Ok<bool?>(envelope.CorrelationId, true);
            var json = JsonSerializer.Serialize(response, BomTestJsonOptions);

            await using var writer = new StreamWriter(pipeServer, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(json.AsMemory(), cts.Token);
        }, cts.Token);

        var alive = await WatchdogMonitoringService.PingProtectionServiceAsync(
            cts.Token,
            bomPipeName,
            NullLogger.Instance);

        await serverTask;
        Assert.True(alive);
    }

    [Fact]
    public async Task GetProtectionSnapshotAsync_ReturnsValidSnapshotMatchingPolicy()
    {
        var snapshot = await _client.GetProtectionSnapshotAsync();

        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsOverallProtected);
        Assert.Equal(_engine.CurrentPolicy.FamilyDnsProvider, snapshot.ActiveProvider);
        Assert.Equal(_engine.CurrentPolicy.DnsProtectionMode, snapshot.DnsMode);
        Assert.Equal(2, snapshot.ShieldStatuses.Count);
    }

    [Fact]
    public async Task DisablingOptionalProcessGuard_KeepsOverallProtectionActive()
    {
        var unlock = await _client.RequestUnlockTokenAsync(null, "Disable optional ProcessGuard");
        Assert.True(unlock.Success);
        Assert.NotNull(unlock.Token);

        var updated = _engine.CurrentPolicy with
        {
            ProcessGuard = ProcessGuardConfig.Default with { Enabled = false },
            Version = _engine.CurrentPolicy.Version + 1
        };

        var results = await _client.RequestPolicyUpdateAsync(updated, unlock.Token);
        Assert.All(results, r => Assert.True(r.Success));

        var snapshot = await _client.GetProtectionSnapshotAsync();
        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsOverallProtected);
        Assert.Contains(snapshot.ShieldStatuses, s => s.ShieldName == "ProcessGuardShield" && s.State == ShieldState.Disabled);
    }

    [Fact]
    public async Task RequestPolicyUpdateAsync_AllowsStrengthening_AndRejectsUnauthorizedWeakening()
    {
        var strengthened = _engine.CurrentPolicy with
        {
            TamperProtectionLevel = TamperProtectionLevel.StrictGuardian,
            Version = _engine.CurrentPolicy.Version + 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var strengthenResults = await _client.RequestPolicyUpdateAsync(strengthened);
        Assert.Equal(2, strengthenResults.Count);
        Assert.All(strengthenResults, r => Assert.True(r.Success));
        Assert.Equal(TamperProtectionLevel.StrictGuardian, _engine.CurrentPolicy.TamperProtectionLevel);

        var unauthorizedWeakening = strengthened with
        {
            DnsProtectionMode = DnsProtectionMode.Off,
            Version = strengthened.Version + 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var weakenResults = await _client.RequestPolicyUpdateAsync(unauthorizedWeakening);
        Assert.Single(weakenResults);
        Assert.False(weakenResults[0].Success);
        Assert.Equal("TransitionTokenRequired", weakenResults[0].ErrorCode);
        Assert.Equal(DnsProtectionMode.FamilyEnforced, _engine.CurrentPolicy.DnsProtectionMode);
    }

    [Fact]
    public async Task GuardianLock_UnlockToken_EmergencyRollback_AndDiagnosticsExport_WorkEndToEndOverIpc()
    {
        var (_, validKey) = Hisn.Core.Security.SelfControlKeyFormat.CreateNewKeyFile();
        var (_, wrongKey) = Hisn.Core.Security.SelfControlKeyFormat.CreateNewKeyFile();
        var setLock = await _client.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, validKey);
        Assert.True(setLock.Success);

        var status = await _client.GetGuardianStatusAsync();
        Assert.NotNull(status);
        Assert.Equal(SelfControlLockMode.KeyFile, status.LockMode);

        var wrongUpdate = await _client.DisableOrRotateSelfControlLockAsync(wrongKey, SelfControlLockMode.Off, null);
        Assert.False(wrongUpdate.Success);
        Assert.Equal("InvalidKeyFile", wrongUpdate.Status);

        var unlock = await _client.RequestUnlockTokenAsync(validKey, "Integration test rollback");
        Assert.True(unlock.Success);
        Assert.NotNull(unlock.Token);

        var rollbackResults = await _client.RequestEmergencyRollbackAsync("Test rollback", unlock.Token);
        Assert.All(rollbackResults, r => Assert.True(r.Success));
        Assert.Equal(DnsProtectionMode.Off, _engine.CurrentPolicy.DnsProtectionMode);

        var exportDir = Path.Combine(_tempDir, "exports");
        var exportResult = await _client.ExportDiagnosticsAsync(exportDir);
        Assert.True(exportResult.Success);
        Assert.NotNull(exportResult.ZipFilePath);
        Assert.True(File.Exists(exportResult.ZipFilePath));

        var badExport = await _client.ExportDiagnosticsAsync(@"\\attacker\share");
        Assert.False(badExport.Success);
    }

    [Fact]
    public async Task NamedPipeIpc_SelfControlLock_EnableVerifyUnlockAndEmergencyResetRoundTrip()
    {
        var (keyId, keyContent) = Hisn.Core.Security.SelfControlKeyFormat.CreateNewKeyFile();
        var enableResult = await _client.EnableSelfControlLockAsync(SelfControlLockMode.KeyFile, keyContent);
        Assert.True(enableResult.Success);

        var snapshot = await _client.GetProtectionSnapshotAsync();
        Assert.NotNull(snapshot);
        Assert.Equal(SelfControlLockMode.KeyFile, snapshot.SelfControlLockMode);
        Assert.False(snapshot.HasPendingEmergencyReset);

        var status = await _client.GetGuardianStatusAsync();
        Assert.NotNull(status);
        Assert.Equal(SelfControlLockMode.KeyFile, status.LockMode);
        Assert.Equal(keyId, status.KeyId);

        var startReset = await _client.RequestEmergencyResetAsync("Lost key in IPC test");
        Assert.True(startReset.Success);

        var afterResetSnapshot = await _client.GetProtectionSnapshotAsync();
        Assert.NotNull(afterResetSnapshot);
        Assert.True(afterResetSnapshot.HasPendingEmergencyReset);

        var cancelReset = await _client.CancelEmergencyResetAsync();
        Assert.True(cancelReset.Success);

        var disableResult = await _client.DisableOrRotateSelfControlLockAsync(keyContent, SelfControlLockMode.Off, null);
        Assert.True(disableResult.Success);
    }

    private sealed class StubEnvironmentAuditor : IOsEnvironmentAuditor
    {
        public OsEnvironmentReport AuditEnvironment() => new(
            OsDescription: "Windows 11 Test",
            OsVersion: new Version(10, 0, 22631),
            IsWindows10Or11: true,
            IsElevatedAdministrator: false,
            IsLocalSystemAccount: false,
            CurrentUserIdentity: "TestUser");
    }
}
