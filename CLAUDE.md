# Hisn for Windows («حِصْن») — AI Development Guidelines

Please refer to the following mandatory project documents before inspecting or modifying code:
- **`AGENTS.md`**: Strict AI coding rules, boundaries, and pre-commit checklist.
- **`HISN_WINDOWS_CONTEXT.md`**: Master architecture context, phased roadmap, and the 10 Immutable Architectural Laws.

Key reminders:
- Target is **.NET 10 LTS** (`net10.0` / `net10.0-windows`).
- Central Package Management is enabled via `Directory.Packages.props`.
- Zero-polling architecture (event-driven only).
- `Hisn.Platform.Windows` is the ONLY project allowed to reference Win32, CsWin32, WFP, or Registry APIs.
- Always verify changes with `dotnet test`.
