#define AppName "DesktopOps Assistant"
#ifndef AppVersion
  #define AppVersion "202701011922 beta"
#endif
#ifndef FileVersion
  #define FileVersion "2027.01.01.1922"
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
MinVersion=10.0.17763
OutputDir=..\artifacts\dist
OutputBaseFilename=DesktopOps-Setup-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\DesktopOps.App\Assets\App\desktopops.ico
UninstallDisplayIcon={app}\DesktopOps.App.exe
DisableProgramGroupPage=yes
DisableDirPage=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"

[Files]
Source: "..\artifacts\dist\DesktopOps-Portable-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\DesktopOps Assistant"; Filename: "{app}\DesktopOps.App.exe"
Name: "{group}\卸载 DesktopOps"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DesktopOps Assistant"; Filename: "{app}\DesktopOps.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DesktopOps.App.exe"; Description: "启动 {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
// Inno 默认“浏览文件夹”框未启用 BIF_NEWDIALOGSTYLE，左下角没有“新建文件夹”按钮，
// 用户只能先去资源管理器建目录。这里接管目标位置页的“浏览”按钮，改用带新建
// 文件夹能力的 Shell 浏览框（$50 = BIF_NEWDIALOGSTYLE | BIF_EDITBOX），选完回填路径。
const
  BIF_USENEWUI = $50;

procedure DirBrowseOnClick(Sender: TObject);
var
  Shell: Variant;
  Folder: Variant;
  SelectedPath: string;
begin
  Shell := CreateOleObject('Shell.Application');
  Folder := Shell.BrowseForFolder(0, '浏览文件夹', BIF_USENEWUI, WizardForm.DirEdit.Text);
  if VarIsEmpty(Folder) or VarIsNull(Folder) then
    Exit;
  SelectedPath := Folder.Self.Path;
  if SelectedPath <> '' then
    WizardForm.DirEdit.Text := SelectedPath;
end;

procedure InitializeWizard();
begin
  WizardForm.DirBrowseButton.OnClick := @DirBrowseOnClick;
end;
