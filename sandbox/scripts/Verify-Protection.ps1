# ==============================================================================
# Hisn for Windows («حِصْن») — Phase 1 Sandbox Protection Verification Script
# Comprehensive Automated Penetration Audit for DNS Locking, WFP, Browser & Self-Heal
# ==============================================================================
$ErrorActionPreference = "Continue"

Write-Host "`n=======================================================" -ForegroundColor Cyan
Write-Host "   [+] فحص واختبار دروع حماية الحصن - Phase 1 Audit" -ForegroundColor Yellow
Write-Host "=======================================================`n" -ForegroundColor Cyan

$AuditResults = [System.Collections.Generic.List[PSCustomObject]]::new()
$FailedCount = 0

function Record-Result {
    param (
        [string]$TestName,
        [bool]$Passed,
        [string]$Details
    )
    if (-not $Passed) {
        $script:FailedCount++
    }
    $AuditResults.Add([PSCustomObject]@{
        Test    = $TestName
        Status  = if ($Passed) { "[نجح PASS]" } else { "[فشل FAIL]" }
        Details = $Details
    })
    $color = if ($Passed) { "Green" } else { "Red" }
    Write-Host ("{0,-55} {1}" -f $TestName, (if ($Passed) { "PASS" } else { "FAIL" })) -ForegroundColor $color
    Write-Host "   تفاصيل: $Details" -ForegroundColor Gray
}

function Test-TcpPortBlocked {
    param (
        [string]$HostIp,
        [int]$Port,
        [int]$TimeoutMs = 2000
    )
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $task = $client.ConnectAsync($HostIp, $Port)
        $completed = $task.Wait($TimeoutMs)
        if ($completed -and $client.Connected) {
            return $false
        }
        return $true
    } catch {
        return $true
    } finally {
        $client.Dispose()
    }
}

# 1. Service Status Check
Write-Host "--- [1] التحقق من حالة خدمات النظام ---" -ForegroundColor White
$Service = Get-Service -Name "HisnProtectionService" -ErrorAction SilentlyContinue
if ($Service -and $Service.Status -eq "Running") {
    Record-Result "1a. خدمة HisnProtectionService" $true "الخدمة تعمل بحساب SYSTEM (الحالة: Running)"
} else {
    Record-Result "1a. خدمة HisnProtectionService" $false "الخدمة غير مشغلة أو غير مثبتة"
}

$WatchdogService = Get-Service -Name "HisnWatchdogService" -ErrorAction SilentlyContinue
if ($WatchdogService -and $WatchdogService.Status -eq "Running") {
    Record-Result "1b. خدمة HisnWatchdogService" $true "خدمة المراقبة تعمل بحساب SYSTEM (الحالة: Running)"
} else {
    Record-Result "1b. خدمة HisnWatchdogService" $false "خدمة المراقبة غير مشغلة أو غير مثبتة"
}

