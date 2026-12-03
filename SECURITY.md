# Security Policy — Hisn for Windows

The **Hisn Team** takes the security and tamper-resistance of **Hisn for Windows («حِصْن»)** seriously. Because Hisn operates as a high-integrity family safety, DNS filtering, and behavioral self-control system on Windows NT, any vulnerability or bypass directly affects user protection.

## Supported Versions

| Version | Supported |
| :--- | :--- |
| `v1.x` | :white_check_mark: Supported |
| `< v1.0` (Pre-release / Phase 0) | :x: Not supported for production |

## Responsible Disclosure Policy

**DO NOT open public GitHub issues, discussions, or pull requests for security vulnerabilities, privilege escalation flaws, or protection bypasses.**

Publicly disclosing a bypass or security flaw before a fix is available puts families and users at risk.

### How to Report a Vulnerability

Please report all security vulnerabilities and bypasses privately via **GitHub Private Vulnerability Reporting**:

👉 **[Report a Vulnerability Privately](https://github.com/dr-mohammed-hamed/hisn-windows/security/advisories/new)**

### What to Include in Your Report

To help us reproduce and resolve the issue quickly, please include:
- A clear description of the vulnerability or bypass mechanism.
- Affected component(s) (e.g., `Hisn.Service`, `Hisn.Watchdog`, `Hisn.Platform.Windows`, `Hisn.Ipc`, `Hisn.UI`).
- Windows version and build (e.g., Windows 11 24H2 x64).
- Step-by-step reproduction instructions or proof-of-concept.
- Potential impact (e.g., DNS filter bypass, Session 0 IPC privilege escalation, service teardown bypass).

### Response Expectations

- **Initial Acknowledgment:** Within **48 hours** of submission.
- **Triage & Assessment:** Within **5 business days**, we will confirm reproducibility and severity.
- **Remediation & Disclosure:** We will coordinate with you on a fix and release timeline before any public advisory is published.

Thank you for helping keep Hisn for Windows safe and resilient.
