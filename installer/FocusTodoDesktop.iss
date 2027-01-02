#define AppExe "FocusTodo.Desktop.exe"
#define AppVersion GetVersionNumbersString(StageDir + "\" + AppExe)

[Setup]
AppId=lejoycoder.FocusTodo.Desktop
AppName=Focus Todo
AppVersion={#AppVersion}
AppPublisher=lejoycoder
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Focus Todo
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
DefaultDirName={localappdata}\FocusTodoDesktop
DisableProgramGroupPage=yes
UninstallDisplayName=Focus Todo
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\FocusTodo.Desktop\FocusTodo.ico
OutputBaseFilename=FocusTodoSetup
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
WizardStyle=modern

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Focus Todo"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"; AppUserModelID: "lejoycoder.FocusTodo.Desktop"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "FocusTodoDesktop"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动 Focus Todo"; Flags: nowait postinstall skipifsilent

Filename: "{app}\{#AppExe}"; Flags: nowait skipifnotsilent; Check: RelaunchRequested

[Code]
function RelaunchRequested: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Directory, Prefix: String;
  Request: THandle;
  I: Integer;
begin
  Result := '';
  if not FileExists(ExpandConstant('{app}\{#AppExe}')) then Exit;

  { Same key as SingleInstanceGuard. Never wake an instance or start an old executable. }
  Directory := Uppercase(ExpandConstant('{%USERPROFILE}\.orca\focus-todo'));
  Prefix := 'Local\FocusTodoDesktop_' + Uppercase(Copy(GetSHA256OfString(Utf8Encode(Directory)), 1, 16)) + '_';
  if not CheckForMutexes(Prefix + 'Mutex') then Exit;

  Result := '请在系统托盘中退出 Focus Todo，然后重试安装。';
  Request := OpenEvent(2, False, Prefix + 'Shutdown');  { EVENT_MODIFY_STATE }
  if Request = 0 then Exit;  { Older versions require a manual exit. }
  try
    if not SetEvent(Request) then Exit;
  finally
    CloseHandle(Request);
  end;

  { The primary releases the mutex after flushing settings and leaving the UI loop. }
  for I := 1 to 80 do
  begin
    Sleep(100);
    if not CheckForMutexes(Prefix + 'Mutex') then
    begin
      Result := '';
      Exit;
    end;
  end;
end;

function HasDesktopRuntime: Boolean;
var
  Root, Base: String;
  Entry: TFindRec;
  Patch: Integer;
begin
  Result := False;
  if not RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64',
      'InstallLocation', Root) or (Root = '') then
  begin
    Root := ExpandConstant('{commonpf64}\dotnet');
    if IsArm64 then Root := Root + '\x64';
  end;
  Base := AddBackslash(Root) + 'shared\Microsoft.WindowsDesktop.App\';
  if FindFirst(Base + '10.0.*', Entry) then
  try
    repeat
      Patch := StrToIntDef(Copy(Entry.Name, 6, Length(Entry.Name)), -1);
      if (Patch >= 0) and FileExists(Base + Entry.Name + '\WindowsBase.dll') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

const
  Url = 'https://dotnet.microsoft.com/download/dotnet/10.0';

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := HasDesktopRuntime;
  if not Result then
    if SuppressibleMsgBox('请先安装 .NET 10 Desktop Runtime (x64)，然后重新运行安装程序。' + #13#10 +
        Url + #13#10 + '打开微软官方下载页？', mbError, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', Url, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;
