---
trigger: always_on
description: Mandatory Windows NT & C# / .NET 10 Architecture Constitution and AI Failure Prevention Rules for Hisn Windows.
---

# 📜 دستور هندسة برمجيات حِصْن لويندوز (C# & .NET 10 Windows Architecture Constitution)

> **الإلزامية:** هذا الدستور ملزم تعاقدياً بنسبة 100% لكافة نماذج ووكلاء الذكاء الاصطناعي (AI Coding Agents).  
> **المرجع الأعلى (SSOT):** وثيقة `HISN_WINDOWS_CONTEXT.md` و `AGENTS.md`.  
> **البيئة التقنية:** .NET 10 LTS (`net10.0` & `net10.0-windows`)، C# 13/14، WPF-UI، و Windows Services (Session 0).

---

## 🏛️ الباب الأول: القوانين المعمارية الحديدية العشرة (The 10 Iron Architectural Rules)

1. **قانون الصفر-استطلاع (Zero-Polling Law):**
   يُحظر منعاً باتاً كتابة حلقات الفحص الدوري والانتظار الساذج مثل `while(true) { await Task.Delay(...); }`.
   الاعتماد حصراً على أحداث نظام التشغيل والشبكة والواجهة (`NetworkChange.NetworkAddressChanged`، `SetWinEventHook`، أحداث أنابيب Named Pipe، أو Server-Sent Events).

2. **قانون حصرية بوابة المنصة (Safe Gateway Exclusivity Law):**
   مشروع `src/Hisn.Platform.Windows` هو **الوحيد والمحصور تماماً** المسموح له باستدعاء `CsWin32`، P/Invoke، `Microsoft.Win32`، واجهات WFP، أو صلاحيات الـ ACLs.
   استدعاء Win32 APIs مباشرة داخل `Hisn.Core` أو `Hisn.Data` أو `Hisn.UI` هو انتهاك خطير ومرفوض فورياً.

3. **قانون حدود الصلاحيات (Privilege Boundary Law):**
   تطبيق الواجهة `Hisn.UI` يعمل بصلاحيات المستخدم العادي (Unprivileged Standard User) في جلسة سطح المكتب التفاعلية، ولا يمتلك أي صلاحيات قفل مباشر للنظام أو تخزين حالة محلية مستقلة.
   خدمة `Hisn.Service` (العاملة كـ `NT AUTHORITY\SYSTEM` في Session 0) هي السلطة الحصرية للسياسات وتطبيق الحماية.

4. **قانون الاسترداد أولاً وأمان بيئات الاختبار (Teardown-First & VM Safety Law):**
   أي درع حماية أو قفل على مستوى نظام التشغيل **يجب** أن يُبرمج له استرداد حتمي غير قابل للتعطيل (Deterministic Rollback) في `IWindowsTeardownManager` **قبل** كتابة كود التفعيل.
   يُمنع تجربة خطافات ويندوز الحية على الأجهزة الحقيقية؛ الاختبار يتم حصراً داخل **Windows Sandbox** (`HisnSandbox.wsb`) أو آلات Hyper-V/VMware الافتراضية.

5. **قانون طوق النجاة للمطور (Developer Sanctuary Law):**
   يجب الحفاظ دائماً على مسارات الاسترداد والطوارئ أثناء التطوير (`Emergency-Teardown.ps1` و `Sandbox-Console.ps1`). يُحظر تعطيل أدوات تصحيح الأخطاء (Visual Studio / Debuggers) إلا في وضع الإنتاج النهائي الصارم.

6. **قانون شريان اتصال الخدمة (Self-Network Lifeline Law):**
   يُحظر تحت أي ظرف السماح لقواعد درع الشبكة (WFP) أو ثقوب الفلترة السوداء بحجب خدمة `Hisn.Service` عن الاتصال بنقاط نهاية المزامنة، خوادم الوقت SNTP، أو تحديثات OTA على Cloudflare R2.

7. **قانون حظر WinDivert (No WinDivert Law):**
   يُحظر منعاً باتاً إدخال برامج تشغيل خارجية غير موقعة مثل `WinDivert.sys`. الاعتماد حصراً على واجهات منصة ويندوز الأصلية (Windows Filtering Platform - `Fwpm*` user-mode APIs).

8. **قانون تجنب NRPT الشامل في الإصدار الأول (No Catch-All NRPT Law v1.0):**
   تجنب قواعد جدول سياسة تحليل الأسماء الشاملة (Catch-All NRPT) في v1.0. الحماية تُبنى على قفل محولات الشبكة IPv4+IPv6 DNS، وقواعد WFP، وسياسات المتصفحات المؤسسية (Chrome, Edge, Brave, Firefox).

9. **قانون الصرامة في التحقق من الفراغ والثبات (Strict Nullability & Immutability):**
   تفعيل `<Nullable>enable</Nullable>` و `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` بشكل إلزامي.
   صفر علامات تعجب غير مبررة للتحايل على الـ Null (`!`)، استخدام سجلات C# غير القابلة للتغيير (`record`) للسياسات والـ DTOs، والتمرير الصارم لرموز الإلغاء (`CancellationToken`).

