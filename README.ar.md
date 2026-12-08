[English](README.md)

# حِصْن للويندوز (Hisn for Windows)

[![Status: v1.1.0 Stable](https://img.shields.io/badge/Status-v1.1.0%20Stable-brightgreen.svg)](#الحالة-الحالية-الإصدار-المستقر-v110)
[![Build and Test](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/dr-mohammed-hamed/hisn-windows/actions/workflows/ci.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

**حِصْن للويندوز** هو نظام مفتوح المصدر ومحصّن ضد العبث لـ **الأمان الأسري**، و**فلترة الـ DNS غير القابلة للتجاوز**، و**التدقيق الجنائي للأحداث**، و**ضبط النفس السلوكي** على نظامي Windows 10 وWindows 11. صُمّم المشروع بنفس الصرامة المعمارية والعقلية الدفاعية لـ *حِصْن للأندرويد*، وطُوّر خصيصاً ليتوافق مع معمارية الأمان في نواة Windows NT باستخدام **.NET 10 LTS** و**WPF-UI**.

> [!NOTE]
> ### الحالة الحالية: الإصدار المستقر v1.1.0
> **وصل تطبيق حِصْن للويندوز إلى الإصدار المستقر v1.1.0 (خروج من المرحلة التجريبية):**
> - **المزايا المنفذة:** المعمارية النظيفة، خدمة الجلسة 0 والمراقب (`Hisn.Service` & `Hisn.Watchdog`)، اتصال Named Pipe، قفل DNS المحولات، قواعد WFP لحجب Port 53/DoH/DoT، تعطيل QUIC/HTTP3 في المتصفحات، البحث الآمن الشامل (Google وBing وYouTube وDuckDuckGo وBrave Search)، جدار تطبيقات Win32 وUWP/MSIX مع خيار حجب التشغيل الكامل، الكشف التلقائي لبوابات الدخول (Captive Portal)، جدولة حظر التجوال الليلي (Curfew)، قفل ضبط النفس (`.hisnkey` مع مهلة الانتظار Cooldown)، التوقيت الموثوق SNTP، النسخ الاحتياطي واستعادة السياسات بصيغة JSON، قاعدة بيانات SQLite WAL، ومُثبّت MSI قياسي عبر WiX v5 مع الاسترداد الحتمي.
> - **التثبيت:** قم بتنزيل ملف `Hisn-v1.1.0-win-x64.msi` من [صفحة الإصدارات](https://github.com/dr-mohammed-hamed/hisn-windows/releases) وشغّله بصلاحيات المسؤول، أو ابنِ المُثبّت محلياً عبر `.\installer\Hisn.Installer\Build-Msi.ps1`.
> - للإبلاغ عن أي ملاحظات عبر [GitHub Issues](https://github.com/dr-mohammed-hamed/hisn-windows/issues).

---

## رؤية المشروع والأهداف الأساسية

- **حماية غير قابلة للتجاوز:** لا يستطيع المستخدم العادي أو المراهق المندفع تعطيل فلترة الـ DNS عبر تغيير إعدادات محول الشبكة، أو تبديل الشبكات، أو تعديل إعدادات المتصفح (DoH)، أو إنهاء العمليات، أو التلاعب بساعة النظام.
- **معمارية نظيفة معزولة الطبقات (Clean Architecture):** فصل صارم للمسؤوليات بحيث لا تعرف طبقة النطاق (`Hisn.Core`) أي شيء عن واجهات Win32 أو إطار الواجهة أو مزود قاعدة البيانات.
- **الاسترداد أولاً والأمان الحتمي (Teardown-First):** كل آلية حماية على مستوى نظام التشغيل يُبنى لها مسار استرداد حتمي غير مُعطّل للنظام داخل `IWindowsTeardownManager` قبل كتابة كود التفعيل.
- **ثنائي اللغة بالتصميم:** دعم أصيل ومتكامل للغة **العربية (RTL)** و**الإنجليزية (LTR)**.

---

## نظرة عامة على المعمارية

يفرض «حِصْن» حداً صارماً للصلاحيات بين واجهة المستخدم غير المُميزة وخدمة الخلفية العاملة بصلاحيات `NT AUTHORITY\SYSTEM` في Session 0:

```text
Hisn.UI (واجهة WPF-UI بصلاحيات مستخدم عادي، دعم RTL/LTR)
   ▲
   │  اتصال أنابيب مُصادق عليه Named Pipe IPC (\\.\pipe\hisn_service_ipc)
   ▼
Hisn.Service + Hisn.Watchdog (الجلسة 0 — NT AUTHORITY\SYSTEM)
   ├── Hisn.Core              (سياسات النطاق الثابتة والعقود البرمجية)
   ├── Hisn.Data              (قاعدة بيانات SQLite WAL واستعلامات معلمة)
   ├── Hisn.Cloud             (عقود المزامنة والتحديثات)
   └── Hisn.Platform.Windows  (البوابة الحصرية الآمنة لـ WFP وDNS وACLs وSCM)
```

- **`Hisn.UI`**: تطبيق سطح مكتب بصلاحيات مستخدم عادي (`WPF-UI` + `CommunityToolkit.Mvvm`). لا يفرض أي أقفال مباشرة ولا يخزن حالة السياسات محلياً.
- **`Hisn.Service` و`Hisn.Watchdog`**: خدمات ويندوز تعمل في Session 0 مع مراقبة نبض متبادلة، وإصلاح ذاتي مدفوع بالأحداث، وصلاحيات `LocalSystem` حصرية.
- **`Hisn.Platform.Windows`**: المشروع **الوحيد** المسموح له باستدعاء Win32 APIs و`CsWin32` ومنصة تصفية ويندوز (WFP `Fwpm*`) وقفل DNS على محولات الشبكة وسياسات المتصفحات وصلاحيات ACLs.
- **`Hisn.Data`**: تخزين محلي عبر `Microsoft.Data.Sqlite` بوضع Write-Ahead Logging (`PRAGMA journal_mode=WAL;`).

---

## المتطلبات الأساسية

- **نظام التشغيل:** Windows 10 (21H2+) أو Windows 11 (x64 / ARM64)
- **حزمة التطوير:** [.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0)
- **بيئة الاختبار (موصى بها):** تفعيل ميزة **Windows Sandbox** للاختبار المعزول والآمن.

---

## تحذير أمان حرج

> [!CAUTION]
> **لا تقم أبداً بتشغيل `Hisn.Service` مباشرة على جهاز التطوير اليومي الخاص بك** دون فهم كامل لآلية عمل خدمات Session 0، وقواعد منصة تصفية ويندوز (WFP)، وقفل DNS على محولات الشبكة.
>
> - **اختبر دائماً داخل Windows Sandbox:** استخدم [`scripts/Run-Sandbox.ps1`](scripts/Run-Sandbox.ps1) و[`HisnSandbox.wsb`](HisnSandbox.wsb) لبناء وتشغيل وتحديث «حِصْن» بأمان تام داخل بيئة معزولة.
> - **الاسترداد الفوري للإنترنت:** احتفظ بملف [`Emergency-Restore-Internet.bat`](Emergency-Restore-Internet.bat) في متناول يدك دائماً لإعادة ضبط إعدادات WFP وDNS فوراً دون الحاجة للإنترنت في حال التشغيل على جهاز حقيقي.

---

## البناء والاختبار

تستخدم جميع المشاريع إدارة الحزم المركزية (`Directory.Packages.props`) مع تفعيل `<Nullable>enable</Nullable>` و`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.

```powershell
# بناء الحل بالكامل بوضع Release (يجب أن يكتمل بصفر أخطاء وصفر تحذيرات)
dotnet build Hisn.sln -c Release

# تشغيل جميع اختبارات الوحدة واختبارات الحواجز المعمارية
dotnet test Hisn.sln -c Release
```

لتشغيل المشروع واختباره داخل Windows Sandbox:

```powershell
.\scripts\Run-Sandbox.ps1
```

---

## المساهمة والأمان

- **المساهمة:** يُرجى قراءة [`CONTRIBUTING.md`](CONTRIBUTING.md) و[`AGENTS.md`](AGENTS.md) و[`HISN_WINDOWS_CONTEXT.md`](HISN_WINDOWS_CONTEXT.md) قبل إجراء أي تعديل. تتطلب كل مساهمة (Pull Request) الموافقة على [`CLA.md`](CLA.md).
- **الأمان والثغرات:** يُرجى **عدم** فتح تذاكر عامة (Public Issues) للإبلاغ عن الثغرات الأمنية أو طرق تجاوز الحماية. اتبع سياسة الإفصاح المسؤول في [`SECURITY.md`](SECURITY.md).
- **ميثاق السلوك:** تخضع المشاركة في المجتمع لـ [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md).

---

## الترخيص والترخيص التجاري

- **النسخة المجتمعية:** مرخصة بموجب **رخصة جنو العمومية الإصدار 3.0 (GNU GPL-3.0)** — راجع [`LICENSE`](LICENSE) للتفاصيل الكاملة.
- **اتفاقية ترخيص المساهم:** تخضع جميع المساهمات لاتفاقية [`CLA.md`](CLA.md).
- **الترخيص التجاري والملكية الخاصة:** جميع حقوق الترخيص التجاري أو الخاص **محفوظة حصرياً للمؤلف (د. محمد حامد / Dr. Mohammed Hamed)**. للاستفسارات التجارية، يُرجى التواصل مباشرة مع المؤلف.
