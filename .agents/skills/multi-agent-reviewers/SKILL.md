---
name: multi-agent-reviewers
description: Multi-pass adversarial code review, automated bug-hunting, surgical fixing, and constitution auditing loop powered by specialized subagents with full parent permissions and adaptive tree delegation for Hisn Windows (.NET 10 / C#). Use when user says "multi-agent-reviewers", "multi agent review", "راجع الكود عبر الوكلاء", "فحص متعدد الوكلاء", or after completing a feature to ensure 0 critical/major issues and constitution compliance before commit.
---

# Multi-Agent Reviewers (نظام المراجعة والتدقيق متعدد الوكلاء لحِصْن ويندوز)

## 📌 نظرة عامة والمعمارية

تقوم هذه المهارة بتحويل الوكيل الرئيسي إلى **قائد ومدير عام (Leader Agent)** يدير دورة مراجعة مغلقة وشجرة هرمية من الوكلاء الفرعيين المزودين بـ **كامل صلاحيات الوكيل الأم** (`enable_write_tools: true`, `enable_subagent_tools: true`, `enable_mcp_tools: true`) لفحص كود C# و .NET 10 ومعمارية Windows NT.

تعتمد المهارة مبدأ **التفريع الشجري الذكي المشروط (Adaptive Tree Delegation)**:
1. **Subagent 1: الفاحص التشكيكي العام (Lead Adversarial Auditor)** — يدير الفحص التشكيكي الصارم للفلاتر الستة ويفرع وكلاء فرعيين في التعديلات الكبيرة متعددة الطبقات.
2. **Subagent 2: المصلح الجراحي (Surgical Fixer)** — يمتلك صلاحيات الكتابة الحصرية لتطبيق الإصلاحات الدقيقة وفق القوانين الحديدية العشرة دون المساس بباقي الكود.
3. **Subagent 3: المدقق الدستوري (Constitution Auditor)** — يتحقق إجبارياً من التوافق التام مع ميثاق حِصْن ويندوز (`.specify/memory/constitution.md` و `AGENTS.md`).

---

## 🌳 مخطط سير العمل الشجري والدائري المغلق (Adaptive Gauntlet Loop)

```mermaid
flowchart TD
    A[طلب المراجعة / انتهاء التعديل] --> B{هل التعديل متعدد الطبقات أو كبير؟}
    
    B -- نعم: تفريع شجري هرمي -- --> D1[Lead Auditor: يفرع وكلاء فرعيين بالتوازي Tier 2]
    D1 --> SubPlatform[Child 1A: فاحص بوابات ويندوز WFP والاسترداد Teardown]
    D1 --> SubConcurrency[Child 1B: فاحص التزامن وقانون الصفر-استطلاع و async]
    D1 --> SubData[Child 1C: فاحص SQLite WAL والـ Architecture Tests]
    SubPlatform & SubConcurrency & SubData --> D1Report[تجميع التقرير التشكيكي الشامل]
    
    B -- لا: تعديل محدد -- --> D2[Lead Auditor: فحص تشكيكي مباشر بعمق 1]
    
    D1Report & D2 --> E{هل توجد أخطاء؟}
    E -- نعم --> F{هل تجاوزنا 3 جولات؟}
    F -- نعم --> G[تدخل القائد المباشر Circuit Breaker]
    F -- لا --> H[إطلاق Subagent 2: المصلح الجراحي Surgical Fixer]
    H --> B
    
    E -- 0 أخطاء --> I[إطلاق Subagent 3: المدقق الدستوري الإجباري]
    I --> J{هل يوجد تعارض دستوري أو كسر للقوانين الـ 10؟}
    J -- نعم --> F
    J -- 100% متطابق --> K[فحص القائد المستقل: dotnet build & dotnet test]
    K --> L[توليد التقرير التنفيذي Artifact وإعلان الجاهزية]
```

---

## ⚙️ إعداد الصلاحيات الإلزامي لجميع الوكلاء

عند استدعاء أو تعريف أي وكيل فرعي، يتم تمرير كامل حزمة الصلاحيات:
```json
{
  "enable_write_tools": true,
  "enable_subagent_tools": true,
  "enable_mcp_tools": true
}
```

---

## 📋 مراحل التنفيذ التفصيلية

### المرحلة 1: إطلاق الفاحص التشكيكي (Lead Adversarial Auditor)
يُطلق الوكيل الأول بكامل الصلاحيات باستخدام:
📄 [references/adversarial-auditor-prompt.md](references/adversarial-auditor-prompt.md).

### المرحلة 2: الإصلاح الجراحي وإعادة الفحص (Refinement Loop)
- **مبدأ الكاتب المنفرد (Single-Writer Safety)**: وكلاء التدقيق يقرؤون فقط، والتعديل محصور في **Subagent 2 (Surgical Fixer)** باستخدام:
  📄 [references/surgical-fixer-prompt.md](references/surgical-fixer-prompt.md).
- أي تعديل يُجريه المصلح يُعاد فحصه فوراً لضمان عدم توليد آثار جانبية.

### المرحلة 3: التدقيق الدستوري والدورة المغلقة (Constitution Closed Loop)
يُطلق **Subagent 3 (Constitution Auditor)** باستخدام:
📄 [references/constitution-auditor-prompt.md](references/constitution-auditor-prompt.md).

### المرحلة 4: بوابة الإثبات الواقعي للمدير العام (Empirical Gate)
يقوم الوكيل القائد بتشغيل الفحص المستقل:
```powershell
dotnet build Hisn.sln --configuration Release
dotnet test Hisn.sln
```
ويشترط 0 أخطاء، 0 تحذيرات، ونجاح كافة الاختبارات بنسبة 100%.
