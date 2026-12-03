---
name: windows-release-publisher
description: >
  Autonomous end-to-end production Windows release publisher for Hisn Windows (.NET 10 LTS): increments version numbers,
  compiles self-contained 64-bit production binaries via dotnet publish, signs with the official Authenticode certificate via signtool,
  computes SHA-256 checksums, generates OTA version.json metadata, and deploys updates to Cloudflare R2.
  Triggers when the user asks to build or publish a new Windows release, bump version, upload an update to R2, or invokes
  /publish, /release, "بناء ورفع نسخة ويندوز جديدة", "إصدار ويندوز جديد", "انشر التطبيق", "تحديث R2".
---

# 🚀 Hisn Windows Autonomous Release & Distribution Publisher

> **Core Purpose**: Completely automates the production release lifecycle for Hisn Windows: increments version numbers, compiles ultra-compact, self-contained single-file 64-bit executables, signs with the official Authenticode certificate via `signtool.exe`, deploys and updates releases on Cloudflare R2, generates OTA metadata, and validates the public download link for silent client updates.

---

## 🧭 The Autonomous Release Workflow

```mermaid
flowchart TD
    Trigger(["User: 'انشر نسخة جديدة' / /publish"]) --> S1["1. فحص الإصدار الحالي وتحديثه (Version Bump)"]
    S1 --> S2["2. بناء حزم الإنتاج الذاتية عبر dotnet publish"]
    S2 --> S3["3. التوقيع الرقمي الرسمي بشهادة Authenticode (signtool)"]
    S3 --> S4["4. حساب بصمة SHA-256 وتحديث بيانات OTA (version.json)"]
    S4 --> S5["5. رفع واستبدال النسخة في Cloudflare R2"]
    S5 --> S6["6. التحقق واختبار رابط التنزيل HTTP 200 وصحة التوقيع"]
    S6 --> Done(["7. تقديم التقرير التنفيذي النهائي للـ PM"])
```

---

## 📋 Operational Instructions for the Agent

When this skill is activated, execute the following stages autonomously:

### المرحلة 1: تحديد بيانات الإصدار (Version Bump)
1. اقرأ ملف [`Directory.Build.props`](file:///d:/b/hisn_pc/Directory.Build.props) أو ملفات الحل لاستخراج رقم الإصدار الحالي (`<Version>` و `<AssemblyVersion>`).
2. إذا حدد المستخدم رقماً واسماً للإصدار في طلبه (مثلاً: "إصدار 1.0.1"), اعتمد ذلك مباشرة.
3. إذا لم يحدد، قم بزيادة رقم التصحيح (`Patch`) تلقائياً بمقدار `+1` (مثلاً من `1.0.0` إلى `1.0.1`).
4. حدّث القيم في `Directory.Build.props`.

---

### المرحلة 2: بناء حزم الإنتاج المدمجة (Compile Release Binaries)
1. شغّل أمر البناء والنشر الرسمي في موجه الأوامر:
   ```powershell
   dotnet publish Hisn.sln --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
   ```
2. تأكد من خروج الملفات التنفيذية بنجاح في مجلد `publish\win-x64`:
   - `Hisn.Service.exe` (خدمة النظام Session 0)
   - `Hisn.UI.exe` (واجهة المستخدم WPF)
   - `Hisn.Watchdog.exe` (خدمة المراقبة التبادلية)

---

### المرحلة 3: التوقيع الرقمي بنظام Authenticode (Official Digital Signing)
1. تحقق من مسار أداة التوقيع الرسمية `signtool.exe` وشهادة الإنتاج المعتمدة.
2. شغّل أمر التوقيع لجميع الملفات التنفيذية والمكتبات:
   ```powershell
   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f "certs/hisn_release.pfx" /p $env:RELEASE_CERT_PASSWORD publish/win-x64/*.exe
   ```
3. تحقق من سلامة التوقيع عبر:
   ```powershell
   signtool verify /pa /v publish/win-x64/Hisn.Service.exe
   ```

---

### المرحلة 4: حساب البصمات وتحديث بيانات التحديث الهوائي (OTA Metadata)
1. احسب بصمة SHA-256 للملفات الناتجة وحجمها بالبايت:
   ```powershell
   Get-FileHash publish/win-x64/HisnSetup.exe -Algorithm SHA256
   ```
2. حدّث ملف `version.json` بالبيانات الجديدة:
   ```json
   {
     "version": "<NEW_VERSION>",
     "targetPlatform": "win-x64",
     "installerFileName": "HisnSetup.exe",
     "downloadUrl": "https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows/HisnSetup.exe",
     "fileSizeBytes": "<EXACT_BYTES>",
     "sha256": "<SHA256_HASH>",
     "releaseNotes": "<USER_OR_SUMMARY_NOTES>",
     "releaseDate": "<CURRENT_DATE_YYYY-MM-DD>"
   }
   ```

---

### المرحلة 5: الرفع والاستبدال على Cloudflare R2
1. شغّل سكريبت أو أمر الرفع إلى باكت التوزيع المخصص (عبر `rclone` أو `wrangler` أو AWS S3 CLI المتوافق مع R2).
2. تأكد من رفع الملفات واستبدال القديم في باكت `hisn-releases/windows`.

---

### المرحلة 6: التحقق وضمان سلامة رابط التحميل
1. قم بعمل فحص `HEAD` للرابط العام للتأكد من استجابته بـ `HTTP 200`:
   ```powershell
   Invoke-WebRequest -Uri "https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows/version.json" -Method Head
   ```
2. قدّم تقريراً تنفيذياً كاملاً للمدير العام (الـ PM) برقم الإصدار وحجم الملفات وروابط التنزيل.
