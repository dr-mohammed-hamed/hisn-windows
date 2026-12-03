# CodeRabbit Audit Pipeline Details for Hisn Windows (.NET 10)

This reference file defines the 5-stage automated audit pipeline used by `coderabbit-guard`.

---

## Stage 1: Diff Retrieval & Layer Chunking

1. Retrieve active git changes:
   - Working directory: `git diff HEAD` or staged `git diff --cached`.
   - Specific commit: `git show <commit_hash>`.
2. Parse added/modified chunks:
   - Separate code diffs from project files (`.csproj`, `Directory.Packages.props`, `Directory.Build.props`).
   - Group modified C# symbols (Interfaces, Classes, Records, Structs, Extension Methods).
3. Classify file layer:
   - **Domain / Core**: `src/Hisn.Core/` (Zero platform dependencies, pure logic, immutable records).
   - **Data / Persistence**: `src/Hisn.Data/` (Microsoft.Data.Sqlite, WAL mode, migrations).
   - **Platform Gateway**: `src/Hisn.Platform.Windows/` (CsWin32, P/Invoke, WFP, ACL, Registry, Teardown).
   - **IPC Boundary**: `src/Hisn.Ipc/` (Named pipe contracts, DTO envelopes).
   - **Service Host**: `src/Hisn.Service/`, `src/Hisn.Watchdog/` (Session 0 `LocalSystem` daemon).
   - **User Interface**: `src/Hisn.UI/` (WPF-UI, MVVM, Views, ViewModels, Localization).

---

## Stage 2: Mechanical Static Analysis & Architecture Gates

1. Execute `dotnet build Hisn.sln --configuration Release` via `run_command`:
   - Every warning is treated as an error (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`).
   - Any compiler error is an immediate `[CRITICAL]` failure.
2. Execute `dotnet test Hisn.sln` via `run_command`:
   - All unit tests and `Hisn.Architecture.Tests` must pass with 100% success rate.
   - Any boundary violation (e.g. `Hisn.Core` referencing `Hisn.Platform.Windows` or Win32) fails immediately.

---

## Stage 3: Roslyn Diagnostics & Graphify Impact Mapping

1. **Roslyn MCP Diagnostics & Caller Search (`roslyn-mcp`)**:
   - For every modified method or interface contract, verify all call sites.
   - Verify if any public contract changed without updating callers or IPC envelopes.
2. **Graphify Dependency Mapping (`graphify`)**:
   - Query `graphify` knowledge graph for modified file nodes.
   - Trace upstream callers and downstream dependents across layers.

---

## Stage 4: Subagent Review Passes

Subagents are executed with strict non-overlapping responsibilities:
- **Subagent A**: Security, Safe Gateway Exclusivity, WFP filters, SafeHandle disposal, and deterministic rollback.
- **Subagent B**: Concurrency, Zero-Polling Law, Async/Await safety, Dispatcher thread marshaling, and SQLite WAL pragmas.
- **Subagent C**: Architecture Contracts, Strict Nullability, Immutability (`record`), and Arabic RTL / English LTR UX parity.

---

## Stage 5: Noise Reduction & Severity Rating

Before rendering the final report:
1. Deduplicate findings across subagents.
2. Filter out purely cosmetic preferences.
3. Categorize severity:
   - `[CRITICAL]`: Direct Win32 call outside `Hisn.Platform.Windows`, missing Teardown rollback, SQL injection, async void, unhandled Task crash, build/test failure.
   - `[MAJOR]`: Polling loop (`while(true) Task.Delay`), missing `CancellationToken`, UI thread blocking, unproven `!`, missing SQLite transaction.
   - `[MINOR]`: Redundant using directives, style inconsistencies.
4. Output concise GitHub-flavored markdown with drop-in diffs.
