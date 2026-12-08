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

$BuildPropsPath = Join-Path $RepoRoot "Directory.Build.props"
if (-not (Test-Path $BuildPropsPath)) {
    throw "Directory.Build.props not found at: $BuildPropsPath"
}
[xml]$buildProps = Get-Content -Path $BuildPropsPath -Encoding UTF8
$Version = ($buildProps.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not read <Version> from Directory.Build.props."
}
$Version = $Version.Trim()

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "      حِصْن للويندوز v$Version — بناء حزمة النسخة التجريبية للأهل والأصدقاء" -ForegroundColor Yellow
Write-Host "======================================================================`n" -ForegroundColor Cyan

if (Test-Path $DistRoot) {
    Remove-Item -Path $DistRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $BinDir -Force | Out-Null

if (-not $SkipPublish) {
    Write-Host "[1/4] تجميع ونشر التطبيقات (win-x64 Self-Contained)..." -ForegroundColor Cyan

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

$PrivateKeyPath = Join-Path $RepoRoot ".secrets\hisn-signing-private.pem"
$SignScriptPath = Join-Path $PSScriptRoot "Sign-HisnUpdate.ps1"
if ((Test-Path $PrivateKeyPath -PathType Leaf) -and (Test-Path $SignScriptPath -PathType Leaf)) {
    Write-Host "`n[2/4] توقيع حزمة التحديث الرقمية (ECDSA P-384 + SHA-384)..." -ForegroundColor Cyan
    $SignedPackagePath = Join-Path $DistRoot "Hisn-Update-v$Version.hisnup"
    $ManifestPath = Join-Path $DistRoot "version.json"
    & $SignScriptPath `
        -SourceDir $BinDir `
        -OutputPackagePath $SignedPackagePath `
        -Version $Version `
        -ManifestOutputPath $ManifestPath `
        -DownloadUrl "https://updates.hisn.app/Hisn-Update-v$Version.hisnup" `
        -ReleaseNotes "Hisn for Windows v$Version" `
        -PrivateKeyPath $PrivateKeyPath
    if ($LASTEXITCODE -ne 0) {
        throw "فشل توقيع حزمة التحديث عبر Sign-HisnUpdate.ps1."
    }
    Write-Host "    [✓] تم توليد حزمة التحديث الموقّعة: $SignedPackagePath" -ForegroundColor Green
    Write-Host "    [✓] تم توليد بيان الإصدار: $ManifestPath" -ForegroundColor Green
} else {
    Write-Host "`n[2/4] تخطي التوقيع الرقمي (لم يتم العثور على .secrets\hisn-signing-private.pem)." -ForegroundColor Yellow
}

Write-Host "`n[3/4] إنشاء سكربتات التثبيت وإزالة التثبيت الآمنة..." -ForegroundColor Cyan

$InstallPs1 = @'
# ==============================================================================
# Hisn for Windows — One-Click Installer (Auto-Elevates via UAC)
# ==============================================================================
param(
    [switch]$Unattended = $false
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "جاري طلب صلاحيات المسؤول (UAC)..." -ForegroundColor Yellow
    $elevatedArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Unattended) {
        $elevatedArgs += " -Unattended"
    }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = $elevatedArgs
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
    $uiExe = Join-Path $InstallDir "Hisn.UI.exe"
    $installedServiceExe = Join-Path $InstallDir "Hisn.Service.exe"

    if (-not (Test-Path (Join-Path $SourceBin "Hisn.Service.exe"))) {
        throw "لم يتم العثور على ملفات البرنامج في $SourceBin"
    }

    # 2. Check for existing hardened installation (Scenario A vs Scenario B)
    Write-Host "[1/5] التحقق من وجود نسخة سابقة من الحصن..." -ForegroundColor White
    $existingProtection = Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue
    $isProtectionRunning = $existingProtection -and ($existingProtection.Status -eq "Running")

    $isAclProtected = $false
    if (Test-Path $InstallDir) {
        $probeFile = Join-Path $InstallDir ".write_probe"
        try {
            [System.IO.File]::WriteAllText($probeFile, "probe")
            Remove-Item -Path $probeFile -Force -ErrorAction SilentlyContinue
        } catch {
            $isAclProtected = $true
        }
    }

    $isActiveHardened = $isProtectionRunning -or $isAclProtected
    if ($isActiveHardened) {
        $updatePackage = Get-ChildItem -Path $PSScriptRoot -Filter "Hisn-Update-v*.hisnup" -File -ErrorAction SilentlyContinue |
            Sort-Object {
                if ($_.BaseName -match 'v(\d+(?:\.\d+)+)') { [version]$Matches[1] } else { [version]'0.0.0' }
            } -Descending |
            Select-Object -First 1

        $bundledServiceExe = Join-Path $PSScriptRoot "bin\Hisn.Service.exe"
        $updateClientExe = if (Test-Path $bundledServiceExe) { $bundledServiceExe } else { $installedServiceExe }

        if ($updatePackage -and (Test-Path $updateClientExe)) {
            Write-Host "`n[*] تم اكتشاف نسخة محصّنة نشطة من حِصْن؛ جاري الترقية الفورية عبر الحزمة الموقّعة:" -ForegroundColor Cyan
            Write-Host "    $($updatePackage.Name)" -ForegroundColor White
            Write-Host "[*] Active hardened Hisn detected; applying signed update package immediately..." -ForegroundColor Cyan

            & $updateClientExe --install-update $updatePackage.FullName
            $updateExit = $LASTEXITCODE
            if ($updateExit -eq 0) {
                Write-Host "`n[✓] تم ترقية حِصْن فوراً عبر التحديث الموقّع بنجاح دون الحاجة لمهلة الـ 48 ساعة!" -ForegroundColor Green
                Write-Host "[✓] Hisn was upgraded immediately via signed update without needing the 48-hour delay!" -ForegroundColor Green
                Start-Sleep -Seconds 3
                try {
                    & runas.exe /trustlevel:0x20000 "$uiExe" | Out-Null
                    if ($LASTEXITCODE -ne 0) {
                        Write-Host "    [!] يرجى فتح حِصْن من اختصار سطح المكتب." -ForegroundColor Yellow
                    }
                } catch {
                    Write-Host "    [!] يرجى فتح حِصْن من اختصار سطح المكتب." -ForegroundColor Yellow
                }
                if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
                exit 0
            } else {
                Write-Host "`n[X] فشل تطبيق التحديث الموقّع (رمز الخروج: $updateExit). قد يكون التوقيع غير صالح أو الإصدار أقدم/مساوٍ للنسخة المثبتة." -ForegroundColor Red
                Write-Host "[X] Signed update failed (exit code: $updateExit). The signature may be invalid or the version is older/equal to the installed version." -ForegroundColor Red
                if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
                exit 1
            }
        }

        if ($isProtectionRunning) {
            try {
                Stop-Service -Name "HisnProtectionService" -Force -ErrorAction Stop
            } catch {
                Write-Host "`n[X] توجد نسخة محصّنة من حِصْن تعمل حالياً ولا يمكن استبدالها مباشرة." -ForegroundColor Red
                Write-Host "    يرجى تنفيذ الإزالة المصرح بها أولاً (الإعدادات -> طلب إزالة الحصن -> مهلة 48 ساعة ثم تشغيل Uninstall-Hisn.cmd)، أو التحديث عبر حزمة .hisnup الموقّعة." -ForegroundColor Yellow
                Write-Host "[X] An active hardened Hisn installation is protected against direct overwrite." -ForegroundColor Red
                Write-Host "    Complete authorized uninstall first (Settings -> Request Uninstall -> 48h delay, then run Uninstall-Hisn.cmd) or provide a signed .hisnup package." -ForegroundColor Yellow
                if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
                exit 1
            }
        }

        if ($isAclProtected) {
            Write-Host "`n[X] مجلد التثبيت ($InstallDir) محمي بصلاحيات النظام (Read-Only for Admins)." -ForegroundColor Red
            Write-Host "    يرجى إزالة النسخة الحالية عبر Uninstall-Hisn.cmd بعد إتمام مهلة الـ 48 ساعة ثم إعادة التثبيت، أو توفير حزمة تحديث موقّعة (.hisnup)." -ForegroundColor Yellow
            Write-Host "[X] Install directory ($InstallDir) is ACL-protected. Run authorized Uninstall-Hisn.cmd before reinstalling or provide a signed .hisnup package." -ForegroundColor Red
            if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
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

    # Scenario B: Fresh Install — Atomic All-or-Nothing with Auto-Rollback
    $runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
    $uninstallKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HisnForWindows"
    $startMenuShortcut = Join-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs" "Hisn for Windows.lnk"
    $desktopShortcut = Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "Hisn for Windows.lnk"

    $installDirPopulated = $false
    $runKeyCreated = $false
    $shortcutsCreated = $false
    $uninstallKeyCreated = $false
    $protectionServiceCreated = $false
    $watchdogServiceCreated = $false
    $protectionServiceConfirmedRunning = $false

    try {
        # Step 1: Copy files to Program Files
        Write-Host "[2/5] نسخ ملفات البرنامج إلى $InstallDir..." -ForegroundColor White
        if (-not (Test-Path $InstallDir)) {
            New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
        }
        $installDirPopulated = $true
        Copy-Item -Path (Join-Path $SourceBin "*") -Destination $InstallDir -Recurse -Force
        Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall-Hisn.ps1") -Destination (Join-Path $InstallDir "Uninstall-Hisn.ps1") -Force
        Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall-Hisn.cmd") -Destination (Join-Path $InstallDir "Uninstall-Hisn.cmd") -Force

        # Step 2: Create Shortcuts, HKLM Run key & Uninstall registry key BEFORE starting HisnProtectionService
        Write-Host "[3/5] تسجيل بدء التشغيل التلقائي واختصارات النظام..." -ForegroundColor White
        Set-ItemProperty -Path $runKey -Name "HisnUI" -Value "`"$uiExe`" --minimized"
        $runKeyCreated = $true

        $shell = New-Object -ComObject WScript.Shell
        foreach ($lnkPath in @($startMenuShortcut, $desktopShortcut)) {
            $shortcut = $shell.CreateShortcut($lnkPath)
            $shortcut.TargetPath = $uiExe
            $shortcut.WorkingDirectory = $InstallDir
            $shortcut.IconLocation = "$uiExe,0"
            $shortcut.Description = "Hisn for Windows (حِصْن)"
            $shortcut.Save()
        }
        $shortcutsCreated = $true

        if (-not (Test-Path $uninstallKey)) {
            New-Item -Path $uninstallKey -Force | Out-Null
        }
        $uninstallKeyCreated = $true
        Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "Hisn for Windows (حِصْن)"
        Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value "$uiExe,0"
        Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value "__HISN_VERSION__"
        Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "Hisn Team"
        Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $InstallDir
        Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Uninstall-Hisn.ps1`""
        Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -Type DWord

        # Step 3: Register Windows Services
        Write-Host "[4/5] تسجيل وتشغيل خدمات الحماية في الخلفية..." -ForegroundColor White
        $serviceExe = Join-Path $InstallDir "Hisn.Service.exe"
        $watchdogExe = Join-Path $InstallDir "Hisn.Watchdog.exe"

        & sc.exe create HisnProtectionService binPath= "`"$serviceExe`"" start= auto obj= LocalSystem DisplayName= "Hisn Protection Service" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "تعذّر تسجيل خدمة HisnProtectionService (رمز الخروج: $LASTEXITCODE)." }
        $protectionServiceCreated = $true
        & sc.exe description HisnProtectionService "Tamper-resistant family DNS and safety enforcement service for Hisn for Windows." | Out-Null
        & sc.exe failure HisnProtectionService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

        & sc.exe create HisnWatchdogService binPath= "`"$watchdogExe`"" start= auto obj= LocalSystem DisplayName= "Hisn Watchdog Service" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "تعذّر تسجيل خدمة HisnWatchdogService (رمز الخروج: $LASTEXITCODE)." }
        $watchdogServiceCreated = $true
        & sc.exe description HisnWatchdogService "Companion health and self-recovery watchdog for Hisn Protection Service." | Out-Null
        & sc.exe failure HisnWatchdogService reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

        # Step 4: Start Watchdog FIRST, then ProtectionService
        Start-Service -Name "HisnWatchdogService"
        Start-Service -Name "HisnProtectionService"
        Start-Sleep -Seconds 2
        if ((Get-Service -Name "HisnProtectionService").Status -ne "Running") {
            throw "تعذّر تشغيل خدمة HisnProtectionService."
        }
        $protectionServiceConfirmedRunning = $true
    } catch {
        $installException = $_
        if (-not $protectionServiceConfirmedRunning) {
            Write-Host "`n[!] فشل التثبيت؛ جاري التراجع التلقائي وتنظيف النظام (Auto-Rollback)..." -ForegroundColor Yellow
            Write-Host "[!] Installation failed; performing automatic rollback..." -ForegroundColor Yellow

            if ($protectionServiceCreated -or $watchdogServiceCreated) {
                foreach ($svc in @("HisnProtectionService", "HisnWatchdogService")) {
                    $s = Get-Service -Name $svc -ErrorAction SilentlyContinue
                    if ($s) {
                        if ($s.Status -ne "Stopped") {
                            Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
                            $stopDeadline = (Get-Date).AddSeconds(5)
                            while (((Get-Service -Name $svc -ErrorAction SilentlyContinue).Status -ne "Stopped") -and (Get-Date) -lt $stopDeadline) {
                                Start-Sleep -Milliseconds 200
                            }
                        }
                        & sc.exe delete $svc | Out-Null
                    }
                }
            }

            Get-Process -Name "Hisn.UI", "Hisn.Service", "Hisn.Watchdog" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 400

            if ($runKeyCreated) {
                Remove-ItemProperty -Path $runKey -Name "HisnUI" -ErrorAction SilentlyContinue
            }
            if ($uninstallKeyCreated) {
                Remove-Item -Path $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue
            }
            if ($shortcutsCreated) {
                Remove-Item -Path $startMenuShortcut, $desktopShortcut -Force -ErrorAction SilentlyContinue
            }
            if ($installDirPopulated -and (Test-Path $InstallDir)) {
                Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
            }
            Write-Host "    [✓] تم التراجع التلقائي وتنظيف جميع الملفات والمفاتيح بنجاح." -ForegroundColor Green
        }
        throw $installException
    }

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
    if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
    exit 0
} catch {
    Write-Host "`n[خطأ أثناء التثبيت] $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "يرجى إرسال لقطة شاشة لهذه الرسالة أو مراجعة: $env:ProgramData\Hisn\logs" -ForegroundColor Yellow
    if (-not $Unattended) { Read-Host "اضغط Enter للإغلاق" }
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

$InstallPs1Resolved = $InstallPs1.Replace("__HISN_VERSION__", $Version)
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Install-Hisn.ps1"), $InstallPs1Resolved, [System.Text.UTF8Encoding]::new($true))
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Install-Hisn.cmd"), $InstallCmd, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Uninstall-Hisn.ps1"), $UninstallPs1, [System.Text.UTF8Encoding]::new($true))
[System.IO.File]::WriteAllText((Join-Path $DistRoot "Uninstall-Hisn.cmd"), $UninstallCmd, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $DistRoot "README-FRIENDS.txt"), $ReadmeTxt, [System.Text.UTF8Encoding]::new($true))

Write-Host "    [✓] تم إنشاء الحزمة الجاهزة في: $DistRoot" -ForegroundColor Green

Write-Host "`n[4/4] بناء ملف التثبيت التنفيذي الواحد (Inno Setup 6 EXE)..." -ForegroundColor Cyan
$IsccPath = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $IsccPath -PathType Leaf)) {
    $isccCmd = Get-Command "iscc" -ErrorAction SilentlyContinue
    if ($isccCmd) {
        $IsccPath = $isccCmd.Source
    } else {
        $IsccPath = $null
    }
}

