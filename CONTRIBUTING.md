# Contributing to Hisn for Windows («حِصْن»)

Thank you for wanting to contribute to **Hisn for Windows**! Because this project operates at the Windows NT Session 0 / WFP / ACL level, strict architectural discipline is mandatory to keep users safe and prevent system lockouts.

---

## 1. Mandatory Reading

Before writing a single line of code, you **must** read:
1. **[`AGENTS.md`](AGENTS.md)** — The 10 Iron Architectural Rules & Pre-Commit Checklist.
2. **[`HISN_WINDOWS_CONTEXT.md`](HISN_WINDOWS_CONTEXT.md)** — The Single Source of Truth (SSOT) for architecture, roadmap, and security boundaries.

### Summary of the 10 Iron Architectural Rules
1. **Zero-Polling Law:** Strictly event-driven (`NetworkChange`, `SetWinEventHook`, Named Pipe push, SSE). Never write `while(true) { await Task.Delay(...); }`.
2. **Safe Gateway Exclusivity Law:** ONLY `src/Hisn.Platform.Windows` may reference `CsWin32`, P/Invoke, `Microsoft.Win32`, WFP, or ACL APIs.
3. **Privilege Boundary Law:** `Hisn.UI` runs unprivileged and never enforces locks or stores local policy state. `Hisn.Service` (Session 0 `LocalSystem`) is the sole authority.
4. **Teardown-First & VM Safety Law:** Implement deterministic rollback in `IWindowsTeardownManager` **before** writing any activation code. Never test live OS hooks on your daily host.
5. **Developer Sanctuary Law:** Preserve emergency recovery paths (`Emergency-Restore-Internet.bat`, `Emergency-Teardown.ps1`).
6. **Self-Network Lifeline Law:** Never allow WFP filters or blackhole rules to block `Hisn.Service` sync or OTA endpoints.
7. **No WinDivert Law:** Never introduce `WinDivert.sys`. Use native user-mode WFP (`Fwpm*`) APIs only.
8. **No Catch-All NRPT Law (v1.0):** Use Adapter IPv4+IPv6 DNS locking + WFP enforcement + Browser Policies.
9. **Strict Nullability & Immutability:** `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, zero unproven `!`, immutable `record` types, and strict `CancellationToken` propagation.
10. **Living Context & Test Verification Law:** Update `HISN_WINDOWS_CONTEXT.md` when changing modules and pass all builds and tests.

---

## 2. Sandbox-First Testing Requirement

Never test `Hisn.Service` or live WFP/DNS/ACL hooks on your daily host machine. Always use **Windows Sandbox**:

```powershell
.\scripts\Run-Sandbox.ps1
```

Keep [`Emergency-Restore-Internet.bat`](Emergency-Restore-Internet.bat) available if you ever need to reset WFP/DNS on a test machine.

---

## 3. Build & Test Verification

Before opening a Pull Request, verify that the solution builds cleanly with zero warnings and passes all unit and architecture guardrail tests:

```powershell
dotnet build Hisn.sln -c Release
dotnet test Hisn.sln -c Release
```

---

## 4. Contributor License Agreement (CLA)

Every Pull Request and contribution requires your agreement to our **[Contributor License Agreement (`CLA.md`)](CLA.md)**. By submitting a Pull Request, you confirm that you have read and agreed to `CLA.md`.

---

## ملخص بالعربية (Arabic Summary)

- **القراءة الإلزامية:** يجب قراءة [`AGENTS.md`](AGENTS.md) و[`HISN_WINDOWS_CONTEXT.md`](HISN_WINDOWS_CONTEXT.md) والالتزام بالقوانين المعمارية الحديدية العشرة (منع الـ Polling، حصرية بوابة `Hisn.Platform.Windows`، حدود الصلاحيات، الاسترداد أولاً، الصرامة في Nullability).
- **الاختبار داخل Windows Sandbox:** يُمنع اختبار خدمة `Hisn.Service` أو خطافات النظام مباشرة على جهازك الرئيسي؛ استخدم دائماً `.\scripts\Run-Sandbox.ps1`.
- **التحقق قبل الإرسال:** تأكد من نجاح `dotnet build Hisn.sln -c Release` بصفر أخطاء وصفر تحذيرات، ونجاح `dotnet test Hisn.sln -c Release` بنسبة 100%.
- **اتفاقية المساهم (CLA):** إرسال أي طلب دمج (Pull Request) يعني موافقتك التلقائية على بنود [`CLA.md`](CLA.md).
