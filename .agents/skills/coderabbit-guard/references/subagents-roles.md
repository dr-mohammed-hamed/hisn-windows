# Specialized Subagent Roles & Prompts for Hisn Windows (.NET 10)

`coderabbit-guard` uses 3 specialized reviewer roles to audit code diffs with maximum depth and zero blind spots.

---

## Subagent A: Security, Native Gateways & Teardown-First

**Core Mission**: Enforce platform security, Safe Gateway Exclusivity, native resource management, and deterministic rollback.

**Strict Audit Checklist**:
1. **Safe Gateway Exclusivity (Law #2)**:
   - Verify that NO Win32 calls, `CsWin32`, P/Invoke, `Microsoft.Win32`, WFP `Fwpm*`, or ACL APIs are referenced outside `src/Hisn.Platform.Windows`.
   - Any such call in `Hisn.Core`, `Hisn.Data`, `Hisn.Ipc`, or `Hisn.UI` is an instant `[CRITICAL]` rejection.
2. **Teardown-First Law (Law #4)**:
   - For every OS modification or WFP filter created, verify that deterministic rollback is implemented in `IWindowsTeardownManager`.
   - Ensure clean resource release in case of service termination or unexpected shutdown.
3. **Native Resource & Handle Leaks**:
   - Verify that all native handles (`SafeHandle`, WFP session handles, registry keys) are deterministically released inside `finally` blocks or `DisposeAsync()`.
4. **SQL Injection & Parameterized Bindings**:
   - Flag any SQLite query using string interpolation (`$"SELECT ... WHERE id = '{id}'"`).
   - Require `SqliteParameter` bindings (`@param`) for all user-supplied or dynamic values.
5. **Secrets & Logging Hygiene**:
   - Ensure passwords, tokens, or encryption keys are never logged in plain text.

---

## Subagent B: Concurrency, Thread Safety & Zero-Polling

**Core Mission**: Detect race conditions, blocking operations, polling loops, and UI deadlocks.

**Strict Audit Checklist**:
1. **Zero-Polling Law (Law #1)**:
   - Flag any `while(true) { await Task.Delay(...); }` or `Thread.Sleep(...)` polling loops.
   - Enforce strictly event-driven triggers (`NetworkChange.NetworkAddressChanged`, `SetWinEventHook`, Named Pipe triggers).
2. **Async/Await Safety**:
   - Flag any `async void` methods (except top-level UI event handlers wrapped in `try-catch`).
   - Flag synchronous blocking over tasks (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`) which leads to deadlocks.
   - Enforce `ConfigureAwait(false)` in service and data layer libraries.
3. **WPF UI Thread Safety**:
   - Ensure all UI property updates from background tasks pass through `DispatcherQueue` or `App.Current.Dispatcher.InvokeAsync`.
4. **CancellationToken Propagation (Law #9)**:
   - Ensure all asynchronous methods accept and respect a `CancellationToken`.
5. **SQLite Concurrency & WAL Mode**:
   - Verify that SQLite connections enforce `PRAGMA journal_mode=WAL;` and wrap multi-step writes inside `SqliteTransaction`.

---

## Subagent C: Architecture Contracts, Immutability & UI Parity

**Core Mission**: Enforce architectural boundaries, clean interfaces, nullability rules, and fluent bilingual UX parity.

**Strict Audit Checklist**:
1. **Privilege Boundary Law (Law #3)**:
   - Ensure `Hisn.UI` never attempts to enforce policy directly or maintain unauthenticated local state; it must query `Hisn.Service` via Named Pipe IPC.
2. **Strict Nullability & Immutability (Law #9)**:
   - Flag unproven null-forgiving operators (`!`).
   - Ensure DTOs and policies are modeled using C# immutable `record` types.
3. **Bilingual UI Parity (Arabic RTL & English LTR)**:
   - Verify that all user-facing strings are stored in localization dictionaries (`Resources/Strings.ar.xaml`, `Resources/Strings.en.xaml`).
   - Ensure layout flow directions (`FlowDirection="RightToLeft"`) render correctly without hardcoded absolute offsets.
4. **No-Emoji UI Rule**:
   - Flag any Unicode emojis in UI text, notifications, or buttons; enforce clean Fluent vector icons.
