# HISN FOR WINDOWS («حِصْن») — ARCHITECTURE CONTEXT & SYSTEM CONSTITUTION

> **Document Status:** Single Source of Truth (SSOT)  
> **Target Platform:** Windows 10 (21H2+) / Windows 11 (x64 & ARM64)  
> **Development Target:** .NET 10 LTS (`net10.0` & `net10.0-windows`)  
> **Default Database Location:** `%ProgramData%\Hisn\data\hisn.db` (SQLite WAL)

---

## 1. Project Vision & Philosophy

**Hisn for Windows («حِصْن»)** is a tamper-resistant family safety, un-bypassable DNS filtering, forensic auditing, and behavioral self-control system. It is engineered with the strict architectural rigor and defensive mindset of **Hisn Android**, adapted specifically for the security architecture of the Windows NT operating system.

### Core Objectives:
1. **Un-Bypassable Protection:** Standard users or impulsive minors cannot disable DNS filtering by changing adapter settings, flipping network interfaces, tweaking browser flags, killing processes, or altering system time.
2. **Zero-Pollution & Separation of Concerns:** Strict Clean Architecture where domain models have zero knowledge of Windows APIs, UI frameworks, or database providers.
3. **Fail-Safe & Teardown-First:** Deterministic, non-bricking rollback mechanisms implemented for every OS-level hook before activation.
4. **Bilingual By Design:** First-class native support for Arabic (Right-to-Left) and English (Left-to-Right).

---

## 2. Phased Roadmap

### Phase 0: Foundation & Constitution (Completed)
- Project Constitution, immutable laws, and AI development rules.
- Localized AI Agent Ecosystem in `.agents/`: 33 specialized skills (including `run` for sandbox hot-updates, .NET 10 tailored `coderabbit-guard`, `multi-agent-orchestrator`, `multi-agent-reviewers`), and `WINDOWS_CONSTITUTION.md`.
- Master Constitution in `.specify/memory/constitution.md` with complete 10 Iron Architectural Rules and AI Failure Catalog for Windows NT.
- One-Click Host Emergency Internet Recovery: `Emergency-Restore-Internet.bat` for instant WFP/DNS factory reset without internet.
- Smart Sandbox Engine: `scripts/Run-Sandbox.ps1` and `/run` skill for zero-risk compilation, launching, and hot-updating in Windows Sandbox.
- Knowledge Graph: Rebuilt and synced via `graphify` (`graphify-out/`).
- Solution scaffolding across 8 modular projects (`src/`) and 3 test suites (`tests/`).
- Central Package Management with .NET 10 LTS.
- Core domain contracts (`IProtectionShield`, `IDnsProtectionStrategy`, `ITrustedTimeProvider`, `IBlackBoxRecorder`, `IProtectionTransitionGuard`).
- SQLite WAL schema migrator (`v1` forward-only schema) and parameterized repositories.
- Authenticated Named Pipe IPC contracts and DTO envelopes (`Hisn.Ipc`).
- Windows Platform safe gateway interfaces and safe Phase 0 stubs (`Hisn.Platform.Windows`).
- Fluent Design WPF shell with Arabic/English localization dictionaries, native TitleBar caption controls (Minimize/Maximize/Close), Snap Layouts, WorkArea bounds clamping, System Tray integration with Close-to-Tray, Single-Instance Mutex, and Windows dynamic theme synchronization.
- Architectural boundary unit tests ensuring strict layer isolation.
- Isolated Windows Sandbox testing environment (`HisnSandbox.wsb`, host staging `Deploy-To-Sandbox.ps1`, in-sandbox interactive `Sandbox-Console.ps1`, automated `Verify-Protection.ps1`, and deterministic `Emergency-Teardown.ps1`).

### Phase 1: Immediate v1.0 MVP (Current Phase — Un-Bypassable Family DNS without Local Proxy)
- **`SystemAdapterDnsEngine`**: Programmatically locks IPv4 and IPv6 DNS addresses on active and newly connected network adapters using event-driven `NetworkChange` listeners.
- **WFP User-Mode Port 53 / DoH Outbound Restrictor**:
  - Drops outbound UDP/TCP Port 53 traffic to non-approved DNS endpoints.
  - Drops Port 853 (DNS-over-TLS / DoQ).
  - Drops known public DoH resolver IPs (Cloudflare standard, Google, Quad9, etc.).
  - Permits outbound Port 53 and DoH ONLY to configured Family DNS endpoints (e.g., Cloudflare Family `1.1.1.3`/`1.0.0.3` & `2606:4700:4700::1113`/`::1003`).
- **Browser Enterprise Registry Policies**:
  - Enforces `DnsOverHttpsMode = "off"` (or strictly managed) via HKLM policies in Chrome, Edge, Brave, and Firefox to prevent in-browser DoH bypass.
  - Blocks Incognito/InPrivate browsing.
  - Enforces SafeSearch and YouTube Restricted Mode.
- **Service Hardening**:
  - `Hisn.Service` running as `NT AUTHORITY\SYSTEM` in Session 0.
  - Companion `Hisn.Watchdog` for mutual service monitoring.
  - `SafeTeardownManager` for clean recovery.
  - Optional Standard-User "True DO Mode" setup wizard.

