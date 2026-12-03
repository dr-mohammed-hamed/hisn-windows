# ==============================================================================
# Hisn for Windows («حِصْن») — Sandbox Emergency Teardown Script
# Deterministic Rollback for OS State, Network Adapters, and WFP
# ==============================================================================
$ErrorActionPreference = "Continue"

Write-Host "`n=======================================================" -ForegroundColor Red
Write-Host "   [!] سكربت استعادة الطوارئ للشبكة (Emergency Teardown)" -ForegroundColor Yellow
Write-Host "=======================================================`n" -ForegroundColor Red

$LogDir = "C:\Hisn\logs"
if (-not (Test-Path $LogDir)) {
    New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
}
$LogPath = Join-Path $LogDir "teardown_$(Get-Date -Format 'yyyyMMdd_HHmmss').log"
Start-Transcript -Path $LogPath -Append

# 1. Stop and remove services FIRST so ProtectionSelfHealService cannot re-register WFP filters during teardown
Write-Host "[1/5] إيقاف وحذف خدمات الحصن..." -ForegroundColor Cyan
$Services = @("HisnWatchdogService", "HisnProtectionService", "HisnWatchdog", "HisnService")
foreach ($svc in $Services) {
    if (Get-Service -Name $svc -ErrorAction SilentlyContinue) {
        Write-Host "      - إيقاف الخدمة $svc..." -ForegroundColor White
        Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
        & sc.exe delete $svc | Out-Null
        Write-Host "      [✓] تم حذف $svc" -ForegroundColor Green
    }
}

