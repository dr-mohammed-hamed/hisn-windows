# HISN WINDOWS — AI AGENT CONSTITUTION & RULES (`AGENTS.md`)

> **MANDATORY READING FOR ALL AI ASSISTANTS**  
> Every AI agent operating in this repository MUST strictly follow these rules. No exceptions.

---

## 1. The Core Bible
The single source of truth for architecture and roadmap is **`HISN_WINDOWS_CONTEXT.md`**.  
Before designing or touching any component, verify your alignment with it.

---

## 2. The 10 Iron Architectural Rules

1. **Zero-Polling Law:** Strictly event-driven. NEVER write `while(true) { await Task.Delay(...); }` polling loops. Listen to OS/Network/UI events (`NetworkChange`, `SetWinEventHook`, Named Pipe push, SSE).
2. **Safe Gateway Exclusivity Law:** ONLY `src/Hisn.Platform.Windows` is permitted to reference `CsWin32`, P/Invoke, `Microsoft.Win32`, WFP, or ACL APIs. Direct Win32 calls in `Hisn.Core`, `Hisn.Data`, `Hisn.Cloud`, or `Hisn.UI` are strictly forbidden.
3. **Privilege Boundary Law:** `Hisn.UI` runs unprivileged in standard user sessions and NEVER enforces locks or stores local state. `Hisn.Service` (Session 0 `LocalSystem`) is the sole authority for policy and enforcement.
4. **Teardown-First & VM Safety Law:** Every enforcement feature MUST have its deterministic rollback implemented in `IWindowsTeardownManager` BEFORE activation code is written. Never test live OS hooks on developer host machines; use Hyper-V/VMware snapshots or Windows Sandbox.
5. **Developer Sanctuary Law:** Always preserve emergency recovery pathways during development. Never disable developer debugging tools globally unless explicitly configured for hardened release mode.
6. **Self-Network Lifeline Law:** Never allow network filters or blackhole rules to block `Hisn.Service` itself or its sync/OTA endpoints.
7. **No WinDivert Law:** Never introduce `WinDivert.sys`. Use native Windows Filtering Platform (`Fwpm*` user-mode APIs).
8. **No Catch-All NRPT Law (v1.0):** Avoid catch-all Name Resolution Policy Table rules in v1.0. Use Adapter IPv4+IPv6 DNS locking + WFP enforcement + Browser Policies.
9. **Strict Nullability & Immutability:** `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, zero unproven `!` null-forgiving operators, immutable C# `record` types for policies and DTOs, and strict `CancellationToken` propagation.
10. **Living Context & Test Verification Law:** Every module change must update `HISN_WINDOWS_CONTEXT.md` and pass `dotnet test`.

---

## 3. Technology Stack & Packages
- Target .NET SDK: **.NET 10 LTS** (`net10.0` and `net10.0-windows`).
- Central Package Management: Managed in `Directory.Packages.props`. NEVER specify `Version` in `.csproj` files.
- UI Framework: `WPF-UI` + `CommunityToolkit.Mvvm` in `Hisn.UI`.
- Persistence: `Microsoft.Data.Sqlite` in `Hisn.Data` with `PRAGMA journal_mode=WAL;`.

---

## 4. Pre-Commit Checklist
Before completing any turn:
- [ ] `dotnet build --configuration Release` completes with **0 errors and 0 warnings**.
- [ ] `dotnet test` passes with **100% success rate**.
- [ ] Architecture guardrail tests in `Hisn.Architecture.Tests` succeed.
- [ ] No live OS state or registry modified unless running inside safe testing harness.
