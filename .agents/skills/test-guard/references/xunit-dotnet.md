# xUnit & .NET 10 Testing Patterns for Hisn Windows

This reference provides concrete patterns for writing and reviewing test suites in `tests/Hisn.*.Tests` using xUnit, FluentAssertions, and architectural guardrails.

---

## 1. Test Architecture & Boundaries

The Hisn test suite is split into:
- `tests/Hisn.Core.Tests`: Pure unit tests for domain entities, transition guards, and immutable record logic. Fast, zero I/O, zero native dependencies.
- `tests/Hisn.Data.Tests`: Integration tests for SQLite WAL migrations and parameterized repositories using SQLite in-memory or temp databases.
- `tests/Hisn.Architecture.Tests`: Architectural barrier tests ensuring strict layer boundaries (e.g. `Hisn.Core` must not reference `Hisn.Platform.Windows` or Win32 APIs).
- `tests/Hisn.Platform.Windows.Tests`: Platform tests designed to run safely in isolated environments.

---

## 2. Essential Testing Patterns

### A. Testing Asynchronous Methods with CancellationToken
Always supply a test `CancellationToken` or test timeout to prevent tests from hanging:
```csharp
[Fact]
public async Task ProtectAsync_WhenCalled_TransitionsStateToActive()
{
    // Arrange
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var guard = new ProtectionTransitionGuard();

    // Act
    var result = await guard.RequestTransitionAsync(ProtectionState.Active, cts.Token);

    // Assert
    result.Should().BeTrue();
}
```

### B. Testing Immutability & Record Equality
Leverage C# record value semantics:
```csharp
[Fact]
public void PolicySnapshot_ShouldBeImmutable()
{
    var original = new PolicySnapshot(IsDnsLocked: true, FilterMode: DnsMode.Family);
    var updated = original with { IsDnsLocked = false };

    original.IsDnsLocked.Should().BeTrue();
    updated.IsDnsLocked.Should().BeFalse();
}
```

### C. Testing SQLite Operations (WAL & Transactions)
Use in-memory connections with shared cache or temp WAL database files for data tests:
```csharp
[Fact]
public async Task Migration_ShouldApplyForwardOnlySchemaV1()
{
    using var connection = new SqliteConnection("Data Source=:memory:;Mode=Memory;Cache=Shared");
    await connection.OpenAsync();

    var migrator = new SqliteSchemaMigrator(connection);
    await migrator.MigrateToLatestAsync();

    // Verify tables exist
    using var cmd = connection.CreateCommand();
    cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='events';";
    var count = (long)(await cmd.ExecuteScalarAsync())!;
    count.Should().Be(1);
}
```

---

## 3. Anti-Patterns to Flag

1. **Mocking Internal Concrete Classes**:
   - Mock ONLY at external interfaces (`IBlackBoxRecorder`, `ITrustedTimeProvider`). Never mock domain entity internals or records.
2. **Missing Async Await**:
   - Never write `[Fact] public void TestAsync()` that uses `.Result` or `.Wait()`. Always write `[Fact] public async Task TestAsync()`.
3. **Hardcoded Wall-Clock Timers**:
   - Never use `DateTime.Now` in test assertions. Inject a mock or test `ITrustedTimeProvider` or use monotonic durations.
4. **Ignoring Architecture Tests**:
   - Any test change that introduces new project dependencies must be verified against `Hisn.Architecture.Tests`.
