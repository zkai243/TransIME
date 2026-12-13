; Inno Setup script for TransIME Windows x64 single-file installer
#define MyAppName "TransIME"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyEditionSuffix
  #define MyEditionSuffix ""
#endif
#define MyAppPublisher "TransIME Open Source"
#define MyAppExeName "TransIme.Host.exe"
#define SourceDir "..\release\TransIME-v" + MyAppVersion + MyEditionSuffix + "-win-x64"

[Setup]
AppId={{7F4B2C91-5E8A-4D3B-9C12-6A7E8F90B101}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=no
OutputDir=..\release
OutputBaseFilename=TransIME-Setup-v{#MyAppVersion}{#MyEditionSuffix}-win-x64
SetupIconFile=..\assets\transime.ico
UninstallDisplayIcon={app}\transime.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式 / Create a &desktop shortcut"; GroupDescription: "附加任务 / Additional shortcuts:"
Name: "startup"; Description: "开机静默启动 TransIME / Launch silently at Windows startup"; GroupDescription: "启动设置 / Startup:"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\TransImeTsf.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#SourceDir}\*"; Excludes: "TransImeTsf.dll"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\transime.ico"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\transime.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TransIME"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
; Auto-check .NET 8 Desktop Runtime and register Windows TSF IME DLL
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""if (-not (Test-Path '$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App\8.*') -and (Get-Command winget -ErrorAction SilentlyContinue)) {{ winget install --id Microsoft.DotNet.DesktopRuntime.8 --accept-package-agreements --accept-source-agreements --silent }"""; StatusMsg: "正在检查 .NET 8 桌面运行时 / Checking .NET 8 Desktop Runtime..."; Flags: runhidden waituntilterminated
Filename: "{sys}\regsvr32.exe"; Parameters: "/s ""{app}\TransImeTsf.dll"""; StatusMsg: "正在注册 TransIME 系统输入法 / Registering TransIME IME..."; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动 {#MyAppName} / Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/f /im {#MyAppExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "KillTransImeHost"
Filename: "{sys}\reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v TransIME /f"; Flags: runhidden waituntilterminated; RunOnceId: "CleanTransImeRunKey"
Filename: "{sys}\regsvr32.exe"; Parameters: "/u /s ""{app}\TransImeTsf.dll"""; Flags: runhidden waituntilterminated; RunOnceId: "UnregTransImeTsf"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/f /im {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  // Always relaunch background Host even when TransImeTsf.dll is queued for reboot replacement
  if CurStep = ssPostInstall then
  begin
    Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--minimized', ExpandConstant('{app}'), SW_HIDE, ewNoWait, ResultCode);
  end;
end;