### Phase 2: Full Tamper Shield, Forensic Telemetry & Safe Mode Hardening
- File and Service ACL locking (`Deny Delete`, `Deny Stop`).
- `IBlackBoxRecorder`: High-integrity local tamper and forensic event logger.
- `ITrustedTimeProvider`: SNTP network time validation to defeat local system clock rollbacks.
- Safe Mode boot hardening: Registering Hisn services in `Minimal` and `Network` Safe Mode registry keys (`HKLM\SYSTEM\CurrentControlSet\Control\SafeBoot`).
- Self-Control QR Gate: Guardian-assisted unpairing and delayed unlock countdowns.

### Phase 3: Zero-Allocation Local DNS Proxy, Curfew & Waqfa 2.0
- **`LocalProxyDnsEngine`**:
  - In-process DNS proxy listening on `127.0.0.1:53` with upstream forwarding.
  - Zero-allocation `BinaryDomainFilter` utilizing FNV-1a 64-bit hashing.
  - `DnsPolicyEvaluator` and `PornKeywordMatcher`.
  - Swapped behind `IDnsProtectionStrategy` without touching service orchestration or UI code.
- Curfew & Nap Mode scheduling with graceful warning notifications.
- **Waqfa 2.0 (Screen Time & App Pause)**:
  - Zero-polling window monitoring using Win32 `SetWinEventHook` and UI Automation events.
  - Full-screen non-closable pause overlay for unmindful computer usage.

### Phase 4: Cross-Platform Firebase Sync & Silent Cloudflare R2 OTA
- Cross-platform parity with **Hisn Android**:
  - Shared Firestore REST schema: `/pairings`, `/policies`, `/approvals`, `/heartbeats`.
  - Real-time Server-Sent Events (SSE) sync.
- Cloudflare R2 silent OTA updater with SHA-256 verification and Authenticode signature checks.

### Phase 5: On-Device AI Vision Guard
- Non-invasive screen inspection via Windows Graphics Capture (`WGC`).
- On-device inference with `ONNX Runtime DirectML` (GPU-accelerated, zero cloud transmission).
- WPF click-through transparent screen overlay for instant blurring of illicit visual content.

---

## 3. Solution Architecture & Security Topology

```mermaid
flowchart TD
    subgraph UI_Session["Interactive Desktop Session (Unprivileged User)"]
        UI["Hisn.UI (WPF-UI / Fluent Design)\n• Unprivileged Standard User\n• Arabic RTL & English LTR\n• MVVM CommunityToolkit"]
        IpcClient["IIpcClient (Pipe Client)\n• Requests status snapshots\n• Relays user UI intents"]
        UI --> IpcClient
    end

    subgraph IPC_Boundary["Security & Privilege Boundary"]
        Pipe[("Authenticated Named Pipe\n`\\\\.\\pipe\\hisn_service_ipc`\nStrict Session & PipeSecurity ACLs")]
    end

    subgraph Session0["Session 0 (NT AUTHORITY\\SYSTEM)"]
        Service["Hisn.Service (Windows Service Host)\n• ProtectionOrchestratorService\n• ProtectionSelfHealService (Event-Driven)\n• WatchdogPeerMonitorService (SCM Notify)\n• NamedPipeServerHost\n• LocalDnsProxyServer + UpstreamDnsForwarder\n• GuardianLockService + TrustedTimeProvider\n• ProcessGuardShield + DiagnosticsBundleExporter"]
        Watchdog["Hisn.Watchdog (Companion Service)\n• Mutual Heartbeat Monitoring\n• Service Recovery via Gateway"]
        Core["Hisn.Core (Domain)\n• DevicePolicyBundle (Immutable)\n• IProtectionShield\n• IDnsProtectionStrategy\n• IProtectionTransitionGuard"]
        Data["Hisn.Data (SQLite WAL)\n• Forward-only Migrator v3\n• Parameterized Repositories"]
        Cloud["Hisn.Cloud (Sync & OTA)\n• Cloudflare R2 OTA\n• Firebase Sync Contracts"]
        Platform["Hisn.Platform.Windows\n• ONLY gateway to Win32/WFP/ACL/SCM/ETW\n• ISafeWfpGateway & ISafeNetworkGateway\n• ISafeBrowserPolicyGateway & ISafeSystemAclGateway\n• IPlatformTamperMonitor & ISafeIpcPipeFactory\n• ISafeServiceControlGateway & ISafeProcessGuardGateway\n• IOsEnvironmentAuditor & IWindowsTeardownManager"]

        Service --> Core
        Service --> Data
        Service --> Cloud
        Service --> Platform
        Watchdog <-->|Heartbeat / Telemetry| Service
    end

    subgraph Windows_OS["Windows Kernel & Subsystems (OS Layer)"]
        WFP["Windows Filtering Platform (WFP)\nPort 53 / DoH Outbound Restrictor"]
        Adapters["Network Adapters (IPv4 / IPv6 DNS Locking)"]
        Policies["Enterprise Browser Registry Policies\n(Chrome, Edge, Brave, Firefox)"]
        Acls["Filesystem & Service Security Descriptors (ACLs)"]

        Platform -.->|Phase 1 Enforcement| WFP
        Platform -.->|Phase 1 Enforcement| Adapters
        Platform -.->|Phase 1 Enforcement| Policies
        Platform -.->|Phase 1 Enforcement| Acls
    end

    IpcClient <-->|Strict DTO Envelopes| Pipe
    Pipe <-->|Validated Requests| Service
```

