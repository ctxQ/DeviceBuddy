#ifndef AppVersion
  #error Supply the version with build.ps1
#endif
#define AppExe "设备助手.exe"
#define Site "https://github.com/ctxQ/DeviceBuddy"

[Setup]
AppId={{BBC673A7-E055-45C9-A10C-53B090630390}
AppName=设备助手
AppVersion={#AppVersion}
AppPublisher=ctxQ
AppPublisherURL={#Site}
AppSupportURL={#Site}/issues
AppUpdatesURL={#Site}/releases/latest
VersionInfoVersion={#AppVersion}.0
DefaultDirName={localappdata}\Programs\DeviceBuddy
DefaultGroupName=设备助手
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
SetupIconFile=..\BthBuddy\app.ico
UninstallDisplayIcon={app}\{#AppExe}
AppMutex=Local\DeviceBuddy_SingleInstance
CloseApplications=no
RestartApplications=no
OutputDir=..\release\{#AppVersion}
OutputBaseFilename=DeviceBuddy-{#AppVersion}-win-x64-setup
Compression=lzma2/fast
SolidCompression=yes

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
Source: "..\release\{#AppVersion}\portable\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\{#AppVersion}\portable\使用说明.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\{#AppVersion}\portable\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\{#AppVersion}\portable\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\设备助手"; Filename: "{app}\{#AppExe}"
Name: "{group}\壁纸设置"; Filename: "{app}\{#AppExe}"; Parameters: "--wallpaper"
Name: "{group}\触摸板遥控"; Filename: "{app}\{#AppExe}"; Parameters: "--touchpad"
Name: "{group}\偏好设置"; Filename: "{app}\{#AppExe}"; Parameters: "--settings"
Name: "{autodesktop}\设备助手"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动设备助手"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, ProgramPath: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  ProgramPath := ExpandConstant('{app}\{#AppExe}');
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DeviceBuddy', Command) then
    if (CompareText(Command, '"' + ProgramPath + '"') = 0) or (CompareText(Command, ProgramPath) = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DeviceBuddy');
end;
