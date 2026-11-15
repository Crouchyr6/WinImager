; Installer für WinImager ISO Builder (Inno Setup 6). Wird von der Pipeline gebaut:
;   ISCC.exe /DAppVersion=1.0.3 /DSourceDir=..\dist\WinImager /DOutputDir=..\dist installer\WinImager.iss
; Arbeitsdaten (work, logs, output, input, Presets) liegen nach der Installation unter Dokumente\WinImager,
; der Programmordner bleibt unverändert (Kennzeichen: installed.flag).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\WinImager"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6F4C1E2A-8B7D-4E3F-9A21-5C0D7B3E9F14}
AppName=WinImager ISO Builder
AppVersion={#AppVersion}
AppVerName=WinImager ISO Builder {#AppVersion}
AppPublisher=WinImager contributors
AppPublisherURL=https://github.com/Crouchyr6/WinImager
AppSupportURL=https://github.com/Crouchyr6/WinImager/issues
AppUpdatesURL=https://github.com/Crouchyr6/WinImager/releases
DefaultDirName={autopf}\WinImager
DefaultGroupName=WinImager
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=WinImager-Setup-{#AppVersion}
SetupIconFile=..\cs\src\WinImager.Gui\Assets\app.ico
UninstallDisplayIcon={app}\WinImagerBuilder.exe
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[INI]
; Kennzeichen für die installierte Version (Daten unter Dokumente\WinImager statt im Programmordner)
Filename: "{app}\installed.flag"; Section: "WinImager"; Key: "installed"; String: "1"

[Icons]
Name: "{group}\WinImager ISO Builder"; Filename: "{app}\WinImagerBuilder.exe"
Name: "{group}\Arbeitsordner (Dokumente\WinImager)"; Filename: "{userdocs}\WinImager"
Name: "{autodesktop}\WinImager ISO Builder"; Filename: "{app}\WinImagerBuilder.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WinImagerBuilder.exe"; Description: "{cm:LaunchProgram,WinImager ISO Builder}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallDelete]
Type: files; Name: "{app}\installed.flag"
; Dokumente\WinImager (ISOs, Logs, Presets) bleibt bei der Deinstallation absichtlich erhalten.
