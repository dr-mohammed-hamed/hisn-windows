# ==============================================================================
# Hisn for Windows («حِصْن») — Friends & Family Beta Release Builder
# Produces self-contained dist\Hisn-Beta-win-x64\ with 1-click Installer & Uninstaller
# ==============================================================================
param(
    [string]$Configuration = "Release",
    [switch]$SkipPublish = $false
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RepoRoot "dist\Hisn-Beta-win-x64"
$BinDir = Join-Path $DistRoot "bin"

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "      حِصْن للويندوز — بناء حزمة النسخة التجريبية للأهل والأصدقاء        " -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

if (Test-Path $DistRoot) {
    Remove-Item -Path $DistRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $BinDir -Force | Out-Null

if (-not $SkipPublish) {
    Write-Host "[1/3] تجميع ونشر التطبيقات (win-x64 Self-Contained)..." -ForegroundColor Cyan

    $projects = @(
        "src\Hisn.Service\Hisn.Service.csproj",
        "src\Hisn.Watchdog\Hisn.Watchdog.csproj",
        "src\Hisn.UI\Hisn.UI.csproj"
    )

    foreach ($proj in $projects) {
        $projPath = Join-Path $RepoRoot $proj
        Write-Host "    - نشر $proj ($Configuration)..." -ForegroundColor White
        dotnet publish $projPath -c $Configuration -r win-x64 --self-contained true -o $BinDir --nologo -v quiet
        if ($LASTEXITCODE -ne 0) {
            throw "فشل نشر المشروع: $proj"
        }
    }

    Write-Host "    [✓] تم تجميع جميع الملفات بنجاح في: $BinDir" -ForegroundColor Green
}

Write-Host "`n[2/3] إنشاء سكربتات التثبيت وإزالة التثبيت الآمنة..." -ForegroundColor Cyan

$InstallPs1 = @'
# ==============================================================================
# Hisn for Windows — One-Click Installer (Auto-Elevates via UAC)
# ==============================================================================
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "جاري طلب صلاحيات المسؤول (UAC)..." -ForegroundColor Yellow
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    $psi.Verb = "RunAs"
    $psi.UseShellExecute = $true
    [System.Diagnostics.Process]::Start($psi) | Out-Null
    exit 0
}

Get-ChildItem -Path $PSScriptRoot -Recurse -File | Unblock-File -ErrorAction SilentlyContinue

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "              تثبيت حِصْن للويندوز (Hisn for Windows Beta)             " -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

try {
    # 1. Verify Windows 10/11 Build >= 19041
    $build = [Environment]::OSVersion.Version.Build
    if ($build -lt 19041) {
        throw "يتطلب حِصْن نظام Windows 10 (الإصدار 2004 / Build 19041) أو Windows 11."
    }

    $InstallDir = "C:\Program Files\Hisn"
    $SourceBin = Join-Path $PSScriptRoot "bin"

    if (-not (Test-Path (Join-Path $SourceBin "Hisn.Service.exe"))) {
        throw "لم يتم العثور على ملفات البرنامج في $SourceBin"
    }

    # 2. Check for existing hardened installation & stop previous services cleanly
    Write-Host "[1/5] إيقاف أي نسخ سابقة من الحصن..." -ForegroundColor White
    $existingProtection = Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue
    if ($existingProtection -and $existingProtection.Status -ne "Stopped") {
        try {
            Stop-Service -Name "HisnProtectionService" -Force -ErrorAction Stop
        } catch {
            Write-Host "`n[X] توجد نسخة محصّنة من حِصْن تعمل حالياً ولا يمكن استبدالها مباشرة." -ForegroundColor Red
            Write-Host "    يرجى تنفيذ الإزالة المصرح بها أولاً (الإعدادات -> طلب إزالة الحصن -> مهلة 48 ساعة ثم تشغيل Uninstall-Hisn.cmd)، أو التحديث عبر التحديث السحابي الموقّع مستقبلاً." -ForegroundColor Yellow
            Write-Host "[X] An active hardened Hisn installation is protected against direct overwrite." -ForegroundColor Red
            Write-Host "    Complete authorized uninstall first (Settings -> Request Uninstall -> 48h delay, then run Uninstall-Hisn.cmd) before reinstalling." -ForegroundColor Yellow
            Read-Host "اضغط Enter للإغلاق"
            exit 1
        }
    }

    if (Test-Path $InstallDir) {
        $probeFile = Join-Path $InstallDir ".write_probe"
        try {
            [System.IO.File]::WriteAllText($probeFile, "probe")
            Remove-Item -Path $probeFile -Force -ErrorAction SilentlyContinue
        } catch {
            Write-Host "`n[X] مجلد التثبيت ($InstallDir) محمي بصلاحيات النظام (Read-Only for Admins)." -ForegroundColor Red
            Write-Host "    يرجى إزالة النسخة الحالية عبر Uninstall-Hisn.cmd بعد إتمام مهلة الـ 48 ساعة ثم إعادة التثبيت." -ForegroundColor Yellow
            Write-Host "[X] Install directory ($InstallDir) is ACL-protected. Run authorized Uninstall-Hisn.cmd before reinstalling." -ForegroundColor Red
            Read-Host "اضغط Enter للإغلاق"
            exit 1
        }
    }

    foreach ($svc in @("HisnProtectionService", "HisnWatchdogService")) {
        $existing = Get-Service -Name $svc -ErrorAction SilentlyContinue
        if ($existing) {
            if ($existing.Status -ne "Stopped") {
                Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
                $stopDeadline = (Get-Date).AddSeconds(10)
                while (((Get-Service -Name $svc -ErrorAction SilentlyContinue).Status -ne "Stopped") -and (Get-Date) -lt $stopDeadline) {
                    Start-Sleep -Milliseconds 250
                }
            }
            & sc.exe delete $svc | Out-Null
            $deleteDeadline = (Get-Date).AddSeconds(5)
            while ((Get-Service -Name $svc -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deleteDeadline) {
                Start-Sleep -Milliseconds 250
            }
        }
    }

    Get-Process -Name "Hisn.UI", "Hisn.Service", "Hisn.Watchdog" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600

    # 3. Copy files to Program Files
    Write-Host "[2/5] نسخ ملفات البرنامج إلى $InstallDir..." -ForegroundColor White
    if (-not (Test-Path $InstallDir)) {
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    }
    Copy-Item -Path (Join-Path $SourceBin "*") -Destination $InstallDir -Recurse -Force
    Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall-Hisn.ps1") -Destination (Join-Path $InstallDir "Uninstall-Hisn.ps1") -Force
    Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall-Hisn.cmd") -Destination (Join-Path $InstallDir "Uninstall-Hisn.cmd") -Force

    # 4. Register Windows Services
    Write-Host "[3/5] تسجيل وتشغيل خدمات الحماية في الخلفية..." -ForegroundColor White
    $serviceExe = Join-Path $InstallDir "Hisn.Service.exe"
    $watchdogExe = Join-Path $InstallDir "Hisn.Watchdog.exe"

    & sc.exe create HisnProtectionService binPath= "`"$serviceExe`"" start= auto obj= LocalSystem DisplayName= "Hisn Protection Service" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "تعذّر تسجيل خدمة HisnProtectionService (رمز الخروج: $LASTEXITCODE)." }
    & sc.exe description HisnProtectionService "Tamper-resistant family DNS and safety enforcement service for Hisn for Windows." | Out-Null
    & sc.exe failure HisnProtectionService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

    & sc.exe create HisnWatchdogService binPath= "`"$watchdogExe`"" start= auto obj= LocalSystem DisplayName= "Hisn Watchdog Service" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "تعذّر تسجيل خدمة HisnWatchdogService (رمز الخروج: $LASTEXITCODE)." }
    & sc.exe description HisnWatchdogService "Companion health and self-recovery watchdog for Hisn Protection Service." | Out-Null
    & sc.exe failure HisnWatchdogService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

    Start-Service -Name "HisnProtectionService"
    Start-Sleep -Seconds 2
    if ((Get-Service -Name "HisnProtectionService").Status -ne "Running") {
        throw "تعذّر تشغيل خدمة HisnProtectionService."
    }
    Start-Service -Name "HisnWatchdogService"

    # 5. Startup, Shortcuts & Add/Remove Programs
    Write-Host "[4/5] تسجيل بدء التشغيل التلقائي واختصارات النظام..." -ForegroundColor White
    $uiExe = Join-Path $InstallDir "Hisn.UI.exe"
    $runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
    Set-ItemProperty -Path $runKey -Name "HisnUI" -Value "`"$uiExe`" --minimized"

    $shell = New-Object -ComObject WScript.Shell
    $startMenuShortcut = Join-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs" "Hisn for Windows.lnk"
    $desktopShortcut = Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "Hisn for Windows.lnk"

    foreach ($lnkPath in @($startMenuShortcut, $desktopShortcut)) {
        $shortcut = $shell.CreateShortcut($lnkPath)
        $shortcut.TargetPath = $uiExe
        $shortcut.WorkingDirectory = $InstallDir
        $shortcut.IconLocation = "$uiExe,0"
        $shortcut.Description = "Hisn for Windows (حِصْن)"
        $shortcut.Save()
    }

    $uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HisnForWindows"
    if (-not (Test-Path $uninstallKey)) {
        New-Item -Path $uninstallKey -Force | Out-Null
    }
    Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "Hisn for Windows (حِصْن)"
    Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value "$uiExe,0"
    Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value "1.0.0"
    Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "Hisn Team"
    Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $InstallDir
    Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Uninstall-Hisn.ps1`""
    Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -Type DWord
    Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -Type DWord

    Write-Host "[5/5] تشغيل لوحة تحكم الحصن بصلاحيات المستخدم القياسية..." -ForegroundColor White
    try {
        & runas.exe /trustlevel:0x20000 "$uiExe" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "    [!] يرجى فتح حِصْن من اختصار سطح المكتب." -ForegroundColor Yellow
        }
    } catch {
        Write-Host "    [!] يرجى فتح حِصْن من اختصار سطح المكتب." -ForegroundColor Yellow
    }

    Write-Host "`n[✓] تم تثبيت حِصْن وتفعيل الحماية بنجاح!" -ForegroundColor Green
    Write-Host "    يمكنك إزالة البرنامج بأمان في أي وقت عبر Uninstall-Hisn.cmd أو إعدادات ويندوز.`n" -ForegroundColor Gray
    Read-Host "اضغط Enter للإغلاق"
} catch {
    Write-Host "`n[خطأ أثناء التثبيت] $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "يرجى إرسال لقطة شاشة لهذه الرسالة أو مراجعة: $env:ProgramData\Hisn\logs" -ForegroundColor Yellow
    Read-Host "اضغط Enter للإغلاق"
    exit 1
}
'@

$InstallCmd = @"
@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-Hisn.ps1"
"@

$UninstallPs1 = @'
# ==============================================================================
# Hisn for Windows — Clean Uninstaller (Auto-Elevates via UAC)
# Uses Hisn.Service.exe --teardown (NEVER runs netsh advfirewall reset!)
# ==============================================================================
$ErrorActionPreference = "Continue"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "جاري طلب صلاحيات المسؤول (UAC) لإزالة الحصن..." -ForegroundColor Yellow
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    $psi.Verb = "RunAs"
    $psi.UseShellExecute = $true
    [System.Diagnostics.Process]::Start($psi) | Out-Null
    exit 0
}

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "             إزالة حِصْن للويندوز واستعادة الشبكة بأمان               " -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

