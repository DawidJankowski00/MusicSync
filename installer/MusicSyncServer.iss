; MusicSync Server - Windows Installer (Inno Setup 6)
;
; Build:   installer\build-installer.ps1
; Output:  installer\dist\MusicSync-Server-Setup.exe
;
; Targets a single Windows 10/11 x64 machine. Installs the self-contained PcTray app into Program Files,
; adds Windows Firewall rules scoped to this executable, configures autostart for the installing user,
; and launches Configuration after setup finishes.
;
; Version can be supplied via ISCC /DAppVersion=x.y.z (defaults to 0.0.0 for local builds).
;
; In-app update: the tray app runs this setup with /SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1 and exits.
; In that mode the autostart entry is left exactly as the user set it (also when changed in the tray menu), the
; firewall rules are replaced as in every upgrade, the configuration in %APPDATA% and the tools in %LOCALAPPDATA%
; are not touched, and the app is started again with --updated when setup is done.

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
; English is listed first as the default fallback; Polish is used automatically on Polish Windows.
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
english.StatusFirewallTcp=Adding Windows Firewall rule for the server port...
polish.StatusFirewallTcp=Dodawanie reguły zapory dla portu serwera...
english.StatusFirewallUdp=Adding Windows Firewall rule for UDP 5223...
polish.StatusFirewallUdp=Dodawanie reguły zapory UDP 5223...
english.FirewallTcpDescription=MusicSync Server - API for phone
polish.FirewallTcpDescription=MusicSync Server - API dla telefonu
english.FirewallUdpDescription=MusicSync Server - local network discovery
polish.FirewallUdpDescription=MusicSync Server - wyszukiwanie w sieci lokalnej
english.FirstRunFailed=The app was installed, but configuration could not be prepared for your user profile.%nStart MusicSync Server from the Start menu and configure your access key in the window.%n%nIf Setup was launched directly as Administrator, run it again from your regular user account.
polish.FirstRunFailed=Program został zainstalowany, ale nie udało się przygotować konfiguracji dla Twojego profilu.%nUruchom MusicSync Server z menu Start i ustaw klucz w oknie konfiguracji.%n%nJeśli instalator został uruchomiony bezpośrednio jako administrator, uruchom go ponownie z konta użytkownika.
english.UninstallDeleteDataPrompt=Also remove configuration (API key) and downloaded files?%n%nFolders:%n%1%n%2%n%nChoose No if you want to keep your key and downloads for reinstalling.
polish.UninstallDeleteDataPrompt=Usunąć także konfigurację (klucz API) i pobrane pliki?%n%nFoldery:%n%1%n%2%n%nWybierz Nie, jeśli chcesz zachować klucz i pobrania do ponownej instalacji.

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:TaskGroupStart}"
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:TaskGroupShortcuts}"; Flags: unchecked

