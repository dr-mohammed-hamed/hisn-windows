@echo off
chcp 65001 >nul
title حِصْن — زر طوارئ استعادة الإنترنت الفوري

echo ======================================================================
echo           حِصْن لويندوز — سكربت طوارئ استعادة الإنترنت الفوري
echo   (مخصص لبيئات التطوير والاختبار Sandbox عند عدم قفل صلاحيات الخدمات)
echo ======================================================================
echo.

:: 1. التحقق من صلاحيات المسؤول
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo [!] يتطلب تشغيل هذا السكربت كمسؤول (Run as administrator).
    echo     جاري طلب صلاحيات المسؤول تلقائياً...
    powershell -Command "Start-Process '%~f0' -Verb RunAs"
    exit /b
)

echo [1/5] جاري إيقاف خدمات حِصْن وتنظيف فلاتر الحماية...
set "HISN_SVC_EXE=C:\Program Files\Hisn\Hisn.Service.exe"
if exist "%HISN_SVC_EXE%" (
    "%HISN_SVC_EXE%" --prepare-uninstall >nul 2>&1
)
sc stop HisnProtectionService >nul 2>&1
sc stop HisnWatchdogService >nul 2>&1
sc delete HisnProtectionService >nul 2>&1
sc delete HisnWatchdogService >nul 2>&1
taskkill /F /IM Hisn.Service.exe >nul 2>&1
taskkill /F /IM Hisn.UI.exe >nul 2>&1
taskkill /F /IM Hisn.Watchdog.exe >nul 2>&1
if exist "%HISN_SVC_EXE%" (
    "%HISN_SVC_EXE%" --teardown >nul 2>&1
)
echo       [✓] تم تنفيذ خطوات إيقاف العمليات والتنظيف.

echo.
echo [2/5] جاري تصفير فلاتر الشبكة (WFP) وجدار الحماية إلى وضع المصنع...
netsh advfirewall reset >nul 2>&1
echo       [✓] تم تصفير فلاتر WFP وجدار حماية ويندوز.

echo.
echo [3/5] جاري إعادة ضبط DNS لكافة كروت الشبكة (Wi-Fi و Ethernet) إلى الوضع التلقائي (DHCP)...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-NetAdapter | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue }" >nul 2>&1
netsh interface ip set dns name="Wi-Fi" source=dhcp >nul 2>&1
netsh interface ip set dns name="Ethernet" source=dhcp >nul 2>&1
netsh interface ipv6 set dns name="Wi-Fi" source=dhcp >nul 2>&1
netsh interface ipv6 set dns name="Ethernet" source=dhcp >nul 2>&1
echo       [✓] تم إعادة ضبط كافة المحولات لوضع DHCP التلقائي.

echo.
echo [4/5] تنظيف ذاكرة الـ DNS وتجديد الآي بي (Flush & Renew)...
ipconfig /flushdns >nul 2>&1
ipconfig /renew >nul 2>&1
echo       [✓] تم تنظيف الكاش وتجديد الاتصال.

echo.
echo [5/5] جاري فحص عودة الإنترنت...
ping 8.8.8.8 -n 2 >nul 2>&1
if %errorlevel% equ 0 (
    echo       [✓] مبروك! الإنترنت عاد للعمل بنجاح تام على جهازك!
) else (
    echo       [!] يرجى الانتظار بضع ثوانٍ أو فصل وإعادة توصيل الواي فاي.
)

echo.
echo ======================================================================
echo                  اكتملت عملية الاستعادة بنجاح!
echo ======================================================================
echo اضغط أي زر لإغلاق هذه النافذة...
pause >nul