$InstallDir = "C:\Program Files\Hisn"
$ServiceExe = Join-Path $InstallDir "Hisn.Service.exe"
if (-not (Test-Path $ServiceExe)) {
    $localCandidate = Join-Path $PSScriptRoot "bin\Hisn.Service.exe"
    if (Test-Path $localCandidate) {
        $ServiceExe = $localCandidate
    }
}

# 1. Verify 48-hour uninstall authorization & unlock Service/SafeBoot/InstallDir ACLs via running LocalSystem service
Write-Host "[1/6] التحقق من مهلة الـ 48 ساعة وفك أقفال الخدمات..." -ForegroundColor White
if (Test-Path $ServiceExe) {
    & $ServiceExe --prepare-uninstall
    $prepareExit = $LASTEXITCODE
    if ($prepareExit -ne 0) {
        Write-Host "`n[X] تعذرت الإزالة: يتطلب حِصْن فترة انتظار إلزامية مدتها 48 ساعة قبل الإزالة." -ForegroundColor Red
        Write-Host "    افتح تطبيق حِصْن -> الإعدادات -> طلب إزالة الحصن (مهلة 48 ساعة)، ثم انتظر انتهاء المهلة." -ForegroundColor Yellow
        Write-Host "[X] Uninstall blocked: Hisn requires a mandatory 48-hour uninstall wait." -ForegroundColor Red
        Write-Host "    Open Hisn -> Settings -> Request Uninstall (48h Delay), then wait for the countdown to finish." -ForegroundColor Yellow
        Read-Host "اضغط Enter للإغلاق"
        exit $prepareExit
    }
    Write-Host "    [✓] تم التحقق وفك أقفال الخدمات بنجاح." -ForegroundColor Green
} else {
    Write-Host "    [!] لم يتم العثور على Hisn.Service.exe لتشغيل --prepare-uninstall." -ForegroundColor Yellow
}