---

## 4. The 10 Immutable Architectural Laws (دستور النظام)

1. **Zero-Polling Law:** Strictly event-driven (`NetworkChange`, WMI watchers, `SetWinEventHook`, Named Pipe push, SSE). Background `while(true)` polling loops are strictly prohibited.
2. **Safe Gateway Exclusivity Law:** ONLY `Hisn.Platform.Windows` may reference `CsWin32`, P/Invoke, `Microsoft.Win32.Registry`, WFP (`Fwpm*`), or ACL APIs. Direct Win32 calls in `Hisn.Core`, `Hisn.Data`, `Hisn.Cloud`, or `Hisn.UI` are strictly forbidden.
3. **Privilege Boundary & Security Enforcement Law:** `Hisn.UI` runs unprivileged in the user session and NEVER enforces locks locally. `Hisn.Service` (`LocalSystem`) owns all locks, timers, QR/Guardian validations, and policy enforcement.
4. **Teardown-First & VM Safety Law:** Every enforcement feature MUST have its deterministic rollback implemented inside `IWindowsTeardownManager` BEFORE activation code is written. Never test live enforcement on a developer host machine; test inside Hyper-V/VMware snapshots or Windows Sandbox.
5. **Developer Sanctuary Law:** Never disable developer debugging/recovery tools globally unless explicitly configured for hardened end-user release mode, and always preserve an emergency/safe teardown path during development.
6. **Self-Network Lifeline Law:** `Hisn.Service` (and its Firebase/SNTP/OTA endpoints) MUST always remain exempted from any network lockdown or blackhole rules.
7. **No WinDivert Law:** Never depend on `WinDivert.sys` (triggers AV/EDR/Anti-Cheat false positives). Use native Windows Filtering Platform (`Fwpm*` User-Mode APIs, and optionally `Wintun` or Microsoft-attested WFP callout only in advanced future phases).
8. **No Catch-All NRPT Law (v1.0):** Do not use catch-all Name Resolution Policy Table (NRPT) rules in v1.0 due to `Dnscache` boot race risks; use Adapter IPv4+IPv6 DNS locking + WFP enforcement + Browser Policies.
9. **Strict Nullability, Zero Force-Unwrap & Immutability:** `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, no `!` null-forgiving operator without proven invariants, immutable C# `record` types for policies and IPC DTOs, and strict `async/await` + `CancellationToken` propagation.
10. **Living Context & Test Verification Law:** Every module change must update `HISN_WINDOWS_CONTEXT.md` and pass `dotnet test`.

---

## 5. Storage & Database Schema Architecture

The database is powered by **SQLite WAL (Write-Ahead Logging)** mode located at:  
`%ProgramData%\Hisn\data\hisn.db`

### Forward-Only Schema Version 1 Tables:
1. `schema_migrations`: Version tracking (`version INTEGER PRIMARY KEY`, `applied_at_utc TEXT`).
2. `device_policies`: Single-row active policy store (`id INTEGER PRIMARY KEY CHECK (id = 1)`, `raw_json TEXT`, `version INTEGER`, `updated_at_utc TEXT`).
3. `diagnostic_events`: Forensic event audit log (`id INTEGER PRIMARY KEY AUTOINCREMENT`, `timestamp_utc TEXT`, `severity TEXT`, `source TEXT`, `message TEXT`, `metadata_json TEXT`).
4. `in_app_notifications`: Security and behavioral alerts (`id TEXT PRIMARY KEY`, `created_at_utc TEXT`, `title TEXT`, `body TEXT`, `is_read INTEGER`).
5. `partners`: Accountability partner records (`id TEXT PRIMARY KEY`, `name TEXT`, `email TEXT`, `role TEXT`, `paired_at_utc TEXT`).
6. `pending_approvals`: Remote unlock and policy override requests (`id TEXT PRIMARY KEY`, `requested_at_utc TEXT`, `action_type TEXT`, `status TEXT`, `expires_at_utc TEXT`).
7. `waqfa_sessions`: Screen time usage and pause sessions (`id TEXT PRIMARY KEY`, `started_at_utc TEXT`, `ended_at_utc TEXT`, `duration_seconds INTEGER`, `completed INTEGER`).

### Forward-Only Schema Version 2 & 3 Tables:
8. `guardian_auth`: Single-row Guardian PIN hash/salt, cooldown duration, and brute-force lockout counters (`id INTEGER PRIMARY KEY CHECK (id = 1)`, `pin_hash_b64 TEXT`, `pin_salt_b64 TEXT`, `cooldown_minutes INTEGER`, `updated_at_utc TEXT`, `failed_pin_attempts INTEGER`, `pin_lockout_until_utc TEXT`, `pin_lockout_until_uptime_ms INTEGER`).
9. `unlock_requests`: Pending/completed/cancelled cooldown unlock requests with partial unique index enforcing at most one `'Pending'` row (`id TEXT PRIMARY KEY`, `requested_at_utc TEXT`, `unlock_at_utc TEXT`, `requested_uptime_ms INTEGER`, `required_wait_ms INTEGER`, `reason TEXT`, `status TEXT`).

---

## 6. Project Reference Matrix

| Project | Target Framework | Allowed Project References | Banned References |
|---|---|---|---|
| **`Hisn.Core`** | `net10.0` | *(None)* | `CsWin32`, `Microsoft.Win32`, `WPF`, `Sqlite`, `Platform`, `UI` |
| **`Hisn.Ipc`** | `net10.0` | `Hisn.Core` | `CsWin32`, `WPF`, `Sqlite`, `Platform`, `UI` |
| **`Hisn.Data`** | `net10.0` | `Hisn.Core` | `CsWin32`, `WPF`, `Platform`, `UI` |
| **`Hisn.Cloud`** | `net10.0` | `Hisn.Core` | `CsWin32`, `WPF`, `Platform`, `UI` |
| **`Hisn.Platform.Windows`** | `net10.0-windows` | `Hisn.Core` | `WPF`, `UI` |
| **`Hisn.Service`** | `net10.0-windows` | `Hisn.Core`, `Hisn.Ipc`, `Hisn.Data`, `Hisn.Cloud`, `Hisn.Platform.Windows` | `WPF`, `UI` |
| **`Hisn.Watchdog`** | `net10.0-windows` | `Hisn.Core`, `Hisn.Ipc`, `Hisn.Platform.Windows` | `WPF`, `UI`, `Hisn.Data` |
| **`Hisn.UI`** | `net10.0-windows` | `Hisn.Core`, `Hisn.Ipc` | `Hisn.Platform.Windows`, `Hisn.Data`, `CsWin32` |
| **`Hisn.Architecture.Tests`** | `net10.0-windows` | References all projects for reflection-based boundary assertion | *(None)* |
| **`Hisn.Core.Tests`** | `net10.0` | `Hisn.Core` | *(None)* |
| **`Hisn.Data.Tests`** | `net10.0` | `Hisn.Core`, `Hisn.Data` | *(None)* |
| **`Hisn.Tests`** | `net10.0-windows` | `Hisn.Core`, `Hisn.Data`, `Hisn.Ipc`, `Hisn.Platform.Windows`, `Hisn.Service`, `Hisn.UI` | *(None)* |

---

## 7. Phase 1 Implementation Status (Real OS Enforcement & Event-Driven Self-Healing)
- **Policy Schema Expansion (`Hisn.Core`):** `DevicePolicyBundle` expanded backward-compatibly with optional `NetworkShieldConfig` and `BrowserShieldConfig` (`EffectiveNetworkShield`/`EffectiveBrowserShield`), `ImmutableArray<string>` collection normalization and value-equality overrides, plus hardened weakening transition checks in `ProtectionEngine.IsWeakeningTransition` and monotonic transition guard enforcement (`DefaultProtectionTransitionGuard`).
- **Network Adapter DNS Lock (`WindowsNetworkGateway`):** Configures IPv4 (`DNS_SETTING_NAMESERVER`) and IPv6 (`DNS_SETTING_IPV6 | DNS_SETTING_NAMESERVER`) static DNS servers on active adapters with Check-Before-Write guards via CsWin32 `SetInterfaceDnsSettings`/`GetInterfaceDnsSettings`, flushes resolver cache via `[LibraryImport("dnsapi.dll")] DnsFlushResolverCache`, and validates both IPv4 & IPv6 DNS in `IsLockedToExpectedDnsAsync` and `IsCleanStateAsync`.
- **WFP Kernel Filtering (`WindowsWfpGateway`):** Registers persistent (`FWPM_FILTER_FLAG_PERSISTENT`) provider (`A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0001`) and dedicated sublayer (`A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0002`, weight `0xFFFF`) atomically. Uses host-byte-order IPv4 (`BinaryPrimitives.ReadUInt32BigEndian`) and network-byte-order IPv6 to permit Family DNS/DoH/loopback/private-LAN HTTP(S) (weight 100) while blocking direct Port 53, Port 853 DoT/DoQ, known unfiltered public DoH servers (`KnownBypassEndpoints`), and optional VPN ports (weight 50), with full rule verification (`VerifyPolicyFiltersAsync`) and `--teardown` CLI rollback support.
- **Enterprise Browser Policies (`WindowsBrowserPolicyGateway`):** Enforces HKLM policies across Chrome, Edge, Brave (`TorDisabled`, Incognito/InPrivate, SafeSearch, YouTube Restricted Mode, DoH off, Guest/Profile lock, Direct proxy, and Chromium `ExtensionInstallBlocklist`), and Firefox (`DisablePrivateBrowsing`, locked `DNSOverHTTPS` off, locked `Proxy` none, and `ExtensionSettings` VPN add-on blocking in `KnownVpnExtensions`), marked with `_HisnManaged = 1` for deterministic cleanup.
- **Zero-Polling Event-Driven Self-Healing & ACL Hardening:** `WindowsPlatformTamperMonitor` combines `RegNotifyChangeKeyValue` (browser policies), `FwpmFilterSubscribeChanges0` (WFP filter tampering), and `NetworkChange` events inside `Hisn.Platform.Windows` to drive `ProtectionSelfHealService` via a bounded coalescing `Channel<HealTrigger>` without polling timers. `WindowsSystemAclGateway` locks `%ProgramData%\Hisn\data` (`hisn.db` and `hmac.key`) to `SYSTEM` + `Administrators`, and `WindowsIpcPipeFactory`/`WindowsServiceControlGateway` enforce Safe Gateway Exclusivity across `Hisn.Service` and `Hisn.Watchdog`. `HISN_USE_STUBS=true` remains available for non-elevated local development.

---

## 8. Phase 2 Implementation Status (Friends & Family Beta-Ready)
- **Schema V2 & Policy Extensions (`Hisn.Core` & `Hisn.Data`):** Added backward-compatible `LocalDnsConfig` and `ProcessGuardConfig` to `DevicePolicyBundle`, extended `ProtectionEngine.IsWeakeningTransition`, bumped `SqliteSchemaMigrator` to V2 (`guardian_auth`, `unlock_requests`), and implemented `IGuardianAuthRepository`/`SqliteGuardianAuthRepository`.
- **Trusted Time & Guardian Lock (`Hisn.Service`):** Implemented `TrustedTimeProvider` (`ITrustedTimeProvider` via HTTPS `Date` headers + `Environment.TickCount64` monotonic cache) and `GuardianLockService` (PBKDF2-SHA256 PINs + anti-clock-tamper Cooldown delay lock issuing signed `ProtectionTransitionToken`s).
- **Local DNS Forwarder (`Hisn.Service.Dns`):** Implemented RFC 1035 `DnsWireCodec`, `SafeSearchVipCatalog`, deadlock-free `UpstreamDnsForwarder` (DoH via `SocketsHttpHandler.ConnectCallback` + automatic UDP fallback), and `LocalDnsProxyServer` (`127.0.0.1:53` with Port-53-busy fallback, Custom Allowlist/Blocklist, and Universal SafeSearch VIP enforcement).
- **Process Bypass Guard (`ProcessGuardShield`):** Enforces `ProcessGuardConfig` (Tor Browser, Psiphon, UltraSurf, Lantern, VPN bypass tools, and custom blocked process names) with allowlist safety.
- **Full `Hisn.UI`, Diagnostics Export & Friends Installer:** Upgraded `HomePage`, `SelfControlPage` ("Filtering & Shields", Curfew UI removed), and `SettingsPage` (Guardian Lock, 1-click `DiagnosticsBundleExporter` ZIP, Authorized Safe Pause, `--minimized` silent tray startup), plus `scripts/Build-FriendRelease.ps1` and `--teardown` CLI cleanup.
- **UI Mouse-Wheel Scrolling Fix (`Hisn.UI` & `Hisn.Architecture.Tests`):** Removed redundant inner `<ScrollViewer>` wrappers from `HomePage.xaml`, `SelfControlPage.xaml`, and `SettingsPage.xaml` so `NavigationViewContentPresenter`'s outer `DynamicScrollViewer` receives `MouseWheel` events directly without being swallowed (`ScrollableHeight == 0`), guarded by `UiScrollingGuardrailTests`.
- **UI Initial Arabic RTL FlowDirection Fix (`Hisn.UI` & `Hisn.Architecture.Tests`):** Synchronized `FlowDirection` across `MainWindow`, `NavigationViewContentPresenter`'s inner `DynamicScrollViewer` template child (`Frame` with `InheritanceBehavior.SkipToAppNow`), active `Page` content, and `TrayIcon.Menu` on startup (`Loaded`/`StartMinimizedToTray`), navigation (`Navigated`), and language switches (`LocalizationService.LanguageChanged` using component pack URIs), guarded by `UiFlowDirectionGuardrailTests`.
- **Official Branding & Standard Windows Icon (`assets/branding/`):** Added transparent `hisn-logo.png` (512×512) and multi-resolution `hisn.ico` (`16×16` to `256×256`, sourced from `hisn-source.jpg`), wired as `<ApplicationIcon>` across `Hisn.UI`, `Hisn.Service`, and `Hisn.Watchdog`, embedded as WPF `<Resource>` in `Hisn.UI` (`FluentWindow.Icon`, `TitleBar.Icon`, and `NotifyIcon.Icon`), and configured for Desktop/Start Menu shortcuts and Windows Apps & Features (`DisplayIcon`) in `scripts/Build-FriendRelease.ps1`.
- **WFP Cross-Layer Enumeration & RTL Error Framing Fix (`Hisn.Platform.Windows` & `Hisn.UI`):** Replaced `layerKey = Guid.Empty` enum templates (which triggered `FWP_E_LAYER_NOT_FOUND` / `0x80320004` in BFE) with `null` templates in `WindowsWfpGateway.EnumerateProviderFilters` (filtered safely via `IsOwnedByHisnFilter` on `ProviderKey` or `SubLayerKey`) and `WindowsPlatformTamperMonitor.StartWfpWatcher`; added structured `ILogger<WindowsWfpGateway>` warning logs in `AreFiltersRegisteredAsync`/`VerifyPolicyFiltersAsync` with `IsSubLayerOrProviderPresent` fallback preserved; and localized/isolated policy-save error details (`PolicySaveFailedDetailsFormat`, Unicode `\u2066...\u2069`) in `SelfControlViewModel`.
- **Friends & Family Beta Final Hardening (`Hisn.Service` & `scripts/Build-FriendRelease.ps1`):** Added RFC 1035 TCP DNS support (IPv4 + optional IPv6 with 2-byte Big-Endian framing and 3s client timeout) in `LocalDnsProxyServer`, a `500ms` monotonic `Environment.TickCount64` throttle for `ProcessGuardShield` in `ProtectionSelfHealService`, and `Build-FriendRelease.ps1` installer/uninstaller resilience (`Unblock-File`, `try/catch` error reporting, service-start verification, deferred `$InstallDir` cleanup, SmartScreen & Captive Portal README guidance).

---

## 9. Per-App Network Firewall & Application Management
- **Core Policy Models & Transition Guard (`Hisn.Core`):** Added `AppFirewallConfig` (with `Enabled`, `BlockNewAppsByDefault`, `EnforceSignaturePinning`, `RequireGuardianForWeakening`, and normalized `Rules`), `AppNetworkRule` (case-insensitive path normalization and optional `PinnedPublisher`), `AppTrustTier`, and `AppSignatureStatus`, integrated into `DevicePolicyBundle.EffectiveAppFirewall` and `ProtectionEngine.IsWeakeningTransition` (enforcing Guardian unlock when `RequireGuardianForWeakening` is active).
- **Dual-SubLayer WFP Architecture (`WindowsAppFirewallWfpGateway` & `SafeWindowsTeardownManager`):** Isolates per-app network rules in a dedicated WFP sublayer (`AppFirewallSubLayerKey = A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0003`, weight `0xFFFE`) alongside the DNS/DoH sublayer (`0xFFFF`), applying deterministic priority weights across the 4 ALE connect/recv-accept layers (`FWPM_LAYER_ALE_AUTH_CONNECT_V4/V6` and `FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4/V6`): Loopback Permit (`1000`), Immutable Lifeline Permit (`900`), Explicit Block (`800`), Explicit Allow (`700`), and Default-Deny Block (`100`). Integrated into `SafeWindowsTeardownManager` for deterministic rollback and clean-state verification.
- **3-Tier Trust Model (`AppFirewallDefaults`):** Defines `ImmutableLifeline` (`ImmutableSafetyAllowlistPaths`, currently `[]` so no executable is unconditionally exempted at the kernel level), `DefaultAllowedWithWarning` (`DefaultAllowedWithWarningEntries` for core Windows services such as `svchost.exe`, `lsass.exe`, `services.exe`, Windows Update, `msiexec.exe`, and `explorer.exe`), and `UserManaged`.
- **Hybrid Signature Verification & App Discovery (`Hisn.Platform.Windows`):** `WindowsAppSignatureVerifier` performs Authenticode (`WinVerifyTrust`) and Windows Catalog signature verification with `(NormalizedUpperPath, LastWriteTimeUtcTicks, FileLength)` caching; `WindowsInstalledAppsDiscoveryGateway` enumerates installed applications and inspects arbitrary executable paths.
- **Shield & Event-Driven Tamper/Signature Healing (`Hisn.Service`):** `AppFirewallShield` resolves effective allow/block lists, enforces pinned publisher signatures, and syncs WFP filters; `ProtectionSelfHealService` invokes `AppFirewallShield.VerifyAndHealAsync` on WFP tamper triggers and re-applies `AppFirewallShield.ApplyAsync` when `HasPinnedRuleSignatureTampering` detects executable signature tampering.
- **Named Pipe IPC & UI (`Hisn.Ipc` & `Hisn.UI`):** Added `CommandGetManagedApps` (`GetManagedApps`) and `CommandInspectAppFile` (`InspectAppFile`) in `IpcConstants`, `NamedPipeServerHost`, and `NamedPipeIpcClient`, wired to `AppManagementPage` and `AppManagementViewModel` in `Hisn.UI`.

---

## 10. v1.0 Production Hardening
- **`#if DEBUG` Stub Guard (`Hisn.Service`):** Restricted `HISN_USE_STUBS` environment variable bypass in `Program.cs` strictly to `#if DEBUG` builds; `Release` builds unconditionally bind real Windows platform gateways.
- **Service ACLs, Install Directory ACLs & SafeBoot (`Hisn.Platform.Windows`):** Implemented SDDL-based `LockServiceSecurityDescriptorAsync`/`RestoreServiceSecurityDescriptorAsync` (blocking Stop/Delete/ChangeConfig for non-`SYSTEM`), `LockInstallDirectoryAsync`/`RestoreInstallDirectoryAsync` (`ReadAndExecute` for Admins/Users, `FullControl` for `SYSTEM`), and `SafeBoot\Minimal` + `SafeBoot\Network` service registration in `WindowsSystemAclGateway`. Wired deterministic teardown-first rollback into `SafeWindowsTeardownManager` and non-interactive startup enforcement into `Program.cs`.
- **Watchdog `AutoStart` Recovery (`WindowsServiceControlGateway`):** Added `TryEnsureAutoStart` via `ChangeServiceConfig` before `sc.Start()` so Watchdog restores `SERVICE_AUTO_START` if an admin sets the service to `Disabled`.
- **Mandatory 48-Hour Uninstall Delay (`Hisn.Data`, `Hisn.Service`, `Hisn.Ipc`, `Hisn.UI`):** Bumped `SqliteSchemaMigrator` to Schema v4 (`uninstall_requests` with single-pending partial unique index), added `GetUninstallStatusAsync`/`RequestUninstallAsync`/`CancelUninstallAsync`/`TryClaimUninstallAuthorizationAsync` in `GuardianLockService` (enforcing both trusted UTC time and `Environment.TickCount64` monotonic uptime + clock integrity), wired `GetUninstallStatus`/`RequestUninstall`/`CancelUninstall` IPC commands, and added the 48-hour Uninstall Protection section to `SettingsPage`.
- **Gated `--teardown` & Protected Uninstaller (`Hisn.Service` & `scripts/Build-FriendRelease.ps1`):** Gated `--teardown` behind `GuardianLockService.TryClaimUninstallAuthorizationAsync` (allowing `--force-dev-teardown` only in `#if DEBUG`) and reordered `Uninstall-Hisn.ps1` to execute `--teardown` first and abort immediately if exit code != 0.