[Files]
; Self-contained PcTray publish (dotnet publish -r win-x64 --self-contained). Exclude local secrets
; and any tools directory; tools are downloaded to %LOCALAPPDATA%\MusicSync\tools at runtime.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "appsettings.Local.json,secrets.json,*.keystore,*.jks,tools\*"
Source: "MusicSyncServer.FirstRun.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\MusicSync Server"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Comment: "{cm:IconComment}"
Name: "{autodesktop}\MusicSync Server"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; Old rules with the same names are deleted in [Code] before install so upgrades never leave duplicates.
; Program-scoped inbound TCP (API, on the port from the user's settings, 5222 by default) and UDP 5223 (LAN discovery)
; rules across Private and Public profiles, restricted to LocalSubnet (same local network, never open to the public
; internet). The tray app replaces the TCP rule itself when the port is changed (FirewallRule.cs: same name and scope).
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""MusicSync Server (TCP)"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes profile=private,public protocol=TCP localport={code:GetServerPort} remoteip=LocalSubnet description=""{cm:FirewallTcpDescription}"""; Flags: runhidden; StatusMsg: "{cm:StatusFirewallTcp}"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""MusicSync Server (UDP 5223)"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes profile=private,public protocol=UDP localport=5223 remoteip=LocalSubnet description=""{cm:FirewallUdpDescription}"""; Flags: runhidden; StatusMsg: "{cm:StatusFirewallUdp}"
; After an in-app update (/UPDATE=1) start the app again for the user who ran it, quietly like at sign-in.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--updated"; WorkingDir: "{app}"; Flags: nowait runasoriginaluser; Check: IsUpdateFromApp

[Code]
const
  RunValueName = 'MusicSyncServer';
  AutostartArgument = '--autostart';
  DefaultServerPort = 5222;

var
  ServerPort: Integer;

// True when the tray app started this setup for an in-app update (/UPDATE=1).
function IsUpdateFromApp(): Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

procedure RunAndIgnore(const Filename, Params: String);
var
  ResultCode: Integer;
begin
  if not Exec(Filename, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('Could not run: ' + Filename + ' ' + Params);
end;

procedure DeleteFirewallRule(const RuleName: String);
begin
  RunAndIgnore(
    ExpandConstant('{sys}\netsh.exe'),
    'advfirewall firewall delete rule name="' + RuleName + '"');
end;

// The rule "(TCP 5222)" was created by versions up to 1.4.0.
procedure DeleteFirewallRules();
begin
  DeleteFirewallRule('MusicSync Server (TCP 5222)');
  DeleteFirewallRule('MusicSync Server (TCP)');
  DeleteFirewallRule('MusicSync Server (UDP 5223)');
end;

procedure DeleteAutostart();
begin
  RunAndIgnore(
    ExpandConstant('{sys}\reg.exe'),
    'delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "' + RunValueName + '" /f');
end;

// The server port from the settings of the user who started Setup (they may differ from the administrator who approved
// it). The script returns 100000 + port as its exit code; without settings, or when anything fails, the port is 5222.
function GetServerPort(Param: String): String;
var
  ResultCode: Integer;
begin
  if ServerPort = 0 then
  begin
    ServerPort := DefaultServerPort;
    try
      if ExecAsOriginalUser(
        ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
        ExpandConstant('{app}\MusicSyncServer.FirstRun.ps1') + '"' +
        ' -ExecutablePath "' + ExpandConstant('{app}\{#MyAppExeName}') + '" -GetPort',
        ExpandConstant('{app}'),
        SW_HIDE,
        ewWaitUntilTerminated,
        ResultCode) and (ResultCode > 100000) and (ResultCode <= 165535) then
        ServerPort := ResultCode - 100000;
    except
      Log('Could not read the server port: ' + GetExceptionMessage);
    end;

    Log('Firewall rule for server port ' + IntToStr(ServerPort) + '.');
  end;

  Result := IntToStr(ServerPort);
end;

// Runs the first-run script under the user account that started Setup. ExecAsOriginalUser matches
// [Run] runasoriginaluser so HKCU autostart and %APPDATA% settings land in the user's profile.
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

  // An in-app update keeps the user's current autostart choice; the [Run] entry starts the app again.
  if IsUpdateFromApp then
    Launch := '0';

  Params :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{app}\MusicSyncServer.FirstRun.ps1') + '"' +
    ' -ExecutablePath "' + ExpandConstant('{app}\{#MyAppExeName}') + '"' +
    ' -Autostart ' + Autostart +
    ' -RunValueName ' + RunValueName +
    ' -AutostartArgument ' + AutostartArgument +
    ' -Launch ' + Launch +
    ' -Language ' + ActiveLanguage;

  if IsUpdateFromApp then
    Params := Params + ' -SkipAutostart';

  try
    Result := ExecAsOriginalUser(
      ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      Params,
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode);
  except
    Log('Exception running first-run script: ' + GetExceptionMessage);
    Result := False;
    ResultCode := -1;
  end;

  if Result and (ResultCode <> 0) then
  begin
    Log('First-run script exited with code ' + IntToStr(ResultCode) + '.');
    Result := False;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    // On upgrade, remove prior rules before adding updated ones to avoid duplicates.
    DeleteFirewallRules();
  end;

  if CurStep = ssDone then
  begin
    if not RunFirstRunScript() then
    begin
      Log('Could not generate initial configuration or set autostart.');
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
    Log('Removing user configuration: ' + DataDir);
    DelTree(DataDir, True, True, True);
  end;

  DataDir := ExpandConstant('{localappdata}\MusicSync');
  if DirExists(DataDir) then
  begin
    Log('Removing user data (downloads, logs, tools): ' + DataDir);
    DelTree(DataDir, True, True, True);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Answer: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Remove firewall rules and autostart even if the user chooses to keep configuration/files.
    DeleteFirewallRules();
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