# 2. Stop & delete Protection Service FIRST, then Watchdog (prevents WatchdogPeerMonitorService from restarting Watchdog during uninstall)
Write-Host "[2/6] إيقاف وحذف خدمات الحصن..." -ForegroundColor White
foreach ($svc in @("HisnProtectionService", "HisnWatchdogService")) {
    $s = Get-Service -Name $svc -ErrorAction SilentlyContinue
    if ($s) {
        if ($s.Status -ne "Stopped") {
            Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
            $stopDeadline = (Get-Date).AddSeconds(10)
            while (((Get-Service -Name $svc -ErrorAction SilentlyContinue).Status -ne "Stopped") -and (Get-Date) -lt $stopDeadline) {
                Start-Sleep -Milliseconds 250
            }
        }
        & sc.exe delete $svc | Out-Null
        Start-Sleep -Milliseconds 500
    }
}

# 3. Terminate UI and any lingering background processes
Write-Host "[3/6] إغلاق واجهة الحصن..." -ForegroundColor White
Get-Process -Name "Hisn.UI", "Hisn.Watchdog", "Hisn.Service" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# 4. Execute full WFP/DNS/Browser teardown now that ProtectionSelfHealService is stopped
Write-Host "[4/6] إزالة فلاتر WFP واستعادة إعدادات الشبكة والمتصفح..." -ForegroundColor White
if (Test-Path $ServiceExe) {
    & $ServiceExe --teardown
    $teardownExit = $LASTEXITCODE
    if ($teardownExit -ne 0) {
        Write-Host "`n[X] تعذر إكمال تنظيف الشبكة عبر --teardown (رمز الخروج: $teardownExit)." -ForegroundColor Red
        Read-Host "اضغط Enter للإغلاق"
        exit $teardownExit
    }
    Write-Host "    [✓] تم تنظيف كافة قواعد الحصن واستعادة الشبكة بنجاح." -ForegroundColor Green
}

