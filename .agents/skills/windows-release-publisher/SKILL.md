---
name: windows-release-publisher
description: >
  Autonomous end-to-end production Windows release publisher for Hisn Windows (.NET 10 LTS): increments version numbers,
  compiles self-contained 64-bit production binaries via dotnet publish, packages and signs .hisnup OTA archives with ECDSA P-384 + SHA-384,
  generates OtaManifestDto version.json metadata, and deploys updates to Cloudflare R2 via wrangler.
  Triggers when the user asks to build or publish a new Windows release, bump version, upload an update to R2, or invokes
  /publish, /release, "بناء ورفع نسخة ويندوز جديدة", "إصدار ويندوز جديد", "ارفع إصدار جديد", "ارفع نسخة للسحابة", "انشر التطبيق", "انشر التحديث", "تحديث R2".
---

# 🚀 Hisn Windows Autonomous Release & Distribution Publisher

> **Core Purpose**: Completely automates the production OTA release lifecycle for Hisn Windows via [`scripts/Publish-HisnOtaRelease.ps1`](file:///d:/b/hisn_pc/scripts/Publish-HisnOtaRelease.ps1): increments version numbers in `Directory.Build.props`, compiles self-contained 64-bit executables (`Hisn.Service`, `Hisn.UI`, `Hisn.Watchdog`), packages and signs `.hisnup` archives with ECDSA P-384 + SHA-384 via [`scripts/Sign-HisnUpdate.ps1`](file:///d:/b/hisn_pc/scripts/Sign-HisnUpdate.ps1), generates `OtaManifestDto` `version.json` metadata, uploads to Cloudflare R2 using `wrangler`, and verifies HTTP 200 availability.

---

## 🧭 The Autonomous Release Workflow

```mermaid
flowchart TD
    Trigger(["User: 'انشر نسخة جديدة' / /publish"]) --> S1["1. فحص الإصدار الحالي وتحديثه في Directory.Build.props"]
    S1 --> S2["2. بناء حزم الإنتاج الذاتية (win-x64) في dist/ota-staging/vX.Y.Z"]
    S2 --> S3["3. تغليف وتوقيع .hisnup بـ ECDSA P-384 + SHA-384 وتوليد version.json"]
    S3 --> S4["4. رفع .hisnup و version.json إلى Cloudflare R2 عبر wrangler"]
    S4 --> S5["5. التحقق من رابط version.json العام (HTTP 200 OK)"]
    S5 --> Done(["6. تقديم التقرير التنفيذي النهائي للـ PM"])
```

---

## ⚡ Quick Execution (Recommended)

Run [`scripts/Publish-HisnOtaRelease.ps1`](file:///d:/b/hisn_pc/scripts/Publish-HisnOtaRelease.ps1):

```powershell
# Auto-bump Patch (+1) from Directory.Build.props, build, sign, upload to R2, and verify:
.\scripts\Publish-HisnOtaRelease.ps1 -ReleaseNotes "Summary of changes"

# Or specify an explicit version and/or mandatory flag:
.\scripts\Publish-HisnOtaRelease.ps1 -Version "1.0.2" -ReleaseNotes "Security & OTA fixes" -Mandatory

# Dry-run local build & signing without uploading to R2:
.\scripts\Publish-HisnOtaRelease.ps1 -SkipUpload
```

---

## 📋 Operational Stages (Automated by `Publish-HisnOtaRelease.ps1`)

### المرحلة 1: تحديد بيانات الإصدار (Version Bump)
1. يقرأ السكريبت ملف [`Directory.Build.props`](file:///d:/b/hisn_pc/Directory.Build.props) لاستخراج `<Version>`.
2. إذا لم يُمرّر `-Version`، يقوم بزيادة رقم التصحيح (`Patch`) تلقائياً بمقدار `+1` (مثلاً `1.0.1` -> `1.0.2`).
3. يحدّث `<Version>`، `<AssemblyVersion>` (`X.Y.Z.0`)، و `<FileVersion>` (`X.Y.Z.0`) في `Directory.Build.props`.

---

### المرحلة 2: بناء حزم الإنتاج المدمجة (Compile Self-Contained Release Binaries)
1. ينفّذ `dotnet publish` بإعدادات `Release` و `win-x64` و `--self-contained true` للمشاريع الثلاثة إلى مجلد `dist/ota-staging/v<VERSION>`:
   - `src/Hisn.Service/Hisn.Service.csproj` -> `Hisn.Service.exe` (خدمة النظام Session 0)
   - `src/Hisn.UI/Hisn.UI.csproj` -> `Hisn.UI.exe` (واجهة المستخدم WPF)
   - `src/Hisn.Watchdog/Hisn.Watchdog.csproj` -> `Hisn.Watchdog.exe` (خدمة المراقبة التبادلية)

---

### المرحلة 3: تغليف وتوقيع حزمة `.hisnup` وتوليد `version.json`
1. يستدعي [`scripts/Sign-HisnUpdate.ps1`](file:///d:/b/hisn_pc/scripts/Sign-HisnUpdate.ps1) باستخدام مفتاح التوقيع الخاص في `.secrets/hisn-signing-private.pem` لإنتاج:
   - `dist/ota/Hisn-Update-v<VERSION>.hisnup` (أرشيف موقّع بخوارزمية `ECDSA-P384-SHA384` ويحتوي على `manifest.json` و `payload/*`).
   - `dist/ota/version.json` المطابق لنموذج `OtaManifestDto`:
     ```json
     {
       "TargetVersion": "<VERSION>",
       "DownloadUrl": "https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows/Hisn-Update-v<VERSION>.hisnup",
       "Sha256Hash": "<LOWERCASE_SHA256_HEX>",
       "ExpectedAuthenticodeSubject": "",
       "PackageSizeBytes": 123456789,
       "ReleasedAtUtc": "<ISO8601_UTC>",
       "IsMandatorySecurityUpdate": false,
       "SignatureBase64": "<ECDSA_P384_SIGNATURE_BASE64>",
       "SignatureAlgorithm": "ECDSA-P384-SHA384",
       "ReleaseNotes": "<RELEASE_NOTES>"
     }
     ```

---

### المرحلة 4: الرفع إلى Cloudflare R2
يرفع السكريبت الملفين إلى الباكت `antiporn-releases/windows` عبر `wrangler`:
1. `Hisn-Update-v<VERSION>.hisnup` مع `--content-type "application/octet-stream"`.
2. `version.json` مع `--content-type "application/json"` و `--cache-control "no-cache, no-store, must-revalidate"`.

---

### المرحلة 5: التحقق وضمان سلامة الرابط العام
1. يجري فحص `HEAD` على `https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows/version.json` للتأكد من الاستجابة بـ `HTTP 200`.
2. يقدّم تقريراً تنفيذياً كاملاً للمدير العام (الـ PM) برقم الإصدار، حجم الحزمة، والروابط النهائية.
