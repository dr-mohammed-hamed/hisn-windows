# ==============================================================================
# Hisn for Windows («حِصْن») — Sandbox Developer Interactive Console
# Full Control Panel for Testing Hisn.Service, Hisn.UI, WFP & DNS Locks
# ==============================================================================
$ErrorActionPreference = "Continue"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Show-Header {
    Clear-Host
    Write-Host "======================================================================" -ForegroundColor Cyan
    Write-Host "              حِصْن للويندوز — لوحة تحكم بيئة الاختبار المعزولة         " -ForegroundColor Yellow
    Write-Host "               HISN WINDOWS DEVELOPER SANDBOX CONSOLE                 " -ForegroundColor Green
    Write-Host "======================================================================" -ForegroundColor Cyan
    
    # Quick Health Bar
    $svc = Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue
    $svcStatus = if ($svc -and $svc.Status -eq "Running") { "🟢 تعمل (Running)" } elseif ($svc) { "🟡 متوقفة ($($svc.Status))" } else { "⚪ غير مثبتة (Not Installed)" }
    $wdSvc = Get-Service -Name "HisnWatchdogService" -ErrorAction SilentlyContinue
    $wdStatus = if ($wdSvc -and $wdSvc.Status -eq "Running") { "🟢 تعمل (Running)" } elseif ($wdSvc) { "🟡 متوقفة ($($wdSvc.Status))" } else { "⚪ غير مثبتة (Not Installed)" }
    $pipeStatus = if (Test-Path "\\.\pipe\Hisn_Service_Ipc_Endpoint") { "🟢 نشطة (Active)" } else { "⚪ غير متاحة" }

    $installedExe = "C:\Program Files\Hisn\Hisn.Service.exe"
    $fallbackExe = "C:\Hisn\bin\Hisn.Service.exe"
    $versionSource = if (Test-Path $installedExe) { $installedExe } elseif (Test-Path $fallbackExe) { $fallbackExe } else { $null }
    $installedVersion = if ($versionSource) {
        $rawVer = (Get-Item $versionSource).VersionInfo.ProductVersion
        if (-not [string]::IsNullOrWhiteSpace($rawVer)) { "v" + ($rawVer -split '\+')[0] } else { "غير معروف" }
    } else {
        "غير مثبت"
    }
    $installMode = if (Test-Path $installedExe) { "Program Files (قابل للتحديث)" } elseif (Test-Path $fallbackExe) { "C:\Hisn\bin (للقراءة فقط)" } else { "غير متاح" }

    Write-Host " [الإصدار المثبت]: $installedVersion ($installMode)" -ForegroundColor Cyan
    Write-Host " [Service]: $svcStatus | [Watchdog]: $wdStatus" -ForegroundColor Gray
    Write-Host " [قناة IPC Pipe]: $pipeStatus" -ForegroundColor Gray
    Write-Host "----------------------------------------------------------------------" -ForegroundColor DarkGray
}

