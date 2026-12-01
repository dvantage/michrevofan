[Setup]
AppId=MichrevoFan
AppName=MichrevoFan
AppPublisher=Vladimir Dorogov
AppCopyright=Copyright © 2026 Vladimir Dorogov
AppVersion=1.0.0
DefaultDirName={autopf}\MichrevoFan
DisableDirPage=yes
DisableProgramGroupPage=yes
DirExistsWarning=no
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupMutex=Global\MichrevoFanSetup
CloseApplications=no
OutputDir=..\bin
OutputBaseFilename=MichrevoFan-Setup
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\fanctl.exe
WizardStyle=modern
SetupLogging=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\bin\fanctl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"

[Icons]
Name: "{commonprograms}\MichrevoFan"; Filename: "{sys}\schtasks.exe"; Parameters: "/run /tn ""MichrevoFan Show"""; IconFilename: "{app}\fanctl.exe"; Flags: runminimized

[Run]
Filename: "{sys}\schtasks.exe"; Parameters: "/run /tn ""MichrevoFan Show"""; Description: "Запустить MichrevoFan"; Flags: postinstall skipifsilent runascurrentuser runhidden

[Code]
function GetFileAttributeFlags(Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsReparsePoint(const Path: String): Boolean;
var
  Attributes: LongWord;
begin
  Attributes := GetFileAttributeFlags(Path);
  Result := (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0);
end;

function RunChecked(const FileName, Params, ErrorText: String): String;
var
  Code: Integer;
begin
  Result := '';
  if not Exec(FileName, Params, ExtractFileDir(FileName), SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := ErrorText + '. ' + SysErrorMessage(Code)
  else if Code <> 0 then
    Result := Format('%s. Код ошибки %d.', [ErrorText, Code]);
  if Result <> '' then
    Log(Result);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  AppDir, AppExe, DataDir: String;
begin
  AppDir := ExpandConstant('{app}');
  AppExe := AppDir + '\fanctl.exe';
  DataDir := ExpandConstant('{commonappdata}\MichrevoFan');
  if CompareText(AppDir, ExpandConstant('{autopf}\MichrevoFan')) <> 0 then
  begin
    Result := 'Установите MichrevoFan в стандартную папку Program Files.';
    Exit;
  end;
  if IsReparsePoint(AppDir) or IsReparsePoint(AppExe) or IsReparsePoint(DataDir) or
      IsReparsePoint(DataDir + '\fanctl.ini') or IsReparsePoint(DataDir + '\fanctl.log') then
  begin
    Result := 'Папка программы, файл настроек или журнал перенаправлены. Проверьте расположение файлов установки.';
    Exit;
  end;
  if not ForceDirectories(DataDir) then
  begin
    Result := 'Не удалось создать папку настроек MichrevoFan.';
    Exit;
  end;
  Result := RunChecked(ExpandConstant('{sys}\icacls.exe'),
    '"' + DataDir + '" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"',
    'Не удалось настроить права на папку MichrevoFan');
  if (Result = '') and FileExists(AppExe) then
    Result := RunChecked(AppExe, '--quit', 'Не удалось закрыть MichrevoFan перед обновлением');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorText: String;
begin
  if CurStep = ssPostInstall then
  begin
    ErrorText := RunChecked(ExpandConstant('{app}\fanctl.exe'), '--install-tasks',
      'Не удалось настроить задачи MichrevoFan в Планировщике');
    if ErrorText <> '' then
      RaiseException(ErrorText + #13#10 + ExpandConstant('Подробности в {commonappdata}\MichrevoFan\fanctl.log'));
  end;
end;

procedure CurUninstallStepChanged(CurStep: TUninstallStep);
var
  AppExe, ErrorText: String;
begin
  if CurStep <> usUninstall then
    Exit;
  AppExe := ExpandConstant('{app}\fanctl.exe');
  if not FileExists(AppExe) then
    Exit;

  ErrorText := RunChecked(AppExe, '--quit', 'Не удалось закрыть MichrevoFan перед удалением');
  if ErrorText <> '' then
    RaiseException(ErrorText);
  ErrorText := RunChecked(AppExe, '--set-auto', 'Не удалось подтвердить возврат управления вентилятором прошивке EC');
  if ErrorText <> '' then
    if SuppressibleMsgBox(ErrorText + #13#10 + 'Продолжить удаление?', mbConfirmation,
      MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then
      RaiseException(ErrorText);
  ErrorText := RunChecked(AppExe, '--remove-tasks', 'Не удалось удалить задачи MichrevoFan из Планировщика');
  if ErrorText <> '' then
    RaiseException(ErrorText);
end;