---

## 11. v1.0 Stable Release Hardening
- **48-Hour Uninstall Reboot & Offline Clock Fix (`Hisn.Core`, `Hisn.Service`):** Added `ITrustedTimeProvider.HasVerifiedNetworkTime` (backed by `TrustedTimeProvider` HTTPS anchor state); `GuardianLockService.ComputeRemainingMilliseconds` now trusts verified HTTPS network time across reboots (`uptimeDelta < 0`) so normal daily reboots do not reset the 48h delay, while `EvaluateUninstallAuthorizationCoreAsync` and `BuildUninstallStatus` fail closed (`NetworkTimeRequired`) when offline without a verified network anchor.
- **IPv6 Static DNS Detection & DHCP Reset (`Hisn.Platform.Windows`):** Fixed `WindowsNetworkGateway.HasStaticDnsConfigured` via `BuildQueryDnsSettingsFlags` (`DNS_SETTING_IPV6 = 0x0001` when `isIpv6` is true, with safe `false` fallback on IPv6-unsupported adapters) so `ResetAdapterDnsToDhcpAsync`, `IsCleanStateAsync`, and Check-Before-Write work accurately for IPv6.
- **Uninstall Service Stop Race & Upgrade Guard (`Hisn.Service`, `scripts/Build-FriendRelease.ps1`):** Added `WatchdogPeerMonitorService.SuspendRecoveryForAuthorizedUninstall()` invoked by `NamedPipeServerHost` on authorized `CommandPrepareUninstall`, reordered `Uninstall-Hisn.ps1` and `Install-Hisn.ps1` to stop `HisnProtectionService` before `HisnWatchdogService` with clean 10s wait loops, and added hardened-install / read-only `InstallDir` detection in `Install-Hisn.ps1` with bilingual upgrade instructions; bumped `DisplayVersion` to `1.0.0`.
- **Watchdog `#if DEBUG` Stub Guard (`Hisn.Watchdog`, `Hisn.Architecture.Tests`):** Gated `HISN_USE_STUBS` in `Hisn.Watchdog/Program.cs` strictly behind `#if DEBUG` with an architecture guardrail test.
- **`SYSTEM`-Only Data Directory ACLs & Teardown (`Hisn.Platform.Windows`, `Hisn.Service`):** Restricted `WindowsSystemAclGateway.LockDirectoryPermissionsAsync` to `LocalSystemSid` only (invoked in non-interactive `LocalSystem` mode in `Program.cs`), updated `RestoreDirectoryPermissionsAsync` to restore inheritance + `BuiltinAdministratorsSid` `FullControl` on the directory and top-level files, and wired `DataDirectoryAcl` restoration into `SafeWindowsTeardownManager.ExecuteAclTeardownAsync`.
- **Decoupled Non-DNS Self-Healing (`Hisn.Service`):** Removed the blanket `DnsProtectionMode is Off or Custom` early exit in `ProtectionSelfHealService` so `AppFirewallShield` (and non-DNS shields when enabled) continue self-healing independently of `DnsProtectionMode`.
- **`PinnedPublisher` Weakening Bypass Fix (`Hisn.Core`):** Updated `ProtectionEngine.IsAppFirewallWeakening` to detect clearing or swapping `PinnedPublisher` on already-allowed rules when `EnforceSignaturePinning` is enabled.
- **AppManagement Guardian Unlock Flow (`Hisn.UI`):** Wired `RequireGuardianForWeakening` toggle, `TransitionTokenRequired` handling (auto-claim when no PIN/cooldown, inline PIN/cooldown prompt otherwise), and `AuthorizeAndSaveCommand` in `AppManagementViewModel`, `AppManagementPage.xaml`, and `Strings.*.xaml`.
- **ETW `GCHandle` Shutdown & WFP Debounce (`Hisn.Platform.Windows`):** Moved `GCHandle.Free()` into the `_etwThread` `finally` block so it is never freed while `ProcessTrace` is active, and added a 1000ms monotonic debounce on noisy `FWPM_CHANGE_ADD` notifications in `OnWfpFilterChanged` while dispatching deletions immediately.
- **Emergency Recovery & Allowlist UX (`Emergency-Restore-Internet.bat`, `Hisn.UI`):** Updated `Emergency-Restore-Internet.bat` to target `HisnProtectionService`/`HisnWatchdogService` and invoke `--prepare-uninstall`/`--teardown` when present, and added `CustomAllowlistHint` in `SelfControlPage.xaml` & `Strings.*.xaml`.
- **Direct-IP HTTPS Time Fallback (`TrustedTimeProvider`):** Added `SocketsHttpHandler.ConnectCallback` direct-IP HTTPS fallback (`family.cloudflare-dns.com` / `www.cloudflare.com` with full SNI/X.509 validation) so `--teardown` verifies trusted network time even after `LocalDnsProxyServer` (`127.0.0.1:53`) is stopped.
- **Boot-Time Policy Bootstrap (`ProtectionEngine`, `ProtectionOrchestratorService`):** Added one-shot `BootstrapPolicyAsync` for initial persisted policy load on startup so custom allowlists or non-default settings are not self-rejected as unauthorized weakening.
- **Standard-User Uninstall IPC Hardening (`Hisn.Platform.Windows`, `Hisn.Ipc`, `Hisn.Service`, `Hisn.UI`):** Enforced elevated Administrator/`LocalSystem` caller verification (`ISafeIpcPipeFactory.IsCallerElevatedAdministrator`) on `CommandPrepareUninstall` and Guardian PIN verification on `CommandRequestUninstall` (with `UninstallPinBox` in `SettingsPage`).
- **Single-Use Transition Tokens & Trusted Time (`IProtectionTransitionGuard`, `DefaultProtectionTransitionGuard`, `ProtectionEngine`):** Added `TryConsumeTransitionToken` replay protection and optional `ITrustedTimeProvider` injection into `ProtectionEngine`.
- **Diagnostics Export Path Hardening (`DiagnosticsBundleExporter`):** Added `HasAnyReparsePointInHierarchy` ancestor junction/symlink checks, random filename suffix, and `FileMode.CreateNew` exclusive creation.
- **Watchdog SCM Retry & Instant Recovery (`WindowsServiceControlGateway`, `WatchdogMonitoringService`):** Replaced infinite `WaitUntilCancelledFallback` with 5s `WaitBeforeRetryFallback` and raced `WaitForServiceStateChangeAsync` against the 15s heartbeat loop for immediate recovery.
- **Offline UDP DNS Budget & v1.0 UI Polish (`UpstreamDnsForwarder`, `MainWindow.xaml`):** Capped offline UDP fallback to `750ms`/IP and `1800ms` total budget, and collapsed the incomplete `NavAccountability` item for v1.0.0.