$IssPath = Join-Path $PSScriptRoot "HisnSetup.iss"
$SetupOutDir = Join-Path $RepoRoot "dist"
$SetupExePath = Join-Path $SetupOutDir "Hisn-Setup-v$Version.exe"

if ($IsccPath -and (Test-Path $IssPath -PathType Leaf)) {
    & $IsccPath "/DMyAppVersion=$Version" "/DDistDir=$DistRoot" "/DOutputDir=$SetupOutDir" $IssPath
    if ($LASTEXITCODE -ne 0) {
        throw "فشل بناء ملف التثبيت عبر Inno Setup (رمز الخروج: $LASTEXITCODE)."
    }
    if (-not (Test-Path $SetupExePath -PathType Leaf)) {
        throw "لم يتم العثور على ملف التثبيت الناتج: $SetupExePath"
    }
    Write-Host "    [✓] تم إنشاء ملف التثبيت بنجاح: $SetupExePath" -ForegroundColor Green
} else {
    Write-Host "    [!] تحذير: لم يتم العثور على Inno Setup 6 (ISCC.exe) أو scripts\HisnSetup.iss؛ تم تخطي بناء ملف .exe." -ForegroundColor Yellow
}

Write-Host "`nاكتمل البناء بنجاح!" -ForegroundColor Green
