[العربية](README.ar.md)

# Hisn for Windows («حِصْن»)

[![Status: Public Beta](https://img.shields.io/badge/Status-Public%20Beta-orange.svg)](#current-status-public-beta)
[![Build and Test](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

**Hisn for Windows** is an open-source, tamper-resistant **family safety**, **un-bypassable DNS filtering**, **forensic auditing**, and **behavioral self-control** system for Windows 10 and Windows 11. Engineered with the defensive rigor of *Hisn Android* and tailored specifically for the Windows NT security model, it is built on **.NET 10 LTS** and **WPF-UI**.

> [!NOTE]
> ### Current Status: Public Beta
> **Hisn for Windows is currently in active Public Beta.**
> - **Implemented (Phases 0–2):** Clean Architecture foundation, Session 0 Service & Watchdog, Named Pipe IPC, System Adapter DNS locking, WFP Port 53/DoH/DoT restrictions, Browser Enterprise Policies, Local DNS Proxy, Guardian Lock, SNTP Trusted Time, SQLite WAL persistence, and deterministic Teardown.
> - **In Progress / Roadmap (Phases 3–5):** Curfew & Waqfa 2.0 screen-pause overlays, cross-platform Cloud Sync & silent OTA updates, and On-Device AI Vision Guard.
> - Please test exclusively in **Windows Sandbox** or a VM and report issues via [GitHub Issues](https://github.com/dr-mohammed-hamed/hisn-windows/issues).

---

## Project Vision & Core Objectives

- **Un-Bypassable Protection:** Standard users or impulsive minors cannot disable DNS filtering by changing adapter settings, switching network interfaces, tweaking browser DoH flags, killing processes, or rolling back the system clock.
- **Zero-Pollution Clean Architecture:** Strict layer separation where domain logic (`Hisn.Core`) has zero direct knowledge of Win32 APIs, UI frameworks, or database providers.
- **Teardown-First & Fail-Safe:** Every OS-level enforcement hook has a deterministic, non-bricking rollback implemented in `IWindowsTeardownManager` before activation code is written.
- **Bilingual By Design:** Native, first-class support for **Arabic (RTL)** and **English (LTR)**.

---

## Architecture Overview

Hisn enforces a strict privilege boundary between the unprivileged user interface and the `NT AUTHORITY\SYSTEM` background service running in Session 0:

```text
Hisn.UI (Unprivileged WPF-UI, Fluent Design, RTL/LTR)
   ▲
   │  Authenticated Named Pipe IPC (\\.\pipe\hisn_service_ipc)
   ▼
Hisn.Service + Hisn.Watchdog (Session 0 — NT AUTHORITY\SYSTEM)
   ├── Hisn.Core              (Immutable Domain Policies & Contracts)
   ├── Hisn.Data              (SQLite WAL Persistence & Parameterized Queries)
   ├── Hisn.Cloud             (Sync & OTA Contracts)
   └── Hisn.Platform.Windows  (Exclusive Safe Gateway to WFP, DNS, ACLs, SCM)
```

- **`Hisn.UI`**: Unprivileged desktop client (`WPF-UI` + `CommunityToolkit.Mvvm`). Never enforces locks or stores local policy state directly.
- **`Hisn.Service` & `Hisn.Watchdog`**: Session 0 Windows Services with mutual heartbeat monitoring, event-driven self-healing, and strict `LocalSystem` authority.
- **`Hisn.Platform.Windows`**: The **only** project permitted to invoke Win32 APIs, `CsWin32`, Windows Filtering Platform (`Fwpm*` user-mode APIs), Network Adapter DNS locking, Browser Enterprise Registry policies, and Service/File ACLs.
- **`Hisn.Data`**: Local persistence using `Microsoft.Data.Sqlite` in Write-Ahead Logging (`PRAGMA journal_mode=WAL;`) mode.

---

## Prerequisites

- **OS:** Windows 10 (21H2+) or Windows 11 (x64 / ARM64)
- **SDK:** [.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Testing Environment (Recommended):** Windows Sandbox enabled (via Windows Features) for safe isolated testing.

---

## CRITICAL SAFETY WARNING

> [!CAUTION]
> **Never run `Hisn.Service` directly on your daily development host** without fully understanding Session 0 service locking, Windows Filtering Platform (WFP) rules, and Network Adapter DNS locking.
>
> - **Always test in Windows Sandbox:** Use [`scripts/Run-Sandbox.ps1`](scripts/Run-Sandbox.ps1) and [`HisnSandbox.wsb`](HisnSandbox.wsb) to compile, launch, and hot-update Hisn safely inside an isolated sandbox.
> - **Emergency Host Recovery:** Keep [`Emergency-Restore-Internet.bat`](Emergency-Restore-Internet.bat) handy if you ever need an instant, offline WFP/DNS factory reset on a host machine.

---

## Build & Test

All projects use Central Package Management (`Directory.Packages.props`) with `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.

```powershell
# Build the entire solution in Release mode (must complete with 0 warnings and 0 errors)
dotnet build Hisn.sln -c Release

# Run all unit and architecture guardrail tests
dotnet test Hisn.sln -c Release
```

To launch and test inside Windows Sandbox:

```powershell
.\scripts\Run-Sandbox.ps1
```

---

## Contributing & Security

- **Contributing:** Please read [`CONTRIBUTING.md`](CONTRIBUTING.md), [`AGENTS.md`](AGENTS.md), and [`HISN_WINDOWS_CONTEXT.md`](HISN_WINDOWS_CONTEXT.md) before making changes. Every Pull Request requires agreement to [`CLA.md`](CLA.md).
- **Security & Bypasses:** Please **do not** open public issues for vulnerabilities or bypasses. Follow our responsible disclosure policy in [`SECURITY.md`](SECURITY.md).
- **Code of Conduct:** Participation is governed by [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md).

---

## License & Commercial Licensing

- **Community Edition:** Licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [`LICENSE`](LICENSE) for full terms.
- **Contributor License Agreement:** All contributions are subject to [`CLA.md`](CLA.md).
- **Commercial / Proprietary Licensing:** Commercial and proprietary licensing rights are **exclusively reserved by the author (Dr. Mohammed Hamed)**. For commercial licensing inquiries, please contact the author directly.