# 5. Remove Startup, Uninstall registry & Shortcuts
Write-Host "[5/6] إزالة مفاتيح التسجيل والاختصارات..." -ForegroundColor White
Remove-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "HisnUI" -ErrorAction SilentlyContinue
Remove-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HisnForWindows" -Recurse -Force -ErrorAction SilentlyContinue

$startMenuShortcut = Join-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs" "Hisn for Windows.lnk"
$desktopShortcut = Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "Hisn for Windows.lnk"
Remove-Item -Path $startMenuShortcut, $desktopShortcut -Force -ErrorAction SilentlyContinue

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $InstallDir) {
        Start-Process -FilePath "cmd.exe" -ArgumentList "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q `"$InstallDir`"" -WindowStyle Hidden
    }
}

$ProgramDataHisn = Join-Path $env:ProgramData "Hisn"
if (Test-Path $ProgramDataHisn) {
    Remove-Item -Path $ProgramDataHisn -Recurse -Force -ErrorAction SilentlyContinue
}

# 6. Verify Internet DNS resolution
Write-Host "[6/6] التحقق من عودة اتصال الإنترنت و DNS بشكل سليم..." -ForegroundColor White
try {
    $dnsCheck = Resolve-DnsName -Name "example.com" -QuickTimeout -ErrorAction Stop
    Write-Host "`n[✓] تم إزالة الحصن واستعادة النظام والشبكة بنسبة 100% بنجاح!" -ForegroundColor Green
} catch {
    Write-Host "`n[!] تم إزالة الحصن، يرجى التحقق من اتصال الإنترنت." -ForegroundColor Yellow
}
Read-Host "اضغط Enter للإغلاق"
'@

