; MusicSync Server - instalator Windows (Inno Setup 6)
;
; Budowanie:  installer\build-installer.ps1
; Wynik:      installer\dist\MusicSync-Server-Setup.exe
;
; Instalator jest przeznaczony dla jednego komputera z Windows 10/11 x64. Kopiuje samodzielną
; aplikację PcTray do Program Files, dodaje reguły zapory tylko dla tego programu, ustawia autostart
; w profilu użytkownika, który rozpoczął instalację, i po instalacji otwiera konfigurację.
;
; Wersję można podać przez ISCC /DAppVersion=x.y.z. Domyślnie 0.0.0 (build lokalny).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#define MyAppName "MusicSync Server"
#define MyAppExeName "MusicSyncServer.exe"
#define MyAppPublisher "MusicSync"
#define MyAppId "{{39B97B37-5260-40E5-9E10-32FE1E5CC3E3}"
#define SourceDir "build\app"
#define OutputDir "dist"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\MusicSync Server
DefaultGroupName=MusicSync
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=MusicSync-Server-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupLogging=yes
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
UsePreviousAppDir=yes
UsePreviousGroup=yes
CloseApplications=force
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=no

[Languages]
; Angielski jest językiem domyślnym (pierwszym na liście), polski włącza się na polskim Windows.
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[CustomMessages]
english.TaskAutostart=Start MusicSync Server when signing in to Windows
polish.TaskAutostart=Uruchamiaj MusicSync Server po zalogowaniu do Windows
english.TaskGroupStart=Startup:
polish.TaskGroupStart=Start:
english.TaskDesktopIcon=Create a desktop shortcut
polish.TaskDesktopIcon=Utwórz skrót na pulpicie
english.TaskGroupShortcuts=Additional shortcuts:
polish.TaskGroupShortcuts=Dodatkowe skróty:
english.IconComment=MusicSync Server - server for your phone
polish.IconComment=MusicSync Server - serwer dla telefonu
english.StatusFirewallTcp=Adding Windows Firewall rule for TCP 5222...
polish.StatusFirewallTcp=Dodawanie reguły zapory TCP 5222...
english.StatusFirewallUdp=Adding Windows Firewall rule for UDP 5223...
polish.StatusFirewallUdp=Dodawanie reguły zapory UDP 5223...
english.FirstRunFailed=The app was installed, but configuration could not be prepared for your user profile.%nStart MusicSync Server from the Start menu and configure your access key in the window.%n%nIf Setup was launched directly as Administrator, run it again from your regular user account.
polish.FirstRunFailed=Program został zainstalowany, ale nie udało się przygotować konfiguracji dla Twojego profilu.%nUruchom MusicSync Server z menu Start i ustaw klucz w oknie konfiguracji.%n%nJeśli instalator został uruchomiony bezpośrednio jako administrator, uruchom go ponownie z konta użytkownika.
english.UninstallDeleteDataPrompt=Also remove configuration (API key) and downloaded files?%n%nFolders:%n%1%n%2%n%nChoose No if you want to keep your key and downloads for reinstalling.
polish.UninstallDeleteDataPrompt=Usunąć także konfigurację (klucz API) i pobrane pliki?%n%nFoldery:%n%1%n%2%n%nWybierz Nie, jeśli chcesz zachować klucz i pobrania do ponownej instalacji.

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:TaskGroupStart}"
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:TaskGroupShortcuts}"; Flags: unchecked

[Files]
; Samodzielna publikacja PcTray (dotnet publish -r win-x64 --self-contained). Nie pakujemy lokalnych
; sekretów ani katalogu tools - narzędzia są pobierane do %LOCALAPPDATA%\MusicSync\tools.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "appsettings.Local.json,secrets.json,*.keystore,*.jks,tools\*"
Source: "MusicSyncServer.FirstRun.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\MusicSync Server"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Comment: "{cm:IconComment}"
Name: "{autodesktop}\MusicSync Server"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; Stare reguły o tych samych nazwach usuwa [Code] przed instalacją, żeby aktualizacja nie tworzyła duplikatów.
; Zapora tylko dla programu, przychodzące TCP 5222 (API) i UDP 5223 (wyszukiwanie w sieci lokalnej).
; Profile prywatny i publiczny, wyłącznie LocalSubnet - telefon z tej samej sieci, nie cały Internet.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""MusicSync Server (TCP 5222)"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes profile=private,public protocol=TCP localport=5222 remoteip=LocalSubnet description=""MusicSync Server - API dla telefonu"""; Flags: runhidden; StatusMsg: "{cm:StatusFirewallTcp}"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""MusicSync Server (UDP 5223)"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes profile=private,public protocol=UDP localport=5223 remoteip=LocalSubnet description=""MusicSync Server - wyszukiwanie w sieci lokalnej"""; Flags: runhidden; StatusMsg: "{cm:StatusFirewallUdp}"

