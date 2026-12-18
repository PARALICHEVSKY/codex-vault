#ifdef TestBuild
  #define Suffix "MigrationTest"
  #define StartupKey "Software\CodexVaultMigrationTest"
#else
  #define Suffix ""
  #define StartupKey "Software\Microsoft\Windows\CurrentVersion\Run"
#endif
#define Title "Codex Vault" + Suffix
#define DataName "CodexAccounts" + Suffix
#define Instance "Local\CodexAccounts_v1" + Suffix

[Setup]
AppId=PARALICHEVSKY.CodexVault{#Suffix}
AppName={#Title}
AppVersion={#AppVersion}
AppPublisher=PARALICHEVSKY
AppPublisherURL=https://paralichevsky.ru/codex-vault.html
AppSupportURL=https://github.com/PARALICHEVSKY/codex-vault/issues
VersionInfoVersion={#AppVersion}.0
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={localappdata}\Programs\{#Title}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
WizardStyle=modern
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\CodexAccounts.exe
OutputBaseFilename=Codex-Vault-Setup-{#AppVersion}-win-x64
Compression=lzma2/normal
SolidCompression=yes
AppMutex={#Instance}
SetupMutex=Local\CodexVaultSetup{#Suffix}
CloseApplications=no
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
ru.WelcomeLabel2=Мастер установит Codex Vault {#AppVersion} для текущего пользователя Windows. Закройте Vault, в том числе в трее.%n%nЕсли вы уже пользовались Vault, мастер сохранит резервную копию данных и подключит ваши профили, настройки и историю. Старая папка останется на месте.%n%nПосле установки открывайте Vault из меню «Пуск».
en.WelcomeLabel2=Setup will install Codex Vault {#AppVersion} for this Windows user. Exit Vault, including the tray icon.%n%nSetup backs up existing data and keeps your profiles, settings and history in place. Your old folder stays intact.%n%nAfter installation, open Vault from the Start menu.

[CustomMessages]
ru.BackupError=Не удалось сохранить копию данных. Проверьте права доступа и свободное место. Установка остановлена.
en.BackupError=Could not back up your data. Check permissions and free space. Setup stopped.
ru.CloseVault=Закройте Codex Vault через значок в трее и повторите попытку.
en.CloseVault=Exit Codex Vault from the system tray and try again.
ru.InvalidDir=Установка возможна только в стандартную папку текущего пользователя.
en.InvalidDir=Use the default application folder for this Windows user.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#Title}"; Filename: "{app}\CodexAccounts.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#Title}"; Filename: "{app}\CodexAccounts.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "{#StartupKey}"; ValueType: string; ValueName: "{#DataName}"; ValueData: """{app}\CodexAccounts.exe"" --tray"; Check: HasStartup

#ifndef TestBuild
[Run]
Filename: "{app}\CodexAccounts.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,Codex Vault}"; Flags: postinstall nowait skipifsilent
#endif

[Code]
function HasStartup: Boolean;
var
  Value: String;
begin
  Result := RegQueryStringValue(HKCU, '{#StartupKey}', '{#DataName}', Value) and (Value <> '');
end;

function SaveExisting(Data, Backup, Name: String): Boolean;
begin
  Result := True;
  if FileExists(Data + Name) then
    Result := ForceDirectories(Backup) and CopyFile(Data + Name, Backup + '\' + Name, True);
end;

function SaveTimers(Data, Backup: String): Boolean;
var
  Found: TFindRec;
begin
  Result := True;
  if FindFirst(Data + 'timed-message-*.bin', Found) then
  try
    repeat
      if not SaveExisting(Data, Backup, Found.Name) then begin
        Result := False;
        Exit;
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Data, Backup: String;
begin
  Result := CustomMessage('InvalidDir');
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{localappdata}\Programs\{#Title}')) <> 0 then Exit;
  Result := CustomMessage('CloseVault');
  if CheckForMutexes('{#Instance}') then Exit;
  Data := ExpandConstant('{localappdata}\{#DataName}\');
  Backup := Data + 'Backups\BeforeSetup-{#AppVersion}-' + GetDateTimeString('yyyymmdd-hhnnss-zzz', '-', '-');
  Result := CustomMessage('BackupError');
  if not SaveExisting(Data, Backup, 'accounts.vault') then Exit;
  if not SaveExisting(Data, Backup, 'settings.json') then Exit;
  if not SaveExisting(Data, Backup, 'sharing.bin') then Exit;
  if not SaveExisting(Data, Backup, 'timed-message.bin') then Exit;
  if not SaveTimers(Data, Backup) then Exit;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if (CurUninstallStep = usUninstall) and RegQueryStringValue(HKCU, '{#StartupKey}', '{#DataName}', Value) then
    if CompareText(Value, ExpandConstant('"{app}\CodexAccounts.exe" --tray')) = 0 then
      RegDeleteValue(HKCU, '{#StartupKey}', '{#DataName}');
end;
