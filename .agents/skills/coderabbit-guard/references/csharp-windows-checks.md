# C# & Windows NT Specific Checks for Hisn Windows

This reference file contains automated checklist rules specific to .NET 10, C# 13, Windows NT, and WPF-UI.

---

## 1. Safe Windows Filtering Platform (WFP) Checks

- **Filter Cleanup Identification**:
  - Every filter added via `FwpmFilterAdd0` must have its filter ID or sublayer GUID tracked in `IWindowsTeardownManager`.
  - When calling `FwpmEngineOpen0`, ensure session flags (`FWPM_SESSION_FLAG_DYNAMIC`) are considered for crash safety where appropriate.
- **Port 53 / 853 Isolation**:
  - Ensure outbound drop filters specifically whitelist the local service process ID or authorized DNS resolvers.

---

## 2. Windows Service & Session 0 Isolation

- **No Interactive Dialogs in Service**:
  - `Hisn.Service` runs in Session 0 (`LocalSystem`). Any call to `MessageBox.Show` or user interactive prompts in `Hisn.Service` will hang indefinitely.
  - Interactive communication must be performed via IPC push to `Hisn.UI` running in the user desktop session.
- **Named Pipe Security**:
  - Named pipes created by `Hisn.Service` (`\\.\pipe\hisn_service_ipc`) must explicitly set `PipeSecurity` with strict DACLs allowing connection only from authenticated local sessions.

---

## 3. SQLite & Microsoft.Data.Sqlite Checks

- **WAL Mode Pragma**:
  - Ensure every opened SQLite connection executes:
    ```csharp
    using var cmd = connection.CreateCommand();
    cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
    await cmd.ExecuteNonQueryAsync(cancellationToken);
    ```
- **Forward-Only Schema Migrator**:
  - Schema modifications must be applied via versioned forward-only migration scripts.
  - Never run raw `ALTER TABLE` or `DROP TABLE` without transactional protection.

---

## 4. Monotonic Hardware Clock Checks

- **No Wall-Clock for Lockouts**:
  - Never use:
    ```csharp
    // ❌ Vulnerable to wall-clock manipulation:
    if (DateTime.UtcNow >= lockoutEndTime) ...
    ```
  - Always use monotonic hardware ticks:
    ```csharp
    // ✅ Tamper-resistant monotonic duration:
    long elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
    // Or Environment.TickCount64
    ```
