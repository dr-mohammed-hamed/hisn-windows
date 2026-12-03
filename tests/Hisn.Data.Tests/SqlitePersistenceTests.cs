using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Hisn.Data.Tests;

public sealed class SqlitePersistenceTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqlitePersistenceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"hisn_test_{Guid.NewGuid():N}.db");
        _connectionFactory = new SqliteConnectionFactory(_tempDbPath);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (File.Exists(_tempDbPath))
            {
                File.Delete(_tempDbPath);
            }

            var walPath = $"{_tempDbPath}-wal";
            if (File.Exists(walPath))
            {
                File.Delete(walPath);
            }

            var shmPath = $"{_tempDbPath}-shm";
            if (File.Exists(shmPath))
            {
                File.Delete(shmPath);
            }
        }
        catch
        {
            // Ignore teardown cleanup errors in test temp folder
        }
    }

    [Fact]
    public async Task SchemaMigrator_AppliesMigrationsToTargetVersionSuccessfully()
    {
        var migrator = new SqliteSchemaMigrator(_connectionFactory);

        var initialVersion = await migrator.GetCurrentVersionAsync();
        Assert.Equal(0, initialVersion);

        await migrator.MigrateAsync();

        var migratedVersion = await migrator.GetCurrentVersionAsync();
        Assert.Equal(migrator.TargetVersion, migratedVersion);

        // Verify WAL mode is active
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        var journalMode = (string?)await command.ExecuteScalarAsync();
        Assert.Equal("wal", journalMode?.ToLowerInvariant());
    }

    [Fact]
    public async Task PolicyRepository_SaveAndGetActivePolicy_WorksAsExpected()
    {
        var migrator = new SqliteSchemaMigrator(_connectionFactory);
        await migrator.MigrateAsync();

        var repo = new SqlitePolicyRepository(_connectionFactory);

        // Default when empty
        var initial = await repo.GetActivePolicyAsync();
        Assert.Equal(DevicePolicyBundle.Default.DnsProtectionMode, initial.DnsProtectionMode);

        // Save custom policy
        var custom = DevicePolicyBundle.Default with
        {
            FamilyDnsProvider = FamilyDnsProvider.ControlDFamily,
            Version = 5,
            CustomBlocklist = ["badsite.com"]
        };

        await repo.SavePolicyAsync(custom);

        var retrieved = await repo.GetActivePolicyAsync();
        Assert.Equal(FamilyDnsProvider.ControlDFamily, retrieved.FamilyDnsProvider);
        Assert.Equal(5, retrieved.Version);
        Assert.Contains("badsite.com", retrieved.CustomBlocklist);
    }

    [Fact]
    public async Task DiagnosticRepository_AppendAndGetRecent_PreservesEvents()
    {
        var migrator = new SqliteSchemaMigrator(_connectionFactory);
        await migrator.MigrateAsync();

        var repo = new SqliteDiagnosticRepository(_connectionFactory);

        var event1 = DiagnosticEvent.Create(DiagnosticSeverity.Info, "TestModule", "First event");
        var event2 = DiagnosticEvent.Create(DiagnosticSeverity.CriticalTamper, "TamperWatch", "Tamper detected", "{\"actor\":\"attacker\"}");

        await repo.AppendEventAsync(event1);
        await repo.AppendEventAsync(event2);

        var recent = await repo.GetRecentEventsAsync(10);

        Assert.True(recent.Count >= 2);
        Assert.Contains(recent, e => e.Source == "TamperWatch" && e.Severity == DiagnosticSeverity.CriticalTamper);
        Assert.Contains(recent, e => e.Source == "TestModule" && e.Severity == DiagnosticSeverity.Info);
    }
}
