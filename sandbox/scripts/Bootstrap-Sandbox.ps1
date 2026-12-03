# ==============================================================================
# Hisn for Windows («حِصْن») — Sandbox Bootstrap Script
# Executed automatically by Windows Sandbox via <LogonCommand>
# ==============================================================================
$ErrorActionPreference = "Continue"

Write-Host "`n=======================================================" -ForegroundColor Cyan
Write-Host "   [+] تهيئة بيئة حصن الافتراضية (Hisn Sandbox Bootstrap)" -ForegroundColor Yellow
Write-Host "=======================================================`n" -ForegroundColor Cyan

# 1. Ensure execution policy allows running scripts in this session
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force

# 2. Setup paths
$HisnBin = "C:\Hisn\bin"
$HisnScripts = "C:\Hisn\scripts"
$HisnLogs = "C:\Hisn\logs"
$Desktop = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Desktop)

# 3. Create desktop shortcuts for convenience
function Create-Shortcut {
    param (
        [string]$Name,
        [string]$TargetPath,
        [string]$Arguments = "",
        [string]$IconLocation = ""
    )
    $WshShell = New-Object -ComObject WScript.Shell
    $ShortcutPath = Join-Path $Desktop "$Name.lnk"
    $Shortcut = $WshShell.CreateShortcut($ShortcutPath)
    $Shortcut.TargetPath = $TargetPath
    if ($Arguments) { $Shortcut.Arguments = $Arguments }
    if ($IconLocation) { $Shortcut.IconLocation = $IconLocation }
    $Shortcut.Save()
}

try {
    # Shortcut to Console
    Create-Shortcut -Name "Hisn Sandbox Console" -TargetPath "powershell.exe" `
        -Arguments "-NoExit -ExecutionPolicy Bypass -File C:\Hisn\scripts\Sandbox-Console.ps1" `
        -IconLocation "C:\Windows\System32\cmd.exe,0"

    # Shortcut to Emergency Teardown
    Create-Shortcut -Name "Emergency Teardown (طوارئ الشبكة)" -TargetPath "powershell.exe" `
        -Arguments "-ExecutionPolicy Bypass -File C:\Hisn\scripts\Emergency-Teardown.ps1" `
        -IconLocation "C:\Windows\System32\shell32.dll,47"

    # Shortcut to Logs Folder
    Create-Shortcut -Name "Hisn Logs" -TargetPath "explorer.exe" -Arguments "C:\Hisn\logs"
    
    # Shortcut to Bin Folder
    Create-Shortcut -Name "Hisn Binaries" -TargetPath "explorer.exe" -Arguments "C:\Hisn\bin"
    
    Write-Host "[✓] تم إنشاء اختصارات سطح المكتب بنجاح." -ForegroundColor Green
} catch {
    Write-Warning "تعذر إنشاء بعض الاختصارات: $_"
}

# 4. Verify Binaries existence
$RequiredBins = @("Hisn.Service.exe", "Hisn.Watchdog.exe", "Hisn.UI.exe")
$MissingBins = $RequiredBins | Where-Object { -not (Test-Path (Join-Path $HisnBin $_)) }
if ($MissingBins.Count -gt 0) {
    Write-Host "`n[!] تنبيه: لم يتم العثور على الملفات التالية داخل $HisnBin : $($MissingBins -join ', ')" -ForegroundColor Yellow
    Write-Host "    يرجى التأكد من تشغيل سكربت Deploy-To-Sandbox.ps1 على جهازك المضيف لتجميع ونقل الملفات." -ForegroundColor White
} else {
    Write-Host "[✓] تم التحقق من وجود ملفات تشغيل الحصن (Service, Watchdog, UI) داخل البيئة." -ForegroundColor Green
}

# 5. Launch the Interactive Console
Write-Host "`n[+] جاري تشغيل لوحة تحكم الحصن التفاعلية...`n" -ForegroundColor Cyan
Start-Process powershell.exe -ArgumentList "-NoExit -ExecutionPolicy Bypass -File C:\Hisn\scripts\Sandbox-Console.ps1"
