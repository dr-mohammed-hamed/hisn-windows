# ==============================================================================
# Hisn for Windows («حِصْن») — Run & Update Sandbox Engine
# Builds latest code and either launches or hot-updates Windows Sandbox
# ==============================================================================
param (
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = Split-Path -Parent $PSScriptRoot
$SandboxBin = Join-Path $RepoRoot "sandbox\bin"
$SandboxLogs = Join-Path $RepoRoot "sandbox\logs"
$DistRoot = Join-Path $RepoRoot "dist\Hisn-Beta-win-x64"
$DistBin = Join-Path $DistRoot "bin"
$BuildReleaseScript = Join-Path $PSScriptRoot "Build-FriendRelease.ps1"
$WsbTemplateFile = Join-Path $RepoRoot "HisnSandbox.wsb"
$WsbGeneratedFile = Join-Path $RepoRoot "sandbox\HisnSandbox.generated.wsb"
$SandboxExe = "C:\Windows\System32\WindowsSandbox.exe"

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "       حِصْن للويندوز — سكربت التشغيل والتحديث الذكي للساندبوكس           " -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

# 1. Check Sandbox Availability
if (-not (Test-Path $SandboxExe)) {
    Write-Host "[!] تنبيه: ميزة Windows Sandbox غير مثبتة أو غير مفعلة على هذا الجهاز!" -ForegroundColor Yellow
    Write-Host "    للتفعيل: افتح PowerShell كمسؤول ونفذ:" -ForegroundColor White
    Write-Host "    Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All`n" -ForegroundColor DarkCyan
}

# 2. Check if Sandbox is already running
$isSandboxRunning = $false
$runningProcess = Get-Process -Name "WindowsSandbox" -ErrorAction SilentlyContinue
if ($runningProcess) {
    $isSandboxRunning = $true
    Write-Host "[1/3] رصد بيئة Windows Sandbox: 🟢 البيئة مفتوحة وتعمل حالياً (PID: $($runningProcess.Id))." -ForegroundColor Green
} else {
    Write-Host "[1/3] رصد بيئة Windows Sandbox: ⚪ البيئة غير مشغلة حالياً، سيتم إطلاقها بعد تجميع الكود." -ForegroundColor Cyan
}

# 3. Build & Publish Projects to Dist Package & Sync to Sandbox Staging Directory
Write-Host "`n[2/3] تجميع ونشر حزمة التثبيت (dist\Hisn-Beta-win-x64) ومزامنتها للساندبوكس..." -ForegroundColor Cyan

if (-not (Test-Path $SandboxBin)) { New-Item -ItemType Directory -Path $SandboxBin -Force | Out-Null }
if (-not (Test-Path $SandboxLogs)) { New-Item -ItemType Directory -Path $SandboxLogs -Force | Out-Null }

try {
    & $BuildReleaseScript -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "فشل بناء حزمة التثبيت عبر Build-FriendRelease.ps1" }

    if (-not (Test-Path (Join-Path $DistBin "Hisn.Service.exe"))) {
        throw "لم يتم العثور على الملفات المجمعة في: $DistBin"
    }

    Write-Host "    - نسخ الملفات المجمعة إلى مجلد مشاركة الساندبوكس: $SandboxBin" -ForegroundColor White
    Copy-Item -Path (Join-Path $DistBin "*") -Destination $SandboxBin -Recurse -Force

    Write-Host "    [✓] تم تجهيز حزمة التثبيت في: $DistRoot" -ForegroundColor Green
    Write-Host "    [✓] تم تحديث مجلد مشاركة الساندبوكس: $SandboxBin" -ForegroundColor Green
} catch {
    Write-Host "`n[!] فشل في تجميع أحدث كود: $_" -ForegroundColor Red
    exit 1
}

# 4. Action: Hot-Update vs Launch
Write-Host "`n[3/3] تطبيق التحديثات على بيئة الساندبوكس..." -ForegroundColor Cyan

if ($isSandboxRunning) {
    Write-Host "    [✓] تم تحديث ملفات C:\Hisn\bin داخل بيئة الساندبوكس المفتوحة بنجاح!" -ForegroundColor Green
    Write-Host "    💡 ملاحظة: إذا كانت الخدمة تعمل داخل الساندبوكس، يمكنك إعادة تشغيلها من لوحة التحكم (الخيار 1) لاختبار الكود الجديد." -ForegroundColor Yellow
    [PSCustomObject]@{
        Status = "HOT_UPDATED"
        Message = "تم تحديث ملفات البيئة المعزولة المفتوحة بنجاح"
    } | Out-Null
} else {
    if (Test-Path $SandboxExe) {
        if (-not (Test-Path $WsbTemplateFile)) {
            throw "لم يتم العثور على قالب الساندبوكس: $WsbTemplateFile"
        }
        $wsbContent = (Get-Content -Path $WsbTemplateFile -Raw -Encoding UTF8).Replace("{{REPO_ROOT}}", $RepoRoot)
        [System.IO.File]::WriteAllText($WsbGeneratedFile, $wsbContent, [System.Text.UTF8Encoding]::new($false))
        Write-Host "    - جاري تشغيل بيئة Windows Sandbox المعزولة عبر: $WsbGeneratedFile" -ForegroundColor White
        $launchResult = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
            CommandLine = "`"$SandboxExe`" `"$WsbGeneratedFile`""
        }
        if ($launchResult.ReturnValue -ne 0) {
            Start-Process -FilePath $SandboxExe -ArgumentList $WsbGeneratedFile
        }
        Write-Host "    [✓] تم إطلاق نافذة Windows Sandbox بنجاح!" -ForegroundColor Green
        Write-Host "    ستفتح لك النافذة المعزولة وبداخلها لوحة التحكم التفاعلية لاختبار الحصن بأمان تام." -ForegroundColor Gray
    } else {
        Write-Host "    [i] تم تجهيز الملفات في sandbox\bin، ويمكن إطلاق الساندبوكس يدوياً بمجرد تفعيله." -ForegroundColor Yellow
    }
    [PSCustomObject]@{
        Status = "LAUNCHED"
        Message = "تم تجميع الكود وإطلاق بيئة الساندبوكس المعزولة بنجاح"
    } | Out-Null
}

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "                          اكتملت العملية بنجاح                         " -ForegroundColor Green
Write-Host "======================================================================`n" -ForegroundColor Cyan
