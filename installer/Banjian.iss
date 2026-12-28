#if VER < EncodeVer(7, 1, 0)
  #error Inno Setup 7.1.0 or later is required.
#endif
#define ProductId "NovarkPower.Banjian.Machine"
#define MainExe "Banjian.App.exe"

[Setup]
AppId={#ProductId}
AppName=Banjian
AppVersion={#AppDisplayVersion}
AppVerName=Banjian {#AppDisplayVersion}
AppPublisher=Novark Power
VersionInfoCompany=Novark Power
VersionInfoProductName=Banjian
VersionInfoProductVersion={#AppFileVersion}
VersionInfoProductTextVersion={#AppDisplayVersion}
VersionInfoVersion={#AppFileVersion}
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
DefaultDirName={autopf}\Banjian
DisableDirPage=yes
UsePreviousAppDir=no
DefaultGroupName=Banjian
DisableProgramGroupPage=yes
DisableWelcomePage=yes
CloseApplications=no
RestartApplications=no
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
WizardStyle=modern dynamic
UninstallDisplayName=Banjian
UninstallDisplayIcon={app}\{#MainExe}
OutputDir={#OutputRoot}
OutputBaseFilename=Banjian-{#AppDisplayVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
#ifdef AppIcon
SetupIconFile={#AppIcon}
#endif
#ifdef SignedSetup
SignTool=BanjianPublisher
SignedUninstaller=yes
SignedUninstallerDir={#SignedUninstallerCache}
#endif

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PackageRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Icons]
Name: "{commonprograms}\Banjian"; Filename: "{app}\{#MainExe}"; WorkingDir: "{app}"; Comment: "{cm:ShortcutComment}"
Name: "{commondesktop}\Banjian"; Filename: "{app}\{#MainExe}"; WorkingDir: "{app}"; Comment: "{cm:ShortcutComment}"; Tasks: desktopicon

[Registry]
Root: HKLM64; Subkey: "Software\Banjian\Installer"; ValueType: dword; ValueName: "SchoolAccessProvisioningVersion"; ValueData: "1"; Flags: uninsdeletevalue

[CustomMessages]
chinesesimplified.SchoolPending=班笺已安装，学校设置尚未完成。请打开班笺核对学校连接，或联系学校管理员。
english.SchoolPending=Banjian is installed. School setup is incomplete. Check the school connection in Banjian or contact your administrator.
chinesesimplified.ShortcutComment=班笺作业板
chinesesimplified.Busy=请在所有 Windows 会话中关闭班笺（包括自习内打开的班笺），并关闭其他班笺安装或卸载窗口，再重试。安装程序不会关闭正在运行的班笺。
chinesesimplified.UnsafeTarget=班笺安装位置与机器上的产品登记不符，或目录中已有未登记的文件，未更改应用文件。
chinesesimplified.UnknownVersion=无法核对现有班笺文件版本。请先从 Windows 设置卸载原安装。班笺的用户资料会保留。
chinesesimplified.Downgrade=已安装更新版本，本次未更改应用文件。管理员确认回退后，可使用 /ALLOWDOWNGRADE 启动本安装程序。
english.ShortcutComment=Banjian classroom homework board
english.Busy=Close Banjian in all Windows sessions, including any study companion windows, and close any other Banjian setup or uninstall window. Setup will leave running Banjian windows open.
english.UnsafeTarget=This is not the registered machine-wide Banjian folder, or it contains unregistered files. Application files were not changed.
english.UnknownVersion=The installed Banjian file version cannot be verified. Uninstall it from Windows Settings first. Banjian user data is retained.
english.Downgrade=A newer version is installed. Application files were not changed. An administrator can explicitly start this setup with /ALLOWDOWNGRADE after reviewing rollback.

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#ProductId}_is1';
  LockName = 'Global\NovarkPower.Banjian.Setup';
  InvalidHandle = -1;
  InvalidAttributes = $FFFFFFFF;
  ReparsePoint = $400;
  AlreadyExists = 183;

var
  Maintenance: THandle;
  SchoolPending: Boolean;

function CreateFileW(FileName: string; Access, Share: Cardinal; Security: NativeUInt;
  Creation, Flags: Cardinal; TemplateFile: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function CreateMutexW(Security: NativeUInt; InitialOwner: Boolean; Name: string): THandle;
  external 'CreateMutexW@kernel32.dll stdcall';
function GetLastError: Cardinal;
  external 'GetLastError@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GetFileAttributesW(FileName: string): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsRedirected(const Path: string): Boolean;
var
  Attributes: Cardinal;
begin
  Attributes := GetFileAttributesW(Path);
  Result := (Attributes <> InvalidAttributes) and ((Attributes and ReparsePoint) <> 0);
end;

function OwnTarget: Boolean;
var
  Parent, Target: string;
begin
  Parent := RemoveBackslashUnlessRoot(ExpandConstant('{autopf}'));
  Target := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := (CompareText(Target, AddBackslash(Parent) + 'Banjian') = 0) and
    not IsRedirected(Parent) and not IsRedirected(Target) and not FileExists(Target);
end;

function ContainsFiles(const Directory: string): Boolean;
var
  Search: TFindRec;
begin
  Result := False;
  if not FindFirst(AddBackslash(Directory) + '*', Search) then
    Exit;
  try
    repeat
      Result := (Search.Name <> '.') and (Search.Name <> '..');
    until Result or not FindNext(Search);
  finally
    FindClose(Search);
  end;
end;

function RegisteredPathMatches(const Target: string): Boolean;
var
  Registered: string;
begin
  Result := RegQueryStringValue(HKLM64, UninstallKey, 'Inno Setup: App Path', Registered) and
    (CompareText(RemoveBackslashUnlessRoot(Registered), Target) = 0);
end;

function LockMaintenance: Boolean;
var
  Status: Cardinal;
begin
  if Maintenance <> 0 then begin
    Result := True;
    Exit;
  end;
  Maintenance := CreateMutexW(0, False, LockName);
  Status := GetLastError;
  Result := (Maintenance <> 0) and (Status <> AlreadyExists);
  if not Result and (Maintenance <> 0) then begin
    CloseHandle(Maintenance);
    Maintenance := 0;
  end;
end;

procedure UnlockMaintenance;
begin
  if Maintenance <> 0 then begin
    CloseHandle(Maintenance);
    Maintenance := 0;
  end;
end;

function FileAvailable(const Path: string): Boolean;
var
  Handle: THandle;
begin
  Result := not FileExists(Path);
  if Result then
    Exit;
  { The EXE or managed DLL can be mapped by either the ordinary board or the study companion. }
  Handle := CreateFileW(Path, $40000000, 0, 0, 3, $00200000, 0);
  Result := Handle <> THandle(InvalidHandle);
  if Result then
    CloseHandle(Handle);
end;

function CheckInstalledFiles(const Target: string): string;
var
  Files: TArrayOfString;
  Path: string;
  I: Integer;
begin
  Files := ['{#MainExe}', 'Banjian.App.dll', 'Banjian.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll'];
  Result := '';
  for I := 0 to GetArrayLength(Files) - 1 do begin
    Path := AddBackslash(Target) + Files[I];
    if IsRedirected(Path) then
      Result := CustomMessage('UnsafeTarget')
    else if not FileAvailable(Path) then
      Result := CustomMessage('Busy');
    if Result <> '' then
      Exit;
  end;
end;

function ExplicitDowngrade: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/ALLOWDOWNGRADE') = 0 then
      Result := True;
end;

function CheckInstall: string;
var
  Target, InstalledExe: string;
  Current, Incoming: Int64;
begin
  Target := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := '';
  if not RegKeyExists(HKLM64, UninstallKey) then begin
    if ContainsFiles(Target) then
      Result := CustomMessage('UnsafeTarget');
    Exit;
  end;
  if not RegisteredPathMatches(Target) then begin
    Result := CustomMessage('UnsafeTarget');
    Exit;
  end;
  Result := CheckInstalledFiles(Target);
  if Result <> '' then
    Exit;
  InstalledExe := AddBackslash(Target) + '{#MainExe}';
  if not GetPackedVersion(InstalledExe, Current) or not StrToVersion('{#AppFileVersion}', Incoming) then
    Result := CustomMessage('UnknownVersion')
  else if (ComparePackedVersion(Current, Incoming) > 0) and not ExplicitDowngrade then
    Result := CustomMessage('Downgrade');
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  if not OwnTarget then
    Result := CustomMessage('UnsafeTarget')
  else if not LockMaintenance then
    Result := CustomMessage('Busy')
  else begin
    Result := CheckInstall;
    if Result <> '' then
      UnlockMaintenance;
  end;
  if Result <> '' then
    Log(Result);
end;

procedure DeinitializeSetup;
begin
  UnlockMaintenance;
end;

function InitializeUninstall: Boolean;
var
  Target, Issue: string;
begin
  Target := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if not OwnTarget or not RegisteredPathMatches(Target) then
    Issue := CustomMessage('UnsafeTarget')
  else if not LockMaintenance then
    Issue := CustomMessage('Busy')
  else
    Issue := CheckInstalledFiles(Target);
  Result := Issue = '';
  if not Result then begin
    UnlockMaintenance;
    Log(Issue);
    if not UninstallSilent then
      MsgBox(Issue, mbError, MB_OK);
  end;
end;

procedure DeinitializeUninstall;
begin
  UnlockMaintenance;
end;

function DeliverSchoolAccess: Boolean;
var
  Preset: String;
  Index, ResultCode: Integer;
begin
  Preset := ExpandConstant('{param:NPSCHOOLACCESS|}');
  Result := Length(Preset) = 0;
  if Result or (Length(Preset) > 10923) then Exit;
  for Index := 1 to Length(Preset) do
    if Pos(Preset[Index], 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_') = 0 then Exit;
  if Exec(ExpandConstant('{app}\{#MainExe}'), '--provision-school-access ' + Preset,
          ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode = 0;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    SchoolPending := not DeliverSchoolAccess;
    if SchoolPending then
      Log('Banjian installed. School setup pending.');
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and SchoolPending then begin
    WizardForm.FinishedLabel.Caption := CustomMessage('SchoolPending');
    WizardForm.FinishedLabel.AdjustHeight;
  end;
end;