$UninstallCmd = @"
@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-Hisn.ps1"
"@

$ReadmeTxt = @"
====================================================================
حِصْن للويندوز — النسخة التجريبية (Hisn for Windows Phase 2 Beta)
====================================================================

1. التثبيت بنقرة واحدة:
   - انقر نقراً مزدوجاً على الملف: Install-Hisn.cmd
   - وافق على نافذة الصلاحيات (UAC)، وسيتم تثبيت الخدمات وفتح لوحة التحكم تلقائياً.

2. تجربة المزايا:
   - الحماية الفورية عبر محلل DNS المحلي (127.0.0.1:53) مع DoH المشفر.
   - من صفحة "الفلترة والدروع": يمكنك تغيير مزود DNS، إضافة مواقع محجوبة أو مستثناة، وتفعيل حارس العمليات.
   - من صفحة "الإعدادات": يمكنك ضبط رمز PIN للوصي أو مهلة انتظار (Cooldown)، أو إيقاف الحماية مؤقتاً بأمان.

3. تصدير ملف الأعطال للدعم الفني:
   - افتح "الإعدادات" ثم اضغط "تصدير تقرير الأعطال (ZIP)".
   - سيتم حفظ ملف ZIP على سطح المكتب (بدون أي سجل تصفح) لإرساله عبر واتساب أو تيليجرام.

4. الإزالة النظيفة واستعادة الجهاز بالكامل:
   - انقر نقراً مزدوجاً على Uninstall-Hisn.cmd (أو من الإعدادات -> التطبيقات في ويندوز).
   - يقوم المزيل بإيقاف الخدمات وتشغيل Hisn.Service.exe --teardown لإعادة DNS والمتصفحات و WFP إلى حالتها الأصلية دون مساس بإعدادات جدار الحماية الخاص بك.

5. ملاحظات هامة أثناء التجربة:
   - تحذير Windows SmartScreen: عند ظهور شاشة "Windows protected your PC" (لأن النسخة التجريبية غير موقّعة رقمياً بعد)، اضغط More info ثم Run anyway.
   - واي فاي الفنادق والمقاهي (Captive Portals): إذا لم تظهر صفحة تسجيل الدخول للواي فاي العام، استخدم "الإيقاف المؤقت الآمن" من الإعدادات لمدة دقائق ثم أعد تفعيل الحماية.
"@

[System.IO.File]::WriteAllText((Join-Path $DistRoot "Install-Hisn.ps1"), $InstallPs1, [System.Text.UTF8Encoding]::new($true))
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Install-Hisn.cmd"), $InstallCmd, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Uninstall-Hisn.ps1"), $UninstallPs1, [System.Text.UTF8Encoding]::new($true))
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Uninstall-Hisn.cmd"), $UninstallCmd, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $DistRoot "README-FRIENDS.txt"), $ReadmeTxt, [System.Text.UTF8Encoding]::new($true))

Write-Host "    [✓] تم إنشاء الحزمة الجاهزة في: $DistRoot" -ForegroundColor Green
Write-Host "`n[3/3] اكتمل البناء بنجاح!" -ForegroundColor Green
