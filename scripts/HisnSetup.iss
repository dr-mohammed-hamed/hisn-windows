; ==============================================================================
; Hisn for Windows («حِصْن») — Inno Setup 6 Single-File Installer Script
; Bundles dist\Hisn-Beta-win-x64 and invokes Install-Hisn.ps1 -Unattended
; ==============================================================================

#ifndef MyAppVersion
  #define MyAppVersion "1.0.10"
#endif
#ifndef DistDir
  #define DistDir "..\dist\Hisn-Beta-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{8F3B4E2A-9D1C-4A7E-B5F2-1C8E9A0D3F4B}
AppName=Hisn for Windows (حِصْن)
AppVersion={#MyAppVersion}
AppPublisher=Hisn Team
DefaultDirName={autopf}\Hisn
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=Hisn-Setup-v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
Uninstallable=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"

[Files]
Source: "{#DistDir}\*"; DestDir: "{tmp}\hisn_pkg"; Flags: ignoreversion recursesubdirs createallsubdirs deleteafterinstall

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  PowerShellPath: String;
  ScriptPath: String;
  Params: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    PowerShellPath := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
    ScriptPath := ExpandConstant('{tmp}\hisn_pkg\Install-Hisn.ps1');
    Params := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '" -Unattended';

    if not Exec(PowerShellPath, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      RaiseException('فشل تشغيل مثبت حِصْن (PowerShell).' + #13#10 + 'Failed to launch Hisn installer (PowerShell).');
    end;

    if ResultCode <> 0 then
    begin
      RaiseException(
        'فشل تثبيت حِصْن للويندوز (رمز الخروج: ' + IntToStr(ResultCode) + '). يرجى مراجعة السجلات أو التحقق من عدم وجود نسخة محصّنة نشطة.' + #13#10 +
        'Hisn for Windows installation failed (exit code: ' + IntToStr(ResultCode) + '). Please check logs or verify no active hardened installation is blocking overwrite.'
      );
    end;
  end;
end;