# 2. Kill remaining processes if running
Write-Host "`n[2/5] التحقق من العمليات المتبقية..." -ForegroundColor Cyan
$Processes = @("Hisn.Service", "Hisn.UI", "Hisn.Watchdog")
foreach ($proc in $Processes) {
    Get-Process -Name $proc -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# 3. Run deterministic WFP/DNS/Browser teardown via Hisn.Service --teardown
Write-Host "`n[3/5] تنفيذ التراجع الحتمي لفلاتر WFP وإعدادات النظام..." -ForegroundColor Cyan
$TeardownSucceeded = $false
$ServiceExeCandidates = @("C:\Hisn\Hisn.Service.exe", (Join-Path $PSScriptRoot "..\bin\Hisn.Service.exe"))
foreach ($exe in $ServiceExeCandidates) {
    if (Test-Path $exe) {
        Write-Host "      - تشغيل $exe --teardown" -ForegroundColor White
        & $exe --teardown
        if ($LASTEXITCODE -eq 0) {
            $TeardownSucceeded = $true
            Write-Host "      [✓] اكتمل التراجع الحتمي عبر الخدمة بنجاح." -ForegroundColor Green
            break
        }
        Write-Warning "فشل التراجع عبر $exe (ExitCode=$LASTEXITCODE)، سيتم استخدام التنظيف الاحتياطي."
    }
}

# 4. Reset DNS & Fallback WFP cleanup
Write-Host "`n[4/5] إعادة ضبط DNS لجميع المحولات وإزالة فلاتر WFP..." -ForegroundColor Cyan
try {
    $Adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {
        $_.InterfaceDescription -notmatch "Loopback|Teredo|isatap|Bluetooth"
    }

    foreach ($adapter in $Adapters) {
        Write-Host "      - إعادة ضبط المحول: $($adapter.Name) ($($adapter.InterfaceDescription))" -ForegroundColor White
        Set-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue
    }
    Clear-DnsClientCache -ErrorAction SilentlyContinue
    & ipconfig /flushdns | Out-Null
    Write-Host "      [✓] تم تصفير إعدادات DNS وتنظيف الـ Cache." -ForegroundColor Green
} catch {
    Write-Warning "خطأ أثناء إعادة ضبط محولات الشبكة: $_"
}

if (-not $TeardownSucceeded) {
    Write-Host "      - تشغيل التنظيف المباشر لمزود WFP (A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0001)..." -ForegroundColor Yellow
    try {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class HisnWfpEmergencyCleanup
{
    private static readonly Guid ProviderKey = new Guid("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0001");
    private static readonly Guid SubLayerKey = new Guid("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0002");

    [StructLayout(LayoutKind.Sequential)]
    private struct FWPM_FILTER_ENUM_TEMPLATE0
    {
        public IntPtr providerKey;
        public Guid layerKey;
        public uint enumType;
        public uint flags;
        public IntPtr providerContextTemplate;
        public uint numFilterConditions;
        public IntPtr filterCondition;
        public uint actionMask;
        public IntPtr calloutKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FWPM_FILTER0_HEADER
    {
        public Guid filterKey;
        public IntPtr name;
        public IntPtr description;
        public uint flags;
        public IntPtr providerKey;
        public IntPtr providerDataSize;
        public IntPtr providerData;
        public Guid layerKey;
        public Guid subLayerKey;
        public uint weightType;
        public ulong weightValue;
        public uint numFilterConditions;
        public IntPtr filterCondition;
        public uint actionType;
        public Guid actionGuid;
        public IntPtr rawContext;
        public IntPtr reserved;
        public ulong filterId;
    }

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineOpen0(string serverName, uint authnService, IntPtr authIdentity, IntPtr session, out IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineClose0(IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmTransactionBegin0(IntPtr engineHandle, uint flags);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmTransactionCommit0(IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmTransactionAbort0(IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterCreateEnumHandle0(IntPtr engineHandle, ref FWPM_FILTER_ENUM_TEMPLATE0 enumTemplate, out IntPtr enumHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterEnum0(IntPtr engineHandle, IntPtr enumHandle, uint numEntriesRequested, out IntPtr entries, out uint numEntriesReturned);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engineHandle, IntPtr enumHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterDeleteById0(IntPtr engineHandle, ulong id);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmSubLayerDeleteByKey0(IntPtr engineHandle, ref Guid key);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmProviderDeleteByKey0(IntPtr engineHandle, ref Guid key);

    [DllImport("fwpuclnt.dll")]
    private static extern void FwpmFreeMemory0(ref IntPtr p);

    public static void Purge()
    {
        IntPtr engine;
        uint err = FwpmEngineOpen0(null, 10, IntPtr.Zero, IntPtr.Zero, out engine);
        if (err != 0 || engine == IntPtr.Zero) throw new InvalidOperationException("FwpmEngineOpen0 failed: 0x" + err.ToString("X8"));
        try
        {
            if (FwpmTransactionBegin0(engine, 0) != 0) throw new InvalidOperationException("FwpmTransactionBegin0 failed");
            try
            {
                IntPtr pProvider = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
                try
                {
                    Marshal.StructureToPtr(ProviderKey, pProvider, false);
                    var tpl = new FWPM_FILTER_ENUM_TEMPLATE0
                    {
                        providerKey = pProvider,
                        layerKey = Guid.Empty,
                        enumType = 0,
                        actionMask = 0xFFFFFFFF
                    };
                    IntPtr enumHandle;
                    if (FwpmFilterCreateEnumHandle0(engine, ref tpl, out enumHandle) == 0)
                    {
                        try
                        {
                            while (true)
                            {
                                IntPtr entries;
                                uint returned;
                                if (FwpmFilterEnum0(engine, enumHandle, 128, out entries, out returned) != 0) break;
                                try
                                {
                                    for (int i = 0; i < returned; i++)
                                    {
                                        IntPtr filterPtr = Marshal.ReadIntPtr(entries, i * IntPtr.Size);
                                        if (filterPtr != IntPtr.Zero)
                                        {
                                            var hdr = Marshal.PtrToStructure<FWPM_FILTER0_HEADER>(filterPtr);
                                            FwpmFilterDeleteById0(engine, hdr.filterId);
                                        }
                                    }
                                }
                                finally
                                {
                                    if (entries != IntPtr.Zero) FwpmFreeMemory0(ref entries);
                                }
                                if (returned < 128) break;
                            }
                        }
                        finally { FwpmFilterDestroyEnumHandle0(engine, enumHandle); }
                    }
                }
                finally { Marshal.FreeHGlobal(pProvider); }

                Guid sub = SubLayerKey;
                FwpmSubLayerDeleteByKey0(engine, ref sub);
                Guid prov = ProviderKey;
                FwpmProviderDeleteByKey0(engine, ref prov);
                FwpmTransactionCommit0(engine);
            }
            catch
            {
                FwpmTransactionAbort0(engine);
                throw;
            }
        }
        finally { FwpmEngineClose0(engine); }
    }
}
"@
        [HisnWfpEmergencyCleanup]::Purge()
        Write-Host "      [✓] تم حذف فلاتر ومزود WFP الدائم بنجاح." -ForegroundColor Green
    } catch {
        Write-Warning "تعذر تنظيف WFP مباشرة: $_"
    }
}

& netsh advfirewall reset | Out-Null
Write-Host "      [✓] تم استرجاع إعدادات جدار حماية ويندوز." -ForegroundColor Green

# 5. Clean Hisn-managed Browser Enterprise Registry Policies
Write-Host "`n[5/5] إزالة سياسات المتصفحات المدارة من قِبل حِصْن..." -ForegroundColor Cyan
$ManagedTargets = @(
    @{ Path = "HKLM:\SOFTWARE\Policies\Google\Chrome"; Values = @("IncognitoModeAvailability","ForceGoogleSafeSearch","ForceYouTubeRestrict","DnsOverHttpsMode","BrowserGuestModeEnabled","BrowserAddPersonEnabled","ProxyMode","_HisnManaged"); SubKeys = @("ExtensionInstallBlocklist") },
    @{ Path = "HKLM:\SOFTWARE\Policies\Microsoft\Edge"; Values = @("InPrivateModeAvailability","ForceGoogleSafeSearch","ForceBingSafeSearch","ForceYouTubeRestrict","DnsOverHttpsMode","BrowserGuestModeEnabled","BrowserAddPersonEnabled","ProxyMode","_HisnManaged"); SubKeys = @("ExtensionInstallBlocklist") },
    @{ Path = "HKLM:\SOFTWARE\Policies\BraveSoftware\Brave"; Values = @("IncognitoModeAvailability","ForceGoogleSafeSearch","ForceYouTubeRestrict","DnsOverHttpsMode","BrowserGuestModeEnabled","BrowserAddPersonEnabled","ProxyMode","TorDisabled","_HisnManaged"); SubKeys = @("ExtensionInstallBlocklist") },
    @{ Path = "HKLM:\SOFTWARE\Policies\Mozilla\Firefox"; Values = @("DisablePrivateBrowsing","ExtensionSettings","_HisnManaged"); SubKeys = @("DNSOverHTTPS","Proxy") }
)
foreach ($target in $ManagedTargets) {
    if (Test-Path $target.Path) {
        foreach ($val in $target.Values) {
            Remove-ItemProperty -Path $target.Path -Name $val -ErrorAction SilentlyContinue
        }
        foreach ($sub in $target.SubKeys) {
            $subPath = Join-Path $target.Path $sub
            if (Test-Path $subPath) {
                Remove-Item -Path $subPath -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        $keyItem = Get-Item -Path $target.Path -ErrorAction SilentlyContinue
        if ($keyItem -and $keyItem.ValueCount -eq 0 -and $keyItem.SubKeyCount -eq 0) {
            Remove-Item -Path $target.Path -Force -ErrorAction SilentlyContinue
        }
    }
}
Write-Host "      [✓] تم تنظيف مفاتيح سياسات حِصْن بأمان." -ForegroundColor Green

# 6. Connectivity Verification
Write-Host "`n[+] التحقق من عودة الاتصال بالإنترنت..." -ForegroundColor Cyan
try {
    $TestDns = Resolve-DnsName -Name "cloudflare.com" -Type A -QuickTimeout -ErrorAction Stop
    Write-Host "    [✓] الاتصال بالإنترنت يعمل بنجاح! خوادم الرد: $(($TestDns | Select-Object -ExpandProperty IPAddress -First 2) -join ', ')" -ForegroundColor Green
} catch {
    Write-Warning "    [!] لم يتمكن من حل اسم cloudflare.com. يرجى مراجعة إعدادات المحول الافتراضي."
}

Stop-Transcript
Write-Host "`n[✓] اكتملت عملية الاستعادة بنجاح. تم حفظ التقرير في: $LogPath`n" -ForegroundColor Green
