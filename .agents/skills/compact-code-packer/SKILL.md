---
name: compact-code-packer
description: >-
  Universal Token-Minimized Codebase Packer & AI Context Generator: Scans any project
  across all programming languages (Android/Kotlin, Flutter/Dart, TypeScript, JavaScript,
  Python, Rust, Go, Swift, C#, C++, etc.), extracts full functional source code, strips
  non-functional overhead (comments, blank lines, unassigned imports, redundant indentation)
  while strictly preserving string literals, joins line continuations, and compiles a single
  compact file (repomix-output-compact.txt) with dominant prefix aliasing. Enforces zero
  GitHub leakage by verifying and updating .gitignore. Triggered when user asks to "pack code",
  "compact codebase", "ملف كود وظيفي", "ضغط الكود للذكاء الاصطناعي", "repomix compact",
  "تجهيز الكود للـ ai", "حزم الكود", or invokes /compact-code or /pack-code.
---

# 📦 Universal Compact Codebase Packer (Token-Minimized AI Context Generator)

> **Core Philosophy**: Enable developer agents and AI models to ingest an entire application's functional codebase within minimal token budgets, with **Zero Functional Loss** and **Guaranteed Zero GitHub Leakage**. Every byte of comment, redundant indentation, and blank space is pruned, while string literals, configurations, and core business logic remain 100% intact.

---

## 🚫 The Iron Rules (القوانين الحديدية)

1. **ZERO GITHUB LEAKAGE**: The generated compact file (default `repomix-output-compact.txt` or `repomix-output*`) must NEVER be committed to Git or pushed to GitHub. The skill automatically verifies and updates `.gitignore`.
2. **ZERO SEMANTIC LOSS**: Never corrupt, truncate, or alter string literals, multiline strings (`"""`, `'''`, `` ` ``, `r#""#`), or business logic. Code must remain functionally identical.
3. **UNIVERSAL MULTI-STACK**: Must operate autonomously across any language or ecosystem (Android/Kotlin, Flutter/Dart, Node/TypeScript, Python, Rust, Go, Swift, C#, C++, etc.) with zero external dependencies (Python standard library only).
4. **EXPLAIN VALUE & STATS**: Present results clearly to the project manager: number of files packed, original size vs compact size, percentage of tokens saved, and clickable file link.

---

## 🧭 Workflow Architecture

```mermaid
flowchart TD
    Trigger(["User Invokes /compact-code or asks to pack codebase"]) --> S1["المرحلة 1: فحص بيئة المشروع ومسار المستودع"]
    S1 --> S2["المرحلة 2: تشغيل محرك الضغط الشامل (compact_packer.py)"]
    S2 --> S3["المرحلة 3: التحقق الجنائي من إخفاء الملف عن Git (.gitignore)"]
    S3 --> S4["المرحلة 4: حساب نسبة التوفير وتقديم التقرير للمستخدم"]
    S4 --> Done(["ملف موحّد جاهز للإرسال للذكاء الاصطناعي بنسبة توفير فائقة"])
```

---

## ⚡ Execution Instructions for the Agent

When this skill is activated, execute the following steps:

### الخطوة 1: تحديد مسار المشروع وموقع السكريبت
يقوم الوكيل بتشغيل أداة الحزم الشاملة الموجودة في مسار المهارة:
- **المسار العام للسكريبت:** `C:\Users\mh228\.agents\skills\compact-code-packer\scripts\compact_packer.py`
- **أو المسار المحلي للمشروع:** `.agents\skills\compact-code-packer\scripts\compact_packer.py`

### الخطوة 2: تنفيذ أمر الحزم
قم بتشغيل السكريبت باستخدام الأمر التالي في موجه الأوامر (PowerShell):

```powershell
python "C:\Users\mh228\.agents\skills\compact-code-packer\scripts\compact_packer.py" --root "." --output "repomix-output-compact.txt"
```

#### خيارات إضافية حسب طلب المستخدم:
- **إبقاء الـ imports (عدم حذفها):** أضف المعامل `--keep-imports`.
- **تضمين ملفات الاختبار (Tests):** أضف المعامل `--include-tests`.
- **تغيير اسم الملف الناتج:** أضف `--output "path/to/custom-name.txt"`.

### الخطوة 3: التحقق من الحماية ضد التسريب إلى GitHub
يتأكد السكريبت تلقائياً من إضافة `repomix-output*` إلى `.gitignore`. ويقوم الوكيل بالتحقق الإضافي:
```powershell
git check-ignore -v repomix-output-compact.txt
```

### الخطوة 4: تقديم التقرير للمستخدم
يعرض الوكيل للمستخدم ملخصاً رقمياً واضحاً يتضمن:
- عدد الملفات الوظيفية المضمنة.
- الحجم الأصلي مقابل الحجم المضغوط.
- نسبة التوفير في التوكينز / الحجم (عادةً ما بين 30% إلى 50%).
- رابط مباشر قابل للنقر للملف الناتج: `[repomix-output-compact.txt](file:///...)`.
- تأكيد الإخفاء التام عن GitHub.