function Install-And-Start-Service {
    Write-Host "`n[+] جاري تثبيت وتشغيل خدمات HisnProtectionService و HisnWatchdogService بحساب LocalSystem..." -ForegroundColor Cyan
    $SourceDir = "C:\Hisn\bin"
    $InstallDir = "C:\Program Files\Hisn"
    $srcService = Join-Path $SourceDir "Hisn.Service.exe"
    $srcWatchdog = Join-Path $SourceDir "Hisn.Watchdog.exe"
    
    if (-not (Test-Path $srcService)) {
        Write-Host "[!] خطأ: الملف $srcService غير موجود!" -ForegroundColor Red
        return
    }
    if (-not (Test-Path $srcWatchdog)) {
        Write-Host "[!] خطأ: الملف $srcWatchdog غير موجود!" -ForegroundColor Red
        return
    }

    # Stop and delete if existing (Watchdog first so it doesn't restart ProtectionService)
    if (Get-Service -Name "HisnWatchdogService" -ErrorAction SilentlyContinue) {
        Write-Host "    - إيقاف النسخة السابقة من HisnWatchdogService..." -ForegroundColor White
        Stop-Service -Name "HisnWatchdogService" -Force -ErrorAction SilentlyContinue
        & sc.exe delete HisnWatchdogService | Out-Null
        Start-Sleep -Seconds 1
    }
    if (Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue) {
        Write-Host "    - إيقاف النسخة السابقة من HisnProtectionService..." -ForegroundColor White
        Stop-Service -Name "HisnProtectionService" -Force -ErrorAction SilentlyContinue
        & sc.exe delete HisnProtectionService | Out-Null
        Start-Sleep -Seconds 1
    }

    # Terminate any running Hisn.UI process so all files in $InstallDir can be overwritten cleanly
    $uiProcs = Get-Process -Name "Hisn.UI" -ErrorAction SilentlyContinue
    if ($uiProcs) {
        Write-Host "    - إغلاق واجهة Hisn.UI قيد التشغيل..." -ForegroundColor White
        $uiProcs | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }

    # Copy binaries from read-only C:\Hisn\bin to writable C:\Program Files\Hisn
    Write-Host "    - نسخ الملفات إلى المجلد القابل للكتابة ($InstallDir)..." -ForegroundColor White
    if (-not (Test-Path $InstallDir)) {
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    }
    Copy-Item -Path (Join-Path $SourceDir "*") -Destination $InstallDir -Recurse -Force

    $binPath = Join-Path $InstallDir "Hisn.Service.exe"
    $watchdogBinPath = Join-Path $InstallDir "Hisn.Watchdog.exe"

    # Create Protection Service
    Write-Host "    - إنشاء HisnProtectionService عبر Service Control Manager..." -ForegroundColor White
    $createResult = & sc.exe create HisnProtectionService binPath= "`"$binPath`"" start= auto obj= "LocalSystem" DisplayName= "Hisn Protection Service"
    Write-Host "    $createResult" -ForegroundColor Gray

    # Set failure recovery actions (restart service on failure)
    & sc.exe failure HisnProtectionService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

    # Create Watchdog Service
    Write-Host "    - إنشاء HisnWatchdogService عبر Service Control Manager..." -ForegroundColor White
    $createWdResult = & sc.exe create HisnWatchdogService binPath= "`"$watchdogBinPath`"" start= auto obj= "LocalSystem" DisplayName= "Hisn Watchdog Service"
    Write-Host "    $createWdResult" -ForegroundColor Gray

    # Set failure recovery actions for Watchdog
    & sc.exe failure HisnWatchdogService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

    # Start Protection Service then Watchdog Service
    Write-Host "    - بدء تشغيل HisnProtectionService..." -ForegroundColor White
    $startResult = & sc.exe start HisnProtectionService
    Write-Host "    $startResult" -ForegroundColor Gray

    Write-Host "    - بدء تشغيل HisnWatchdogService..." -ForegroundColor White
    $startWdResult = & sc.exe start HisnWatchdogService
    Write-Host "    $startWdResult" -ForegroundColor Gray

    Start-Sleep -Seconds 2
    $svc = Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue
    $wdSvc = Get-Service -Name "HisnWatchdogService" -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -eq "Running" -and $wdSvc -and $wdSvc.Status -eq "Running") {
        Write-Host "`n[✓] تم تشغيل HisnProtectionService و HisnWatchdogService بنجاح بحساب LocalSystem!" -ForegroundColor Green
    } else {
        Write-Host "`n[!] فشل بدء إحدى الخدمات تلقائياً. يرجى مراجعة سجلات الأحداث أو مجلد C:\Hisn\logs" -ForegroundColor Red
    }
}

function Stop-And-Uninstall-Service {
    Write-Host "`n[-] جاري إيقاف وحذف خدمات الحصن (Watchdog أولاً ثم Protection)..." -ForegroundColor Yellow
    if (Get-Service -Name "HisnWatchdogService" -ErrorAction SilentlyContinue) {
        Stop-Service -Name "HisnWatchdogService" -Force -ErrorAction SilentlyContinue
        $delWd = & sc.exe delete HisnWatchdogService
        Write-Host "    HisnWatchdogService: $delWd" -ForegroundColor Gray
    } else {
        Write-Host "[i] خدمة HisnWatchdogService غير مثبتة بالفعل." -ForegroundColor Gray
    }

    if (Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue) {
        Stop-Service -Name "HisnProtectionService" -Force -ErrorAction SilentlyContinue
        $del = & sc.exe delete HisnProtectionService
        Write-Host "    HisnProtectionService: $del" -ForegroundColor Gray
        Write-Host "[✓] تم حذف الخدمات بنجاح." -ForegroundColor Green
    } else {
        Write-Host "[i] خدمة HisnProtectionService غير مثبتة بالفعل." -ForegroundColor Gray
    }
}

