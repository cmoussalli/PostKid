; PostKid – Windows setup (Inno Setup 6). Build it with installer\build.ps1, which publishes the app
; and passes AppVersion / PublishDir / IconFile on the command line.

#ifndef AppVersion
  #define AppVersion "1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif
#ifndef IconFile
  #define IconFile "..\src\PostKid.App\Resources\AppIcon\appicon.ico"
#endif

#define AppName "PostKid"
#define AppExe "PostKid.App.exe"
#define AppPublisher "PostKid"
; The postkid CLI / MCP server: one self-contained file installed next to {#AppExe}.
#define CliExe "postkid.exe"
#ifndef CliFile
  #define CliFile PublishDir + "\" + CliExe
#endif
#if !FileExists(CliFile)
  #error postkid.exe not found - build the setup with installer\build.ps1 (or pass /DCliFile=<path to postkid.exe>)
#endif

[Setup]
; Never change AppId: it is how upgrades and the uninstaller find an existing installation.
AppId={{1465774A-5167-4670-94A2-D41B4FF458B0}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

; Per-user install by default (no admin prompt); the first page offers "install for all users" too.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes

; The app is x64 and needs Windows 10 1809 or later (same minimum as the MAUI project).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
; PostKid branding (design\logo\export.ps1 renders these). Setup picks the size closest to the DPI.
WizardImageFile=assets\wizard-large-100.png,assets\wizard-large-150.png,assets\wizard-large-200.png
WizardSmallImageFile=assets\wizard-small-100.png,assets\wizard-small-150.png,assets\wizard-small-200.png
Compression=lzma2/max
SolidCompression=yes
ChangesAssociations=yes
ChangesEnvironment=yes
CloseApplications=yes
RestartApplications=no

OutputDir=..\artifacts\installer
OutputBaseFilename=PostKid-Setup-{#AppVersion}-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "assocpostkid"; Description: "Open .postkid workspace files with {#AppName}"; GroupDescription: "File associations:"
Name: "addtopath"; Description: "Add the postkid command (CLI and MCP server for AI assistants) to PATH"; GroupDescription: "Command line:"

[Files]
; The desktop app ({#AppExe} and its runtime files)...
Source: "{#PublishDir}\*"; Excludes: "{#CliExe}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; ...and the CLI / MCP server side by side with it, in the same folder.
Source: "{#CliFile}"; DestDir: "{app}"; DestName: "{#CliExe}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; .postkid → PostKid.Workspace (HKCU for a per-user install, HKLM for all users). Removed on uninstall.
; (Uninstall walks these entries bottom-up, so parent keys come first to be checked for emptiness last.)
Root: HKA; Subkey: "Software\Classes\.postkid"; Flags: uninsdeletekeyifempty; Tasks: assocpostkid
Root: HKA; Subkey: "Software\Classes\.postkid\OpenWithProgids"; ValueType: string; ValueName: "PostKid.Workspace"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: assocpostkid
Root: HKA; Subkey: "Software\Classes\PostKid.Workspace"; ValueType: string; ValueName: ""; ValueData: "PostKid workspace"; Flags: uninsdeletekey; Tasks: assocpostkid
Root: HKA; Subkey: "Software\Classes\PostKid.Workspace\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assocpostkid
Root: HKA; Subkey: "Software\Classes\PostKid.Workspace\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocpostkid
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".postkid"; ValueData: ""; Flags: uninsdeletekey
; {app} on PATH so `postkid` works in any terminal: the user PATH for a per-user install, the system PATH for all users.
; Added once (NeedsAddPath); the uninstaller takes it out again (CurUninstallStepChanged below).
Root: HKCU; Subkey: "Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}"; Tasks: addtopath; Check: (not IsAdminInstallMode) and NeedsAddPath(ExpandConstant('{app}'))
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\Session Manager\Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}"; Tasks: addtopath; Check: IsAdminInstallMode and NeedsAddPath(ExpandConstant('{app}'))

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Workspaces (%LOCALAPPDATA%\PostKid\...) and any .postkid files the user created are user data:
; the uninstaller deliberately leaves them alone.

[Code]
function EnvRoot: Integer;
begin
  if IsAdminInstallMode then
    Result := HKEY_LOCAL_MACHINE
  else
    Result := HKEY_CURRENT_USER;
end;

function EnvKey: String;
begin
  if IsAdminInstallMode then
    Result := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
  else
    Result := 'Environment';
end;

// True when Dir is not on the PATH yet (case-insensitive, whole entries only).
function NeedsAddPath(Dir: String): Boolean;
var
  Paths: String;
begin
  if not RegQueryStringValue(EnvRoot, EnvKey, 'Path', Paths) then
    Result := True
  else
    Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Paths) + ';') = 0;
end;

procedure RemoveFromPath(Dir: String);
var
  Paths, Padded: String;
  P: Integer;
begin
  if not RegQueryStringValue(EnvRoot, EnvKey, 'Path', Paths) then
    exit;
  Padded := ';' + Paths + ';';
  P := Pos(';' + Uppercase(Dir) + ';', Uppercase(Padded));
  if P = 0 then
    exit;
  Delete(Padded, P, Length(Dir) + 1);
  RegWriteExpandStringValue(EnvRoot, EnvKey, 'Path', Copy(Padded, 2, Length(Padded) - 2));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveFromPath(ExpandConstant('{app}'));
end;
