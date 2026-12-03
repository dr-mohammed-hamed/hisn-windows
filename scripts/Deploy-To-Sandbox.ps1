# ==============================================================================
# Hisn for Windows («حِصْن») — Host Deployment & Sandbox Launcher
# Builds projects self-contained, stages binaries, and boots Windows Sandbox
# ==============================================================================
param (
    [switch]$SkipBuild = $false,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = Split-Path -Parent $PSScriptRoot
$SandboxBin = Join-Path $RepoRoot "sandbox\bin"
$SandboxLogs = Join-Path $RepoRoot "sandbox\logs"
$WsbFile = Join-Path $RepoRoot "HisnSandbox.wsb"

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "       حِصْن للويندوز — سكربت البناء والإطلاق لبيئة Windows Sandbox        " -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

# 1. Check Windows Sandbox Feature & Virtualization
Write-Host "[1/4] فحص جاهزية النظام وميزة Windows Sandbox..." -ForegroundColor Cyan
$SandboxExe = "C:\Windows\System32\WindowsSandbox.exe"

if (-not (Test-Path $SandboxExe)) {
    Write-Host "`n[!] تنبيه هام: ميزة Windows Sandbox غير مفعّلة على جهازك حالياً!" -ForegroundColor Yellow
    Write-Host "    لتشغيل الساندبوكس، يرجى التأكد من الخطوتين التاليتين:" -ForegroundColor White
    Write-Host "    1. تفعيل تقنية Intel Virtualization في الـ BIOS (F1 عند الإقلاع في أجهزة Lenovo)." -ForegroundColor Gray
    Write-Host "    2. تشغيل الأمر التالي كمسؤول (Run as Administrator) ثم إعادة التشغيل:" -ForegroundColor Gray
    Write-Host "       Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All`n" -ForegroundColor DarkCyan
    
    $proceed = Read-Host "هل تريد الاستمرار في بناء وتجهيز الملفات على أي حال؟ (Y/N)"
    if ($proceed -ne 'Y' -and $proceed -ne 'y') {
        Write-Host "تم الإلغاء بناءً على طلبك." -ForegroundColor Yellow
        exit 0
    }
} else {
    Write-Host "    [✓] ميزة Windows Sandbox متوفرة ومفعّلة على النظام." -ForegroundColor Green
}

# 2. Build & Publish Projects to Staging Directory
if (-not $SkipBuild) {
    Write-Host "`n[2/4] تجميع ونشر مشاريع الحصن (Self-Contained win-x64)..." -ForegroundColor Cyan
    
    # Ensure staging directories exist
    if (-not (Test-Path $SandboxBin)) { New-Item -ItemType Directory -Path $SandboxBin -Force | Out-Null }
    if (-not (Test-Path $SandboxLogs)) { New-Item -ItemType Directory -Path $SandboxLogs -Force | Out-Null }

    # Publish Service
    Write-Host "    - تجميع خدمة الحصن Hisn.Service ($Configuration)..." -ForegroundColor White
    dotnet publish (Join-Path $RepoRoot "src\Hisn.Service\Hisn.Service.csproj") `
        -c $Configuration -r win-x64 --self-contained true -o $SandboxBin --nologo -v quiet

    if ($LASTEXITCODE -ne 0) {
        throw "فشل تجميع Hisn.Service! يرجى مراجعة رسائل الخطأ أعلاه."
    }

    # Publish UI
    Write-Host "    - تجميع واجهة المستخدم Hisn.UI ($Configuration)..." -ForegroundColor White
    dotnet publish (Join-Path $RepoRoot "src\Hisn.UI\Hisn.UI.csproj") `
        -c $Configuration -r win-x64 --self-contained true -o $SandboxBin --nologo -v quiet

    if ($LASTEXITCODE -ne 0) {
        throw "فشل تجميع Hisn.UI! يرجى مراجعة رسائل الخطأ أعلاه."
    }

    # Publish Watchdog
    Write-Host "    - تجميع خدمة المراقبة Hisn.Watchdog ($Configuration)..." -ForegroundColor White
    dotnet publish (Join-Path $RepoRoot "src\Hisn.Watchdog\Hisn.Watchdog.csproj") `
        -c $Configuration -r win-x64 --self-contained true -o $SandboxBin --nologo -v quiet

    if ($LASTEXITCODE -ne 0) {
        throw "فشل تجميع Hisn.Watchdog! يرجى مراجعة رسائل الخطأ أعلاه."
    }

    Write-Host "    [✓] تم النشر والتجهيز بنجاح في: $SandboxBin" -ForegroundColor Green
} else {
    Write-Host "`n[2/4] تم تخطي مرحلة البناء (-SkipBuild)." -ForegroundColor Yellow
}

# 3. Clean up old transient logs
Write-Host "`n[3/4] تهيئة مجلد السجلات المشترك..." -ForegroundColor Cyan
if (Test-Path $SandboxLogs) {
    Write-Host "    [✓] مجلد السجلات جاهز: $SandboxLogs" -ForegroundColor Green
}

# 4. Launch Windows Sandbox
Write-Host "`n[4/4] إطلاق بيئة Windows Sandbox المعزولة..." -ForegroundColor Cyan
if (Test-Path $SandboxExe) {
    Write-Host "    - جاري فتح ملف الإعدادات: $WsbFile" -ForegroundColor White
    Start-Process -FilePath $WsbFile
    Write-Host "`n[✓] تم إطلاق Windows Sandbox بنجاح!" -ForegroundColor Green
    Write-Host "    ستفتح لك نافذة الساندبوكس وداخلها لوحة تحكم تفاعلية لإدارة واختبار الحصن." -ForegroundColor Gray
} else {
    Write-Host "`n[i] تم تجهيز كافة الملفات بنجاح في مجلد sandbox\bin!" -ForegroundColor Green
    Write-Host "    بمجرد تفعيل الـ BIOS وميزة Sandbox وإعادة التشغيل، يمكنك تشغيل هذا السكربت مجدداً أو النقر المزدوج على ملف HisnSandbox.wsb لفتح البيئة مباشرة." -ForegroundColor Yellow
}

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "                          اكتمل التجهيز بنجاح                          " -ForegroundColor Green
Write-Host "======================================================================`n" -ForegroundColor Cyan