function Launch-Hisn-UI {
    Write-Host "`n[+] جاري تشغيل الواجهة الرسومية (Hisn.UI)..." -ForegroundColor Cyan
    $installedUiPath = "C:\Program Files\Hisn\Hisn.UI.exe"
    $fallbackUiPath = "C:\Hisn\bin\Hisn.UI.exe"
    $uiPath = if (Test-Path $installedUiPath) { $installedUiPath } else { $fallbackUiPath }
    if (Test-Path $uiPath) {
        Start-Process $uiPath
        Write-Host "[✓] تم إطلاق الواجهة الرسومية بنجاح من: $uiPath" -ForegroundColor Green
    } else {
        Write-Host "[!] تعذر العثور على Hisn.UI.exe في $installedUiPath أو $fallbackUiPath" -ForegroundColor Red
    }
}

function View-Recent-Logs {
    Write-Host "`n[+] استعراض السجلات الحديثة..." -ForegroundColor Cyan
    $logFiles = Get-ChildItem -Path "C:\Hisn\logs" -Filter *.log,*.txt -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending
    if ($logFiles.Count -eq 0) {
        Write-Host "    لا توجد ملفات سجلات حالياً في C:\Hisn\logs" -ForegroundColor Gray
    } else {
        Write-Host "    أحدث ملف: $($logFiles[0].FullName)`n" -ForegroundColor White
        Get-Content $logFiles[0].FullName -Tail 20 | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkCyan }
    }
}

# Main Interactive Loop
do {
    Show-Header
    Write-Host " [1] تثبيت وبدء الخدمة (Install & Start Hisn.Service)" -ForegroundColor White
    Write-Host " [2] إيقاف وحذف الخدمة (Stop & Remove Hisn.Service)" -ForegroundColor White
    Write-Host " [3] تشغيل واجهة المستخدم (Launch Hisn.UI)" -ForegroundColor White
    Write-Host " [4] فحص دروع الحماية والـ DNS (Run Protection Audit)" -ForegroundColor Yellow
    Write-Host " [5] استرجاع طوارئ للشبكة (Emergency Teardown)" -ForegroundColor Red
    Write-Host " [6] عرض أحدث السجلات (View Recent Logs)" -ForegroundColor White
    Write-Host " [7] تنظيف وتحديث الشاشة (Refresh Console)" -ForegroundColor DarkGray
    Write-Host " [0] خروج (Exit)" -ForegroundColor Gray
    Write-Host "----------------------------------------------------------------------" -ForegroundColor DarkGray
    
    $choice = Read-Host "اختر رقم العملية المطلوبة (0 - 7)"

    switch ($choice) {
        "1" { Install-And-Start-Service; Read-Host "`nاضغط Enter للعودة للقائمة..." }
        "2" { Stop-And-Uninstall-Service; Read-Host "`nاضغط Enter للعودة للقائمة..." }
        "3" { Launch-Hisn-UI; Start-Sleep -Seconds 2 }
        "4" { & "C:\Hisn\scripts\Verify-Protection.ps1"; Read-Host "`nاضغط Enter للعودة للقائمة..." }
        "5" { & "C:\Hisn\scripts\Emergency-Teardown.ps1"; Read-Host "`nاضغط Enter للعودة للقائمة..." }
        "6" { View-Recent-Logs; Read-Host "`nاضغط Enter للعودة للقائمة..." }
        "7" { continue }
        "0" { Write-Host "`nإغلاق وحدة التحكم... في أمان الله.`n" -ForegroundColor Green; break }
        default { Write-Host "`n[!] خيار غير صحيح، يرجى إدخال رقم بين 0 و 7" -ForegroundColor Red; Start-Sleep -Seconds 1 }
    }
} while ($choice -ne "0")
