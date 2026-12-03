using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Hisn.Tests;

public sealed class DataPersistenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public DataPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"HisnTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "hisn_test.db");
    }

    [Fact]
    public async Task MigrateAsync_SetsTargetVersion_AndIsIdempotent()
    {
        var factory = new SqliteConnectionFactory(_dbPath);
        var migrator = new SqliteSchemaMigrator(factory);

        await migrator.MigrateAsync();
        var versionAfterFirst = await migrator.GetCurrentVersionAsync();
        await migrator.MigrateAsync();
        var versionAfterSecond = await migrator.GetCurrentVersionAsync();

        Assert.Equal(migrator.TargetVersion, versionAfterFirst);
        Assert.Equal(migrator.TargetVersion, versionAfterSecond);
    }

    [Fact]
    public async Task PolicyRepository_ReturnsDefaultInitially_AndRoundTripsModifiedBundle()
    {
        var factory = new SqliteConnectionFactory(_dbPath);
        var migrator = new SqliteSchemaMigrator(factory);
        await migrator.MigrateAsync();

        var repo = new SqlitePolicyRepository(factory);
        var initial = await repo.GetActivePolicyAsync();
        Assert.Equal(DevicePolicyBundle.Default.FamilyDnsProvider, initial.FamilyDnsProvider);
        Assert.Equal(DevicePolicyBundle.Default.DnsProtectionMode, initial.DnsProtectionMode);

        var updated = initial with
        {
            FamilyDnsProvider = FamilyDnsProvider.CleanBrowsingFamily,
            LockNewInstalls = true,
            CurfewConfig = new CurfewConfig(true, new TimeSpan(23, 0, 0), new TimeSpan(5, 30, 0), 10),
            WaqfaConfig = new WaqfaConfig(true, 30, 5, true),
            Version = 2,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await repo.SavePolicyAsync(updated);
        var reloaded = await repo.GetActivePolicyAsync();

        Assert.Equal(FamilyDnsProvider.CleanBrowsingFamily, reloaded.FamilyDnsProvider);
        Assert.True(reloaded.LockNewInstalls);
        Assert.True(reloaded.CurfewConfig.Enabled);
        Assert.True(reloaded.WaqfaConfig.Enabled);
        Assert.Equal(2, reloaded.Version);
    }

    [Fact]
    public async Task DiagnosticRepository_AppendsEvents_AndReturnsDescendingById()
    {
        var factory = new SqliteConnectionFactory(_dbPath);
        var migrator = new SqliteSchemaMigrator(factory);
        await migrator.MigrateAsync();

        var repo = new SqliteDiagnosticRepository(factory);
        await repo.AppendEventAsync(new DiagnosticEvent(0, DateTimeOffset.UtcNow, DiagnosticSeverity.Info, "TestSource", "First event", null));
        await repo.AppendEventAsync(new DiagnosticEvent(0, DateTimeOffset.UtcNow, DiagnosticSeverity.Warning, "TestSource", "Second event", null));

        var events = await repo.GetRecentEventsAsync(10);

        Assert.Equal(2, events.Count);
        Assert.Equal("Second event", events[0].Message);
        Assert.Equal("First event", events[1].Message);
        Assert.True(events[0].Id > events[1].Id);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