---

## 12. Cloud OTA Auto-Update Pipeline
- **R2 Manifest & Package Downloader (`Hisn.Cloud.Services.CloudflareR2OtaUpdater`):** Fetches `version.json` with `Cache-Control: no-cache, no-store`, enforces HTTPS (allowing `http://localhost`/`127.0.0.1` for local testing), validates `MaxPackageSizeBytes` before/during streaming, and reports download progress (`0.0 -> 1.0`).
- **Event-Driven Background Auto-Updater (`Hisn.Service.HostedServices.OtaUpdateBackgroundService`):** Runs an initial post-startup check and listens to `NetworkChange.NetworkAddressChanged` with a `5s` debounce timer and `15m` `Environment.TickCount64` cooldown (zero polling).
- **Cloud Update Orchestration (`Hisn.Service.Services.SelfUpdateOrchestrator.DownloadAndApplyCloudUpdateAsync`):** Downloads the `.hisnup` package, verifies SHA-256 + ECDSA P-384 (`SignedUpdateVerifier`), launches the detached applier (`ISafeUpdateApplierGateway`), cleans up temporary downloads, and resets `_updateInProgress` on failure while recording tamper events.
- **Release Packaging & Sandbox Deployment (`scripts/Publish-HisnOtaRelease.ps1`, `HisnSandbox.wsb`):** Automates self-contained `win-x64` publishing, ECDSA P-384 `.hisnup` signing, `version.json` manifest generation, R2 upload via `wrangler`, and writable Sandbox installation under `C:\Program Files\Hisn`.