[Code]
const
  RunValueName = 'MusicSyncServer';
  AutostartArgument = '--autostart';

procedure RunAndIgnore(const Filename, Params: String);
var
  ResultCode: Integer;
begin
  if not Exec(Filename, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('Nie udało się uruchomić: ' + Filename + ' ' + Params);
end;

procedure DeleteFirewallRule(const RuleName: String);
begin
  RunAndIgnore(
    ExpandConstant('{sys}\netsh.exe'),
    'advfirewall firewall delete rule name="' + RuleName + '"');
end;

procedure DeleteAutostart();
begin
  RunAndIgnore(
    ExpandConstant('{sys}\reg.exe'),
    'delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "' + RunValueName + '" /f');
end;

// Uruchamia skrypt jako użytkownika, który rozpoczął instalację. ExecAsOriginalUser jest odpowiednikiem
// flagi runasoriginaluser z sekcji [Run]: autostart trafia do właściwego HKCU, a klucz do właściwego %APPDATA%.
function RunFirstRunScript(): Boolean;
var
  Params: String;
  ResultCode: Integer;
  Autostart: String;
  Launch: String;
begin
  if WizardIsTaskSelected('autostart') then
    Autostart := '1'
  else
    Autostart := '0';

  if WizardSilent then
    Launch := '0'
  else
    Launch := '1';

  Params :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{app}\MusicSyncServer.FirstRun.ps1') + '"' +
    ' -ExecutablePath "' + ExpandConstant('{app}\{#MyAppExeName}') + '"' +
    ' -Autostart ' + Autostart +
    ' -RunValueName ' + RunValueName +
    ' -AutostartArgument ' + AutostartArgument +
    ' -Launch ' + Launch +
    ' -Language ' + ActiveLanguage;

  try
    Result := ExecAsOriginalUser(
      ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      Params,
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode);
  except
    Log('Wyjątek przy uruchamianiu skryptu pierwszego uruchomienia: ' + GetExceptionMessage);
    Result := False;
    ResultCode := -1;
  end;

  if Result and (ResultCode <> 0) then
  begin
    Log('Skrypt pierwszego uruchomienia zakończył się kodem ' + IntToStr(ResultCode) + '.');
    Result := False;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    // Aktualizacja: usuń stare reguły przed ponownym dodaniem, żeby nie było duplikatów.
    DeleteFirewallRule('MusicSync Server (TCP 5222)');
    DeleteFirewallRule('MusicSync Server (UDP 5223)');
  end;

  if CurStep = ssDone then
  begin
    if not RunFirstRunScript() then
    begin
      Log('Nie udało się wygenerować konfiguracji lub ustawić autostartu.');
      if not WizardSilent then
        MsgBox(CustomMessage('FirstRunFailed'), mbError, MB_OK);
    end;
  end;
end;

procedure DeleteMusicSyncUserData();
var
  DataDir: String;
begin
  DataDir := ExpandConstant('{userappdata}\MusicSync');
  if DirExists(DataDir) then
  begin
    Log('Usuwanie konfiguracji użytkownika: ' + DataDir);
    DelTree(DataDir, True, True, True);
  end;

  DataDir := ExpandConstant('{localappdata}\MusicSync');
  if DirExists(DataDir) then
  begin
    Log('Usuwanie plików użytkownika (pobrania, logi, narzędzia): ' + DataDir);
    DelTree(DataDir, True, True, True);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Answer: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Reguły zapory i autostart znikają także wtedy, gdy użytkownik zachowa dane.
    DeleteFirewallRule('MusicSync Server (TCP 5222)');
    DeleteFirewallRule('MusicSync Server (UDP 5223)');
    DeleteAutostart();
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    if UninstallSilent then
    begin
      if ExpandConstant('{param:DELETEUSERDATA|0}') = '1' then
        DeleteMusicSyncUserData();
    end
    else
    begin
      Answer := MsgBox(
        FmtMessage(CustomMessage('UninstallDeleteDataPrompt'), [
          ExpandConstant('{userappdata}\MusicSync'),
          ExpandConstant('{localappdata}\MusicSync')]),
        mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2);

      if Answer = IDYES then
        DeleteMusicSyncUserData();
    end;
  end;
end;