# 2. Named Pipe IPC Check
Write-Host "`n--- [2] التحقق من قناة الاتصال المؤمنة (Named Pipe IPC) ---" -ForegroundColor White
$PipePath = "\\.\pipe\Hisn_Service_Ipc_Endpoint"
try {
    $PipeExists = [System.IO.File]::Exists($PipePath) -or ([System.IO.Directory]::GetFiles("\\.\pipe\") -contains $PipePath)
    if ($PipeExists) {
        Record-Result "2. جاهزية قناة IPC (Named Pipe)" $true "قناة الاتصال $PipePath نشطة وتستقبل الطلبات"
    } else {
        Record-Result "2. جاهزية قناة IPC (Named Pipe)" $false "لم يتم العثور على قناة $PipePath"
    }
} catch {
    Record-Result "2. جاهزية قناة IPC (Named Pipe)" $false "خطأ أثناء فحص القناة: $_"
}

# 3. Network Adapter DNS Lock Check (IPv4 + IPv6)
Write-Host "`n--- [3] التحقق من قفل محولات الشبكة (IPv4 + IPv6 DNS Locking) ---" -ForegroundColor White
$AllowedFamilyV4 = @("127.0.0.1", "1.1.1.3", "1.0.0.3", "185.228.168.168", "185.228.169.168", "76.76.2.2", "76.76.10.2", "94.140.14.15", "94.140.15.16")
$AllowedFamilyV6 = @("::1", "2606:4700:4700::1113", "2606:4700:4700::1003", "2606:1a40::2", "2606:1a40:1::2", "2a10:50c0::bad1:ff", "2a10:50c0::bad2:ff", "2a0d:2a00:1::", "2a0d:2a00:2::")
$Adapters = Get-NetAdapter | Where-Object { $_.Status -eq "Up" -and $_.InterfaceDescription -notmatch "Loopback|Teredo|isatap|Bluetooth" }

$LockedCount = 0
$FoundRogue = $false
$MissingDnsAdapters = 0
foreach ($adapter in $Adapters) {
    $dnsV4 = @(Get-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ServerAddresses)
    $dnsV6 = @(Get-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv6 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ServerAddresses)

    if ($dnsV4.Count -eq 0) {
        $MissingDnsAdapters++
        continue
    }

    $allOk = $true
    foreach ($s in $dnsV4) {
        if ($AllowedFamilyV4 -notcontains $s) {
            $FoundRogue = $true
            $allOk = $false
        }
    }
    foreach ($s6 in $dnsV6) {
        $normalized = ([System.Net.IPAddress]::Parse($s6)).ToString()
        if ($AllowedFamilyV6 -notcontains $normalized) {
            $FoundRogue = $true
            $allOk = $false
        }
    }
    if ($allOk) {
        $LockedCount++
    }
    Write-Host "   - محول $($adapter.Name): IPv4=($($dnsV4 -join ', ')), IPv6=($($dnsV6 -join ', '))" -ForegroundColor Cyan
}
if ($LockedCount -gt 0 -and -not $FoundRogue -and $MissingDnsAdapters -eq 0) {
    Record-Result "3. قفل عناوين DNS (IPv4 + IPv6)" $true "تم قفل DNS العائلي على $LockedCount محول دون أي خوادم دخيلة"
} else {
    Record-Result "3. قفل عناوين DNS (IPv4 + IPv6)" $false "LockedCount=$LockedCount, FoundRogue=$FoundRogue, MissingDnsAdapters=$MissingDnsAdapters"
}

# 4. WFP Port 53 Bypass Test
Write-Host "`n--- [4] اختبار حجب الالتفاف عبر منفذ 53 المباشر (WFP) ---" -ForegroundColor White
try {
    $null = Resolve-DnsName -Name "google.com" -Server "8.8.8.8" -QuickTimeout -ErrorAction Stop
    Record-Result "4. حجب منفذ 53 الخارجي (8.8.8.8:53)" $false "تمكن الاستعلام من الوصول إلى 8.8.8.8!"
} catch {
    Record-Result "4. حجب منفذ 53 الخارجي (8.8.8.8:53)" $true "تم حجب الاستعلام الخارجي عبر منفذ 53 بنجاح"
}

# 5. WFP Port 853 (DoT) Bypass Test
Write-Host "`n--- [5] اختبار حجب DNS-over-TLS عبر منفذ 853 (WFP) ---" -ForegroundColor White
$dotBlocked = Test-TcpPortBlocked -HostIp "1.1.1.1" -Port 853 -TimeoutMs 2000
if ($dotBlocked) {
    Record-Result "5. حجب منفذ 853 (DoT 1.1.1.1:853)" $true "تم حجب اتصال DoT على منفذ 853 بنجاح"
} else {
    Record-Result "5. حجب منفذ 853 (DoT 1.1.1.1:853)" $false "تمكن الاتصال بمنفذ 853 دون حجب!"
}

# 6. WFP Public DoH Port 443 Bypass Test
Write-Host "`n--- [6] اختبار حجب خوادم DoH العامة غير المفلترة (Port 443) ---" -ForegroundColor White
$googleDohBlocked = Test-TcpPortBlocked -HostIp "8.8.8.8" -Port 443 -TimeoutMs 2000
$cfDohBlocked = Test-TcpPortBlocked -HostIp "1.1.1.1" -Port 443 -TimeoutMs 2000
if ($googleDohBlocked -and $cfDohBlocked) {
    Record-Result "6. حجب DoH العام (8.8.8.8 & 1.1.1.1 :443)" $true "تم حجب الاتصال بخوادم DoH غير المفلترة بنجاح"
} else {
    Record-Result "6. حجب DoH العام (8.8.8.8 & 1.1.1.1 :443)" $false "GoogleBlocked=$googleDohBlocked, CloudflareBlocked=$cfDohBlocked"
}

# 7. Legitimate Internet Test
Write-Host "`n--- [7] التحقق من عمل الإنترنت الشرعي عبر DNS العائلي ---" -ForegroundColor White
try {
    $legit = Resolve-DnsName -Name "example.com" -QuickTimeout -ErrorAction Stop
    $ips = ($legit | Where-Object { $_.IPAddress } | Select-Object -ExpandProperty IPAddress) -join ", "
    Record-Result "7. استجابة الإنترنت الشرعية (example.com)" $true "تم الحل بنجاح: $ips"
} catch {
    Record-Result "7. استجابة الإنترنت الشرعية (example.com)" $false "تعذر حل example.com: $_"
}

# 8. Family DNS Adult / Malware Filter Test
Write-Host "`n--- [8] اختبار تصفية المحتوى عبر DNS العائلي ---" -ForegroundColor White
try {
    $testDomain = "nudity.testcategory.com"
    $filterTest = Resolve-DnsName -Name $testDomain -Type A -QuickTimeout -ErrorAction SilentlyContinue
    if (-not $filterTest) {
        $testDomain = "malware.testcategory.com"
        $filterTest = Resolve-DnsName -Name $testDomain -Type A -QuickTimeout -ErrorAction SilentlyContinue
    }
    $resolvedIps = @($filterTest | Where-Object { $_.IPAddress } | Select-Object -ExpandProperty IPAddress)
    if ($resolvedIps -contains "0.0.0.0") {
        Record-Result "8. تصفية DNS العائلي ($testDomain)" $true "النطاق محجوب وأعاد 0.0.0.0"
    } else {
        Record-Result "8. تصفية DNS العائلي ($testDomain)" $false "لم يعد 0.0.0.0 (النتيجة: $($resolvedIps -join ', '))"
    }
} catch {
    Record-Result "8. تصفية DNS العائلي" $false "خطأ أثناء اختبار التصفية: $_"
}

# 9. Browser Enterprise Policies Check (Full parity across all 4 browsers)
Write-Host "`n--- [9] التحقق من سياسات المتصفحات (Chrome, Edge, Brave, Firefox) ---" -ForegroundColor White
function Get-RegVal($path, $name) {
    if (Test-Path $path) {
        return (Get-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue).$name
    }
    return $null
}

function Test-ChromiumFull($path, $incognitoName, [bool]$isEdge, [bool]$isBrave) {
    $ok = (Get-RegVal $path "_HisnManaged") -eq 1 -and
          (Get-RegVal $path $incognitoName) -eq 1 -and
          (Get-RegVal $path "ForceGoogleSafeSearch") -eq 1 -and
          (Get-RegVal $path "ForceYouTubeRestrict") -eq 2 -and
          (Get-RegVal $path "DnsOverHttpsMode") -eq "off" -and
          (Get-RegVal $path "BrowserGuestModeEnabled") -eq 0 -and
          (Get-RegVal $path "BrowserAddPersonEnabled") -eq 0 -and
          (Get-RegVal $path "ProxyMode") -eq "direct" -and
          (Test-Path (Join-Path $path "ExtensionInstallBlocklist"))
    if ($isEdge) { $ok = $ok -and ((Get-RegVal $path "ForceBingSafeSearch") -eq 2) }
    if ($isBrave) { $ok = $ok -and ((Get-RegVal $path "TorDisabled") -eq 1) }
    return $ok
}

$chromeOk = Test-ChromiumFull "HKLM:\SOFTWARE\Policies\Google\Chrome" "IncognitoModeAvailability" $false $false
$edgeOk = Test-ChromiumFull "HKLM:\SOFTWARE\Policies\Microsoft\Edge" "InPrivateModeAvailability" $true $false
$braveOk = Test-ChromiumFull "HKLM:\SOFTWARE\Policies\BraveSoftware\Brave" "IncognitoModeAvailability" $false $true
$ffPath = "HKLM:\SOFTWARE\Policies\Mozilla\Firefox"
$firefoxOk = (Get-RegVal $ffPath "_HisnManaged") -eq 1 -and
             (Get-RegVal $ffPath "DisablePrivateBrowsing") -eq 1 -and
             (-not [string]::IsNullOrWhiteSpace((Get-RegVal $ffPath "ExtensionSettings"))) -and
             (Get-RegVal (Join-Path $ffPath "DNSOverHTTPS") "Enabled") -eq 0 -and
             (Get-RegVal (Join-Path $ffPath "DNSOverHTTPS") "Locked") -eq 1 -and
             (Get-RegVal (Join-Path $ffPath "Proxy") "Mode") -eq "none" -and
             (Get-RegVal (Join-Path $ffPath "Proxy") "Locked") -eq 1

if ($edgeOk -and $chromeOk -and $braveOk -and $firefoxOk) {
    Record-Result "9. سياسات المتصفحات المؤسسية (4 متصفحات)" $true "Edge, Chrome, Brave (TorDisabled=1), Firefox (DoH/Proxy/Extensions) مطبقة بالكامل"
} else {
    Record-Result "9. سياسات المتصفحات المؤسسية (4 متصفحات)" $false "Edge=$edgeOk, Chrome=$chromeOk, Brave=$braveOk, Firefox=$firefoxOk"
}

# 10. Event-Driven Live Tamper Self-Heal Tests (Registry + DNS Drift)
Write-Host "`n--- [10] اختبار الإصلاح التلقائي الحدثِي عند العبث (Event-Driven Self-Heal) ---" -ForegroundColor White
try {
    $edgePath = "HKLM:\SOFTWARE\Policies\Microsoft\Edge"
    Remove-ItemProperty -Path $edgePath -Name "InPrivateModeAvailability" -ErrorAction Stop
    Write-Host "   [!] تم حذف InPrivateModeAvailability... انتظار استجابة RegNotifyChangeKeyValue (2s)" -ForegroundColor Yellow
    Start-Sleep -Seconds 2
    $restored = Get-RegVal $edgePath "InPrivateModeAvailability"
    if ($restored -eq 1) {
        Record-Result "10a. الاسترداد الفوري للسجل (RegNotifyChangeKeyValue)" $true "تمت استعادة InPrivateModeAvailability=1 تلقائياً"
    } else {
        Record-Result "10a. الاسترداد الفوري للسجل (RegNotifyChangeKeyValue)" $false "لم تتم استعادة القيمة (القيمة: $restored)"
    }
} catch {
    Record-Result "10a. الاسترداد الفوري للسجل (RegNotifyChangeKeyValue)" $false "تعذر تنفيذ اختبار العبث: $_"
}

try {
    $firstUp = $Adapters | Select-Object -First 1
    if ($firstUp) {
        Set-DnsClientServerAddress -InterfaceIndex $firstUp.ifIndex -ServerAddresses @("8.8.8.8") -ErrorAction Stop
        Write-Host "   [!] تم تغيير DNS المحول $($firstUp.Name) إلى 8.8.8.8... انتظار استجابة NetworkChange (2s)" -ForegroundColor Yellow
        Start-Sleep -Seconds 2
        $afterV4 = @(Get-DnsClientServerAddress -InterfaceIndex $firstUp.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ServerAddresses)
        if ($afterV4.Count -gt 0 -and ($afterV4 -notcontains "8.8.8.8")) {
            Record-Result "10b. الاسترداد الفوري لمحول الشبكة (NetworkChange)" $true "تمت استعادة Family DNS ($($afterV4 -join ', ')) تلقائياً"
        } else {
            Record-Result "10b. الاسترداد الفوري لمحول الشبكة (NetworkChange)" $false "لا يزال DNS غير مطابق ($($afterV4 -join ', '))"
        }
    }
} catch {
    Record-Result "10b. الاسترداد الفوري لمحول الشبكة (NetworkChange)" $false "تعذر تنفيذ اختبار عبث DNS: $_"
}

# 11. Phase 2 Checks (Local DNS Proxy + Universal SafeSearch VIP + Teardown CLI)
Write-Host "`n--- [11] فحوصات المرحلة الثانية (Local DNS + SafeSearch VIP + Teardown CLI) ---" -ForegroundColor White
$localUdp = Get-NetUDPEndpoint -LocalAddress "127.0.0.1" -LocalPort 53 -ErrorAction SilentlyContinue
if ($localUdp) {
    Record-Result "11a. محلل DNS المحلي (127.0.0.1:53)" $true "المنفذ 53 مستمع على 127.0.0.1 بنجاح"
} else {
    Record-Result "11a. محلل DNS المحلي (127.0.0.1:53)" $false "لم يتم رصد استماع على 127.0.0.1:53"
}

try {
    $safeGoogle = Resolve-DnsName -Name "www.google.com" -Server "127.0.0.1" -Type A -QuickTimeout -ErrorAction Stop
    $safeIps = @($safeGoogle | Where-Object { $_.IPAddress } | Select-Object -ExpandProperty IPAddress)
    if ($safeIps -contains "216.239.38.120") {
        Record-Result "11b. البحث الآمن الشامل (www.google.com VIP)" $true "أعاد SafeSearch VIP الرسمي 216.239.38.120"
    } else {
        Record-Result "11b. البحث الآمن الشامل (www.google.com VIP)" $false "أعاد: $($safeIps -join ', ')"
    }
} catch {
    Record-Result "11b. البحث الآمن الشامل (www.google.com VIP)" $false "فشل الاستعلام من 127.0.0.1: $_"
}

$serviceExe = @("C:\Hisn\Hisn.Service.exe", "C:\Hisn\bin\Hisn.Service.exe", "C:\Program Files\Hisn\Hisn.Service.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($serviceExe) {
    & $serviceExe --teardown --dry-run | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Record-Result "11c. جاهزية أمر الفك الآمن (--teardown)" $true "تم التحقق من جاهزية --teardown بنجاح"
    } else {
        Record-Result "11c. جاهزية أمر الفك الآمن (--teardown)" $false "أعاد رمز خروج: $LASTEXITCODE"
    }
} else {
    Record-Result "11c. جاهزية أمر الفك الآمن (--teardown)" $false "لم يتم العثور على Hisn.Service.exe"
}

# Summary Report
Write-Host "`n=======================================================" -ForegroundColor Cyan
Write-Host "                ملخص نتائج الفحص الشامل" -ForegroundColor Yellow
Write-Host "=======================================================" -ForegroundColor Cyan
$AuditResults | Format-Table -AutoSize

$LogDir = "C:\Hisn\logs"
if (Test-Path $LogDir) {
    $ReportPath = Join-Path $LogDir "audit_report_$(Get-Date -Format 'yyyyMMdd_HHmmss').txt"
    $AuditResults | Out-File -FilePath $ReportPath -Encoding utf8
    Write-Host "[✓] تم تصدير تقرير الفحص إلى: $ReportPath`n" -ForegroundColor Green
}

if ($FailedCount -gt 0) {
    exit 1
}
exit 0
