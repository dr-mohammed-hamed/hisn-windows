---
name: stop-think-search-and-plan
description: >
  Enforces a strict Zero-Code Pre-Flight protocol for Hisn Windows (.NET 10 / C#): Stop completely, think deeply via sequential-thinking MCP,
  search the web via DuckDuckGo MCP, verify existing codebase with Roslyn/Code-Index/Graphify/ast-grep, interview the user via /grill-me (ask_question),
  build a comprehensive master plan, decompose into specialized subagents, and supervise/review every subagent before delivery.
  Writing code is strictly forbidden while this skill is active until explicit user approval is granted.
  Triggered when user says "stop,think,search and plan", "stop-think-search-and-plan", "/stop-think-search-and-plan", "توقف وفكر وابحث وخطط", "خطط قبل الكود", or when deep planning & user grilling is requested before implementation.
---

# 🛑 Stop, Think, Search and Plan (توقف، فكّر، ابحث وخطّط - نظام حِصْن ويندوز)

> **Core Philosophy**: Never write a single line of code until you have thought rigorously, searched thoroughly, verified existing code, grilled the user on every ambiguity, constructed an airtight plan, decomposed work into supervised subagents, and obtained explicit user approval.

---

## 🚫 The Iron Rule: ZERO CODE & STRICT GATE (القانون الحديدي)

When this skill is active in a conversation:
1. **ABSOLUTE CODE BAN**: You are **STRICTLY PROHIBITED** from calling `write_file`, `edit_file`, or running modifying/destructive shell commands on project source code during the planning phase.
2. **NO EXECUTION WITHOUT EXPLICIT PERMISSION**: You MUST NOT start any execution, code generation, or subagent implementation until the user explicitly reviews the plan and provides unequivocal approval (e.g. *"ابدأ"*, *"نفذ"*, *"Approved"*, *"Proceed"*).
3. **READ-ONLY EXPLORATION & ARTIFACTS ONLY**: You may only read files, search the web, query MCP servers, ask clarifying questions, and write plan artifacts (`implementation_plan.md`).

---

## 🧭 The 6-Stage Pre-Flight Blueprint

```mermaid
flowchart TD
    Start(["User Request / Task"]) --> S1["1. STOP (Zero-Code Lock)"]
    S1 --> S2["2. THINK (sequential-thinking MCP)"]
    S2 --> S3["3. SEARCH (duckduckgo-mcp-server)"]
    S3 --> S4["4. VERIFY CODE (Roslyn, Code-Index, Graphify, ast-grep)"]
    S4 --> S5["5. INTERVIEW USER (ask_question / /grill-me)"]
    S5 --> S6["6. MASTER PLAN & SUBAGENT BLUEPRINT"]
    S6 --> Gate{"User Approval Gate"}
    Gate -- "User Approves" --> Exec["7. SUPERVISED SUBAGENT EXECUTION"]
    Gate -- "User Rejects / Edits" --> S5
```

---

## 🛑 المرحلة 1: STOP (توقف تماماً وقفل أدوات التعديل)
- Acknowledge the mode immediately.
- Lock down all code editing tools (`write_file`, `edit_file`).
- Enter **Planning Mode** and set context to pure discovery and architecting.

---

## 🧠 المرحلة 2: THINK (`sequential-thinking` MCP)
Before jumping to solutions, engage deliberate reasoning via `sequential-thinking`:

1. Call `call_mcp_tool` with `ServerName: "sequential-thinking"`, `ToolName: "sequentialthinking"`.
2. **Mandatory Non-Linear Exploration**:
   - Break down the problem into atomic logical components.
   - Generate at least **2 alternative architectural approaches** using `branchFromThought` and `revisesThought`.
   - Evaluate trade-offs, state persistence, backward compatibility, and complexity.
3. **Mandatory 3-Failure-Mode Red-Teaming**:
   - Identify 3 ways this feature/change could fail, violate the 10 Iron Rules, cause deadlocks, or break rollback.
   - Design explicit preventative mitigations for each failure mode.

---

## 🔍 المرحلة 3: SEARCH (`duckduckgo-mcp-server` & Official Docs)
Gather ground truth from external documentation and ecosystem best practices:

1. Call `call_mcp_tool` with `ServerName: "duckduckgo-mcp-server"`, `ToolName: "search"` / `ToolName: "fetch_content"` (or `search_web`).
2. Search queries must focus on:
   - Microsoft Learn official documentation for Windows APIs, WFP user-mode functions, and .NET 10 LTS features.
   - Proven patterns for WPF-UI, CsWin32 P/Invoke generation, and Microsoft.Data.Sqlite WAL mode.

---

## 🔬 المرحلة 4: VERIFY EXISTING CODE (التأكد الجراحي من الكود الحالي)
Inspect the codebase thoroughly using surgical tools (strictly avoiding blind file reading):

```
[Tier 1: Graphify]        ===> Map System Topology, Callers & Blast Radius
[Tier 2: Code-Index]      ===> Surgical Symbol Extraction (get_symbol_body)
[Tier 3: ast-grep]        ===> Structural AST Pattern Matching across files
[Tier 4: Roslyn MCP]      ===> Semantic Diagnostics, Callers, References & Code Metrics
[Tier 5: read_file]       ===> Targeted inspection of specific line ranges
```

1. **Topology & Blast Radius**: Check `graphify` / knowledge graph for upstream callers and downstream dependents.
2. **Surgical Extraction**: Use `code-index-mcp` (`get_symbol_body`, `search_code_advanced`) to inspect functions without token bloat.
3. **Type & Reference Check**: Use `roslyn-mcp` (`find_references`, `go_to_definition`, `get_diagnostics`) to verify contracts.
4. **End-to-End Trace Across Hisn Layers**:
   - **UI Layer**: WPF-UI XAML, ViewModels (`CommunityToolkit.Mvvm`), Arabic RTL / English LTR dictionaries.
   - **Service & IPC Layer**: `Hisn.Service`, `ProtectionOrchestratorService`, Named Pipe IPC envelopes (`Hisn.Ipc`).
   - **Platform Gateway Layer**: `Hisn.Platform.Windows`, Safe Gateway Exclusivity, CsWin32, WFP `Fwpm*` filters, `IWindowsTeardownManager`.
   - **Data Layer**: `Hisn.Data`, `Microsoft.Data.Sqlite`, WAL mode pragmas, forward-only migrations.
   - **Domain Layer**: `Hisn.Core`, contracts, immutable `record`s, transition guards.

---

## 🎙️ المرحلة 5: INTERVIEW USER via `/grill-me` (`ask_question`)
Never assume underspecified requirements. Conduct a structured interview:

1. Use the `ask_question` tool to present clear, structured questions to the user.
2. Walk down the decision tree systematically:
   - **Architectural Scope**: Platform impacts, service boundaries, teardown rollbacks.
   - **UX & Workflows**: WPF-UI screens, Arabic/English bilingual strings, tray icon interactions.
   - **Data & Security**: SQLite migrations, named pipe permissions, and tamper logging.
3. Guidelines for questions:
   - Group related questions or ask step-by-step.
   - Always prefix your recommended answer with `(Recommended)`.

---

## 📋 المرحلة 6: MASTER PLAN & SUBAGENT DECOMPOSITION
Compile all insights into the master implementation plan artifact:

1. **Create/Update Artifact**: Write to `implementation_plan.md` (`ArtifactMetadata: {RequestFeedback: true, UserFacing: true}`).
2. **Plan Structure**:
   - **Executive Summary & Business Value** (Plain Arabic / English for PM).
   - **Current Architecture vs Proposed Solution** (with Mermaid flow diagrams).
   - **3 Red-Teamed Failure Modes & Mitigations**.
   - **Surgical File Diff Blueprint** (`[NEW]`, `[MODIFY]`, `[DELETE]` with exact symbol paths).
   - **Subagent Task Breakdown** (Clear division of labor).
   - **Verification & Testing Plan** (`dotnet build Hisn.sln -c Release`, `dotnet test Hisn.sln`, PM verification steps).

### 🌳 Subagent Task Decomposition Schema

| Subagent Role | Type / Name | Domain / Responsibilities | Supervision Gate |
|---|---|---|---|
| **Subagent 1: Domain Specialist** | `self` / `domain-specialist` | `Hisn.Core` contracts, transition guards, immutable models | Zero platform dependencies, strict nullability |
| **Subagent 2: Data Specialist** | `self` / `db-specialist` | `Hisn.Data`, SQLite migrations, WAL mode pragmas, repositories | Parameterized queries, atomic transactions |
| **Subagent 3: Platform Specialist** | `self` / `platform-specialist` | `Hisn.Platform.Windows`, WFP filters, Named Pipe IPC, Teardown | Safe Gateway Exclusivity, deterministic rollback |
| **Subagent 4: UI Specialist** | `self` / `ui-specialist` | `Hisn.UI`, WPF-UI Fluent Design, ViewModels, Localization | Bilingual RTL/LTR parity, no Unicode emojis |
| **Subagent 5: Neutral Auditor** | `self` / `coderabbit-guard` | CodeRabbit-grade audit, 10 Iron Rules, Roslyn diagnostics | `dotnet build` (0 warnings), `dotnet test` (100% pass) |

---

## 🛡️ Supervised Subagent Execution Protocol

Once user approval is granted, the Leader Agent executes the plan following strict supervision:

1. **Full Subagent Capabilities**: When defining or invoking subagents, equip them with full permissions (`enable_write_tools: true`, `enable_subagent_tools: true`, `enable_mcp_tools: true`).
2. **Step-by-Step Leader Review**: After each subagent completes its assigned task, the Leader Agent inspects modified files for adherence to the 10 Iron Rules.
3. **Independent Empirical Verification Gate**:
   - `dotnet build Hisn.sln --configuration Release` (must have 0 errors and 0 warnings).
   - `dotnet test Hisn.sln` (100% success rate).
4. **Iterative Fixing**: If any subagent introduces errors, the Leader Agent immediately tasks a surgical fixer before presenting to the PM.

---

## 🚦 The Final Gate (بوابة إذن المستخدم)

> [!IMPORTANT]
> **STOP AND AWAIT USER APPROVAL.**
> After publishing the `implementation_plan.md` artifact:
> - Present the plan summary clearly to the user.
> - Provide the user with the action to approve or adjust the plan.
> - **DO NOT call any write tools or launch implementation subagents until the user explicitly confirms.**
