---
name: coderabbit-guard
description: Strict CodeRabbit-grade code reviewer & AI failure-mode detector for C# 13, .NET 10 LTS, Windows NT, and WPF-UI. Parses git diffs, runs static analysis, enforces the 10 Iron Architectural Rules, extracts Roslyn/Graphify dependencies, and spawns parallel subagents for security, WFP safety, zero-polling, and architecture guardrails. Use when user says "coderabbit", "review PR", "audit changes", "coderabbit-guard", "فحص الكود قبل الـ commit", or asks for deep strict AI code review.
---

# CodeRabbit Guard (Hisn Windows .NET 10 Code Reviewer)

## Overview

`coderabbit-guard` performs strict, multi-agent AI code reviews tailored for **C# 13, .NET 10 LTS, Windows NT, and WPF-UI** applications. It replicates CodeRabbit's deep inspection pipeline without external paid APIs by combining git diff parsing, Roslyn compiler diagnostics (`roslyn-mcp`), architecture guardrail tests (`Hisn.Architecture.Tests`), dependency impact mapping (`graphify`), and 3 specialized subagent reviewers enforcing the 10 Iron Architectural Rules of Hisn Windows.

## Workflow

When triggered (e.g. before `git commit` or when reviewing changes):

1. **Diff Retrieval & Layer Chunking**:
   - Extract staged/unstaged changes: `git diff HEAD` or `git diff --cached`.
   - Categorize changed files into:
     - `Hisn.Core`: Pure domain contracts, entities, immutable `record`s.
     - `Hisn.Data`: SQLite WAL schema migrations, repositories, parameterized DDL.
     - `Hisn.Platform.Windows`: CsWin32, P/Invoke, WFP `Fwpm*`, Named Pipe ACLs, Registry, Teardown.
     - `Hisn.Ipc`: Named Pipe DTOs, serialization contracts.
     - `Hisn.Service`: Session 0 `LocalSystem` Windows service host, orchestrators.
     - `Hisn.Watchdog`: Companion mutual heartbeat monitor.
     - `Hisn.UI`: WPF-UI Fluent Design shell, ViewModels (CommunityToolkit.Mvvm), Arabic RTL / English LTR.
   - Details: See [references/audit-pipeline.md](references/audit-pipeline.md).

2. **Mechanical Static Analysis Pass**:
   - Run `dotnet build Hisn.sln --configuration Release` via `run_command`.
   - Any compiler error or warning is an immediate `[CRITICAL]` failure (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`).
   - Run `dotnet test Hisn.sln` to verify all unit and architectural tests pass (100% success rate).

3. **Roslyn & Impact Enrichment**:
   - Query `roslyn-mcp` (`get_diagnostics`, `find_callers`, `find_references`) for symbol impact.
   - Query `graphify` (if `graphify-out/` exists) for transitive component impact.

4. **Parallel Subagent Audit**:
   Spawn 3 specialized review passes using roles defined in [references/subagents-roles.md](references/subagents-roles.md):
   - **Subagent A (Security, Native Gateways & Teardown-First)**: Safe Gateway Exclusivity (no Win32 outside `Hisn.Platform.Windows`), SafeHandle resource leaks, WFP `Fwpm*` cleanup, SQLite injection (`SqliteParameter`), and deterministic rollback in `IWindowsTeardownManager`.
   - **Subagent B (Concurrency, Thread Safety & Zero-Polling)**: Zero-Polling Law (strictly event-driven, NO `while(true) Task.Delay`), no `async void`, no `.Result`/`.Wait()`, WPF Dispatcher thread marshaling, SQLite WAL pragmas, and `CancellationToken` propagation.
   - **Subagent C (Architecture Contracts, Immutability & UI Parity)**: Immutable `record` types, strict nullability (zero unproven `!`), Clean Architecture isolation, Arabic RTL and English LTR parity, and Material/Fluent Design consistency.

5. **Framework-Specific Guardrails**:
   Apply rules from [references/csharp-windows-checks.md](references/csharp-windows-checks.md) and the project constitution [.specify/memory/constitution.md](../../.specify/memory/constitution.md).

6. **Synthesis & Severity Rating**:
   Consolidate findings into a clean report:
   - `[CRITICAL]`: Must fix before commit (Win32 outside Platform, SQL injection, async void, unhandled Task crash, broken teardown rollback, compiler warning/error, test failure).
   - `[MAJOR]`: Maintainability/performance risk (Zero-polling violation, missing CancellationToken, UI thread blocking, unproven `!` null-forgiving operator, unobserved exception).
   - `[MINOR]`: Code style, redundant namespaces, missing XML documentation on public contracts.
   Provide exact code replacement diffs for all `[CRITICAL]` and `[MAJOR]` findings.
