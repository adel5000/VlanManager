; Windows installer, built by tools/build-release.ps1. Needs Inno Setup 6.7 or later.
#ifndef Version
  #error Run tools/build-release.ps1, which passes Version, Source and Output.
#endif

[Setup]
; Windows recognises an installed copy by this ID, so it must never change.
AppId={{C6998983-67E2-49DC-9C25-04942B83EB6F}
AppName=VLAN Manager
AppVersion={#Version}
AppVerName=VLAN Manager {#Version}
AppPublisher=VLAN Manager contributors
AppCopyright=Copyright (c) 2026 VLAN Manager contributors
VersionInfoVersion={#Version}
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; The app runs as administrator, so it stays in a folder that only administrators can change.
DefaultDirName={autopf}\VlanManager
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
SetupIconFile=..\src\VlanManager.App\Assets\app.ico
UninstallDisplayIcon={app}\VlanManager.exe
UninstallDisplayName=VLAN Manager
WizardStyle=modern dynamic
WizardSmallImageFile=..\src\VlanManager.App\Assets\Square150x150Logo.scale-100.png
WizardSmallImageFileDynamicDark=..\src\VlanManager.App\Assets\Square150x150Logo.scale-100.png
Compression=lzma2/max
SolidCompression=yes
OutputDir={#Output}
OutputBaseFilename=VlanManager-{#Version}-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\VLAN Manager"; Filename: "{app}\VlanManager.exe"; IconFilename: "{app}\Assets\app.ico"
Name: "{autodesktop}\VLAN Manager"; Filename: "{app}\VlanManager.exe"; IconFilename: "{app}\Assets\app.ico"; Tasks: desktopicon

[Run]
; Setup is already elevated, so starting the app from here avoids a second prompt.
Filename: "{app}\VlanManager.exe"; Description: "{cm:LaunchProgram,VLAN Manager}"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
// Windows refuses write access to the file of a running program.
function IsRunning: Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if FileExists(ExpandConstant('{app}\VlanManager.exe')) then
  try
    Stream := TFileStream.Create(ExpandConstant('{app}\VlanManager.exe'), fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

// Removing files under a running app would leave half of them behind.
function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and IsRunning do
    Result := SuppressibleMsgBox(FmtMessage(SetupMessage(msgUninstallAppRunningError), ['VLAN Manager']), mbError, MB_OKCANCEL, IDCANCEL) = IDOK;
end;
