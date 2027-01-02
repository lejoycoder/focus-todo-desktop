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

[Code]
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
