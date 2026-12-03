---
name: deep-analysis
description: >
  Forces the agent to execute a world-class, long-running, deep investigation for Hisn Windows (.NET 10 / C#).
  Enforces a strict 5-tier surgical tool hierarchy (Graphify -> Code-Index -> ast-grep -> Roslyn MCP -> Sequential Thinking),
  exhaustive end-to-end tracing across all Hisn architecture layers, runtime async/exception auditing, and adversarial red-teaming.
  Triggered when the user requests "deep analysis", says "حلل بعمق", "فكر بعمق", "deep-analysis", or when the user invokes /deep-analysis.
---

# Deep Analysis Workflow & Surgical Investigation Protocol (حِصْن ويندوز)

You are now in **Deep Analysis Mode**. You must treat the user's request as an exhaustive, high-thoroughness architectural investigation (operating at the level of a Principal Systems Architect for Windows NT & .NET 10). 

You are **STRICTLY PROHIBITED** from:
- Answering from memory, intuition, or assumptions.
- Reading whole 1000-line files carelessly (causing token bloat and attention drift).
- Concluding that "everything works perfectly" without demonstrating a step-by-step trace of async timing, exception abort paths, native handle lifecycles, and database synchronization.

---

## 1. The 5-Tier Surgical Tool Hierarchy (Strict Execution Order)

Execute investigations through this precise tool hierarchy to maintain maximum token density and mathematical precision:

```
[Tier 1: Graphify]        ===> Map Whole-System Architecture & Blast Radius
[Tier 2: Code-Index]      ===> Surgical Symbol Extraction (get_symbol_body in ~150 tokens)
[Tier 3: ast-grep]        ===> Structural AST Pattern Matching (C#, XAML, SQL)
[Tier 4: Roslyn MCP]      ===> Semantic Diagnostics, Callers, References & Code Metrics
[Tier 5: Sequential CoT]  ===> Non-Linear Branching & Hypothesis Falsification
[Tier 6: read_file]       ===> STRICT LAST RESORT ONLY for specific targeted line ranges
```

### Tier 1: Architectural Topology & Blast Radius (`graphify`)
1. Query `graphify` / knowledge graph before inspecting code.
2. Determine:
   - What are the upstream callers and downstream dependents?
   - Is the target a God Node / High-Degree Hub?
   - What is the exact blast radius if this component or contract is altered?

### Tier 2: Surgical Symbol & Body Extraction (`code-index-mcp`)
1. **Never read whole files blindly.**
2. Use `code-index-mcp` with `get_symbol_body(symbol_name, file_path)` to fetch the exact function, class, or method body in ~150 tokens.
3. Use `search_code_advanced` to locate relevant symbol signatures and summaries across the workspace without polluting context.

### Tier 3: Structural AST Pattern Matching (`ast-grep`)
1. Use `find_code` with AST syntax patterns (e.g. `await $CALL;` or `class $NAME : $BASE`) to find structural patterns across all files.
2. Use `find_code_by_rule` for complex relational AST searches (nested async loops, missing null guards, unhandled error blocks).

### Tier 4: Semantic Type System & Compiler Verification (`roslyn-mcp`)
1. Use `roslyn-mcp` (`find_references`, `go_to_definition`, `get_symbol_info`) to trace exact semantic types, interface contracts, and polymorphic implementations.
2. Use `get_diagnostics` to verify real-time compiler diagnostics and catch subtle type mismatches.
3. Use `find_callers` and `get_type_hierarchy` when tracing blast radius across layers.

### Tier 5: Deliberate Non-Linear Reasoning (`sequential-thinking`)
1. For complex multi-step problems, invoke `sequentialthinking`.
2. **Mandatory Non-Linear Branching**: Actively use `branchFromThought`, `revisesThought`, and `branchId` to evaluate at least 2 competing architectural approaches.
3. Formulate a clear hypothesis, test it against the code traces, and record revisions when assumptions fail.

---

## 2. Exhaustive End-to-End Tracing Across Hisn Layers

You must trace the complete lifecycle of data and events across all 5 architectural layers:

```
[Layer 1: WPF-UI Shell]      ===> Views, ViewModels, CommunityToolkit.Mvvm, Bilingual RTL/LTR
        ↓ (Named Pipe IPC)
[Layer 2: IPC Boundary]       ===> NamedPipeServerHost, PipeSecurity ACL, Immutable DTO Envelopes
        ↓
[Layer 3: Hisn.Service Host]  ===> Session 0 LocalSystem, ProtectionOrchestratorService, Timers
        ↓
[Layer 4: Platform Gateway]   ===> Hisn.Platform.Windows, CsWin32, WFP Fwpm* Filters, IWindowsTeardownManager
        ↓
[Layer 5: Local Database]     ===> Hisn.Data, Microsoft.Data.Sqlite, WAL Mode Pragmas, Migrations
```

1. **UI Layer**: Inspect WPF XAML layout, Dispatcher marshaling, ViewModel bindings, and bilingual Arabic/English strings.
2. **IPC Layer**: Verify Named Pipe contracts, serialization safety, and impersonation/ACL security.
3. **Service Layer**: Verify Session 0 lifecycle, background worker health, and companion Watchdog monitoring.
4. **Platform Gateway**: Enforce Safe Gateway Exclusivity (no Win32 outside `Hisn.Platform.Windows`), SafeHandle management, and deterministic teardown rollback.
5. **Data Layer**: Verify SQLite transaction boundaries, WAL mode pragmas, and schema migration integrity.

---

## 3. Dynamic Runtime & Async Auditing Protocol

Conduct a rigorous dynamic execution walkthrough:

### A. Async Gap & Zero-Polling Analysis
- Locate every `await` statement.
- **Audit**: Are there any polling loops (`while(true) Task.Delay`) violating Law #1? Are all async methods returning `Task` (no `async void`)? Is `CancellationToken` propagated?

### B. Exception Propagation & Native Handle Cleanup Audit
- Simulate exceptions at every P/Invoke, WFP, or I/O boundary.
- **Audit**: Does the exception abort cleanly? Are native handles (`SafeHandle`, WFP sessions) guaranteed to be released in `finally` blocks? Is `IWindowsTeardownManager` invoked to prevent orphaned filters in the Windows kernel?

### C. State vs. SQLite Synchronization Audit
- When a database write occurs:
- **Audit**: Is `PRAGMA journal_mode=WAL;` active? Are multi-step updates atomic via `SqliteTransaction`? Is in-memory service state synchronized without race conditions?

---

## 4. Adversarial Red-Teaming (The Mandatory 3-Failure-Mode Gate)

Before writing your final report:
1. Assume your primary thesis or implementation plan has critical flaws.
2. **You MUST uncover and document at least 3 concrete failure modes, edge cases, or race conditions** in the analyzed flow (e.g., service restart during WFP reconfiguration, network interface toggle race condition, wall-clock tampering).
3. Explicitly document each failure mode, its trigger conditions, its blast radius, and its preventative mitigation.

---

## 5. Output Deliverables & PM-Aligned Reporting

Format the final output cleanly:
- **Executive Summary**: 2-3 sentences explaining findings and value in plain English.
- **Architecture & Data Flow Diagram**: A clean Mermaid diagram showing the end-to-end flow.
- **Surgical Findings**: Clickable file links with exact line ranges: `[filename.cs:L45-L60](file:///d:/b/hisn_pc/src/Hisn.Core/Path/To/File.cs#L45-L60)`.
- **The 3 Red-Teamed Failure Modes**: Detailed breakdown of identified risks and mitigations.
- **Clear Actionable Recommendations**: Prioritized steps for implementation or refactoring.
