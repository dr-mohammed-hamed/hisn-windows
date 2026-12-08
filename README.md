[العربية](README.ar.md)

# Hisn for Windows («حِصْن»)

[![Status: v1.1.0 Stable](https://img.shields.io/badge/Status-v1.1.0%20Stable-brightgreen.svg)](#current-status-v110-stable)
[![Build and Test](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

**Hisn for Windows** is an open-source, tamper-resistant **family safety**, **un-bypassable DNS filtering**, **forensic auditing**, and **behavioral self-control** system for Windows 10 and Windows 11. Engineered with the defensive rigor of *Hisn Android* and tailored specifically for the Windows NT security model, it is built on **.NET 10 LTS** and **WPF-UI**.

> [!NOTE]
> ### Current Status: v1.1.0 Stable
> **Hisn for Windows v1.1.0 is now Stable (exited Public Beta).**
> - **Implemented:** Clean Architecture foundation, Session 0 Service & Watchdog, Named Pipe IPC, System Adapter DNS locking, WFP Port 53/DoH/DoT restrictions, QUIC/HTTP3 browser policy blocking, Universal SafeSearch (Google, Bing, YouTube, DuckDuckGo, Brave Search), UWP/MSIX & Win32 App Firewall with unified Launch Blocking, automatic Captive Portal detection & bounded gateway relaxation, Night Curfew schedules, Guardian Lock (`.hisnkey` + Cooldowns), SNTP Trusted Time, Policy JSON Backup/Restore, SQLite WAL persistence, WiX v5 MSI installer, and deterministic Teardown.
> - **Installation:** Download `Hisn-v1.1.0-win-x64.msi` from [GitHub Releases](https://github.com/dr-mohammed-hamed/hisn-windows/releases) and run the installer as Administrator, or build locally via `.\installer\Hisn.Installer\Build-Msi.ps1`.
> - Report issues via [GitHub Issues](https://github.com/dr-mohammed-hamed/hisn-windows/issues).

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