10. **قانون السياق الحي والإثبات الواقعي (Living Context & Test Verification Law):**
    أي تغيير في الوحدات البرمجية يستوجب تحديث `HISN_WINDOWS_CONTEXT.md`، واجتياز `dotnet build Hisn.sln -c Release` بصفر أخطاء وصفر تحذيرات، واجتياز `dotnet test Hisn.sln` بنسبة نجاح 100%.

---

## ⚠️ الباب الثاني: كتالوج أخطاء وهلوسات الذكاء الاصطناعي في C# و Windows NT
**(AI Hallucination & Failure Catalog for Windows Developers)**

### 1. فخ `async void` وانهيار العملية (Async Void Process Crash)
* **المشكلة:** تقوم نماذج الذكاء الاصطناعي بكتابة دوال `async void` بدلاً من `async Task`. في بيئة .NET، إذا حدث استثناء داخل `async void`، لا يمكن التقاطه بواسطة المستدعي ويتسبب فوراً في انهيار كامل لعملية الخدمة (`UnhandledException` / Fail-Fast).
* **المعيار الإلزامي:** جميع الدوال غير المتزامنة يجب أن تُرجع `Task` أو `Task<T>`. الاستثناء الوحيد هو معالجات أحداث واجهة المستخدم (WPF Event Handlers)، ويجب تطويقها بالكامل بـ `try-catch` داخلي لحماية العملية.

### 2. تسريب مقابض Win32 وموارد WFP (Native Handle & Memory Leaks)
* **المشكلة:** عند استدعاء P/Invoke أو فتح محرك WFP عبر `FwpmEngineOpen0`، تفترض نماذج AI أن Garbage Collector سيقوم بتحرير الموارد. يؤدي ذلك إلى بقاء فلاتر الشبكة عالقة في كيرنل ويندوز حتى بعد إيقاف الخدمة.
* **المعيار الإلزامي:** تغليف كافة المقابض الأصلية داخل `SafeHandle`، وتنفيذ `IDisposable` / `IAsyncDisposable`، وضمان استدعاء `FwpmEngineClose0` و `FwpmFilterDeleteById0` بشكل حتمي داخل كتل `finally`.

### 3. تجميد خيط الواجهة والتحويل غير الآمن (WPF Thread Marshaling & UI Freeze)
* **المشكلة:** تقوم نماذج AI بتحديث خصائص الواجهة من خيوط خلفية مباشرة دون استخدام `Dispatcher`، أو استدعاء عمليات إدخال/إخراج متزامنة داخل معالجات الواجهة مما يجمد تطبيق الـ WPF.
* **المعيار الإلزامي:** استخدام `DispatcherQueue` أو `App.Current.Dispatcher.InvokeAsync` عند تمرير البيانات للواجهة، واستخدام `ConfigureAwait(false)` في كافة طبقات الخدمات (`Hisn.Service` و `Hisn.Data`) لتجنب أقفال التزامن (Deadlocks).

### 4. حلقة الفحص والتنفيذ اللانهائية مع السجلات والمحولات (Observer Feedback Loops)
* **المشكلة:** عند الاستماع لحدث `NetworkAddressChanged`، يقوم الوكيل بإعادة كتابة خوادم الـ DNS فوراً. كتابة الـ DNS تُطلق حدث `NetworkAddressChanged` جديد، ليدخل التطبيق في عاصفة استدعاءات تستهلك المعالج.
* **المعيار الإلزامي (Check-Before-Write):** يُحظر استدعاء دوال تعديل النظام إلا بعد التأكد من أن القيمة الحالية تختلف عن القيمة المستهدفة.

### 5. التحايل على التوقيت والتلاعب بساعة النظام (Wall-Clock Manipulation Bypass)
* **المشكلة:** استخدام `DateTime.Now` أو `DateTime.UtcNow` لحساب فترات الحظر ومواقيت الاستخدام. يستطيع المستخدم الالتفاف على الحماية ببساطة عبر تغيير توقيت الويندوز يدوياً.
* **المعيار الإلزامي:** استخدام التوقيت الأحادي العتادي (Monotonic Hardware Clock) عبر `Stopwatch.GetTimestamp()` أو `Environment.TickCount64` لحساب الفترات المنقضية، والتحقق الدوري عبر مزود الوقت الموثوق `ITrustedTimeProvider` (SNTP).

### 6. حقن استعلامات SQLite والتعديل غير المتزامن (SQLite Injection & Concurrency)
* **المشكلة:** دمج مدخلات المستخدم داخل استعلامات SQL عبر دمج النصوص (`$"SELECT * WHERE id = '{id}'"`).
* **المعيار الإلزامي:** استخدام الاستعلامات المعلمة (Parameterized Queries) حصراً عبر `SqliteParameter`، وتفعيل وضع الكاتبة في السجل `PRAGMA journal_mode=WAL;` لضمان أداء قراءة وكتابة فائق التزامن.
