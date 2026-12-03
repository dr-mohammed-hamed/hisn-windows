---
name: multi-agent-orchestrator
description: Autonomous multi-agent orchestration, recursive hierarchical tree execution, full parent permissions, static analysis, CodeRabbit-guard auditing, and iterative refinement loop for Hisn Windows (.NET 10 / C#). Use when user requests multi-agent execution, orchestration, /orchestrate, deep audit, gauntlet loop, or when complex code changes require multi-subagent execution with strict constitution auditing.
---

# Multi-Agent Orchestrator (المنسق متعدد الوكلاء الهرمي لحِصْن ويندوز)

## Overview & Governance Rules

This skill transforms the primary agent into a **Leader Agent (PM / General Director)** managing a **Hierarchical Multi-Tier Tree of Subagents** tailored for the Hisn Windows ecosystem (.NET 10 LTS, C# 13, WPF-UI, Session 0 Service, and WFP). Every subagent is empowered with **full parent permissions** (`enable_write_tools: true`, `enable_subagent_tools: true`, `enable_mcp_tools: true`), enabling recursive task decomposition where any subagent can autonomously spawn specialized child subagents (Tier 2+) as needed.

The orchestrator coordinates a strict, multi-pass refinement loop integrating `/coderabbit-guard` with **Completely Neutral Auditing Subagents** to guarantee complete compliance with the 10 Iron Architectural Rules (`AGENTS.md`), the project constitution (`.specify/memory/constitution.md`), clean architecture isolation, and zero-error commit readiness.

---

## 🌳 Hierarchical Multi-Tier Subagent Architecture

```mermaid
flowchart TD
    Leader["Leader Agent (Tier 0: General Director / PM)"]
    
    subgraph ExecutionTree["Implementation Phase (Full Parent Permissions)"]
        LeadExec["Subagent 1: Lead C# Executor (Tier 1)"]
        SubCore["Child 1A: Core Domain Specialist (Hisn.Core)"]
        SubData["Child 1B: SQLite & Migration Specialist (Hisn.Data)"]
        SubPlatform["Child 1C: Platform & WFP Specialist (Hisn.Platform.Windows & Service)"]
        SubUI["Child 1D: WPF-UI & Fluent Specialist (Hisn.UI)"]
        
        LeadExec --> SubCore
        LeadExec --> SubData
        LeadExec --> SubPlatform
        LeadExec --> SubUI
    end

    subgraph AuditTree["Audit & Verification Phase (Full Parent Permissions)"]
        LeadAudit["Subagent 2: Lead Neutral Auditor (Tier 1)"]
        AudSec["Child 2A: Safe Gateway & Teardown Auditor"]
        AudConcurrency["Child 2B: Concurrency & Zero-Polling Auditor"]
        AudArch["Child 2C: Architecture Guardrail & UI Parity Auditor"]
        
        LeadAudit --> AudSec
        LeadAudit --> AudConcurrency
        LeadAudit --> AudArch
    end

    subgraph FixTree["Refinement Phase"]
        SubFixer["Subagent 3: Surgical Fixer (Tier 1)"]
    end

    Leader -->|Spawns with Full Permissions| LeadExec
    LeadExec -->|Reports Code & Synthesis| Leader
    Leader -->|Spawns with Full Permissions| LeadAudit
    LeadAudit -->|Pass 100% / Reject| Leader
    Leader -->|If Rejected| SubFixer
    SubFixer -->|Re-Audit Loop| LeadAudit
```

---

## ⚙️ Mandatory Permission Configuration for All Subagents

Whenever defining or invoking ANY subagent in this workflow, the following configuration is **MANDATORY**:

```json
{
  "enable_write_tools": true,
  "enable_subagent_tools": true,
  "enable_mcp_tools": true
}
```
*(Or use `self` subagents when cloning full parent capabilities).*

---

## 📋 Strict Execution Workflow

### Phase 0: Environment & Constitution Discovery (Zero-Code Phase)
Before invoking any subagent, the Leader Agent MUST inspect:
1. Workspace constitution and rules (`.specify/memory/constitution.md`, `.agents/rules/WINDOWS_CONSTITUTION.md`, `AGENTS.md`).
2. Active MCP servers (`roslyn-mcp`, `code-index-mcp`, `graphify`).
3. Verification commands (`dotnet build Hisn.sln -c Release`, `dotnet test Hisn.sln`).
4. Construct role-tailored system prompts for Tier 1 Lead Subagents, authorizing them to spawn child subagents if the task touches multiple layers.

---

### Phase 1: Subagent 1 (Lead Executor) - Research & Implementation
- **Turn 1 (Zero-Code Rule)**: The Lead Executor is strictly forbidden from modifying files in its first turn. It MUST use `roslyn-mcp` or `code-index-mcp`, `graphify`, and `read_file` to map the codebase.
- **Autonomous Tree Decomposition (Tier 2 Subagents)**:
  - If the task spans multiple layers, the Lead Executor spawns specialized child subagents:
    - `Child 1A (Core Domain)`: Contracts, immutable `record`s, transition guards.
    - `Child 1B (Data & SQLite)`: SQLite WAL, migrations, repositories.
    - `Child 1C (Platform & WFP)`: CsWin32, WFP port 53/853 drops, Named Pipe IPC, Teardown rollback.
    - `Child 1D (UI & Fluent)`: WPF-UI XAML, ViewModels, Arabic RTL / English LTR dictionaries.
- **Integration & Review**: The Lead Executor aggregates the code written by child subagents, verifies cohesion, and reports completion to the Leader Agent.

---

### Phase 2: Subagent 2 (Lead Neutral CodeRabbit Guard Auditor)
The Lead Auditor MUST be spawned with a **strictly neutral, zero-author-bias prompt**. It treats all modified code as untrusted 3rd-party code.

- **Recursive Audit Delegation (Tier 2 Subagents)**:
  The Lead Auditor defines and invokes parallel specialized auditor subagents:
  1. **Auditor 2A (Safe Gateway & Teardown Safety)**: Safe Gateway Exclusivity (no Win32 outside Platform), WFP filter teardown tracking in `IWindowsTeardownManager`, SafeHandle leaks, SQL injection prevention.
  2. **Auditor 2B (Concurrency & Zero-Polling)**: Zero-Polling Law (strictly event-driven, NO polling loops), no `async void`, no `.Result`/`.Wait()`, WPF Dispatcher thread marshaling, SQLite WAL pragmas.
  3. **Auditor 2C (Architecture Guardrails & Parity)**: Boundary verification (`Hisn.Architecture.Tests`), strict nullability, immutable records, bilingual Arabic/English strings.
- **Consolidation**: The Lead Auditor combines findings and renders a verdict: `[PASS]` or `[REJECT]`.

---

### Phase 3: Iterative Refinement Loop (Circuit Breaker: Max 3 Passes)
- If `Lead Auditor` finds `[CRITICAL]` or `[MAJOR]` issues:
  1. Spawns **Subagent 3 (Surgical Fixer)** targeting only the flagged lines.
  2. The Surgical Fixer modifies the files and submits diffs.
  3. The Lead Auditor re-audits the modified lines.
  4. Max 3 iterations. If issues persist, the Leader Agent breaks the circuit and handles the issue directly.

---

### Phase 4: Leader Agent Independent Empirical Gate
Before presenting to the User (PM), the Leader Agent independently executes:
1. `dotnet build Hisn.sln --configuration Release` (must have 0 errors and 0 warnings).
2. `dotnet test Hisn.sln` (must pass 100%).
3. Generates the executive completion artifact.
