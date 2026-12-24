#define AppName "DesktopOps Assistant"
#ifndef AppVersion
  #define AppVersion "202612201740 beta"
#endif
#ifndef FileVersion
  #define FileVersion "2026.12.20.1740"
#endif

[Setup]
AppId={{5A6E2F3C-7B14-4D2A-9C3E-8F1B6D4A2E90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#FileVersion}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#FileVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\DesktopOps
DefaultGroupName=DesktopOps
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.10240
OutputDir=..\artifacts\dist
OutputBaseFilename=DesktopOps-Setup-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\DesktopOps.App.exe
DisableProgramGroupPage=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "..\artifacts\dist\DesktopOps-Portable-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\DesktopOps Assistant"; Filename: "{app}\DesktopOps.App.exe"
Name: "{group}\Uninstall DesktopOps"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DesktopOps Assistant"; Filename: "{app}\DesktopOps.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DesktopOps.App.exe"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser
