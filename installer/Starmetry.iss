; Starmetry setup (Inno Setup 6). Build: installer\build-setup.bat
; Input: publish\win-x64\ (scripts/build.sh publish). Output: publish\setup\Starmetry-Setup-<version>.exe
;
; Per user, without administrator rights (PrivilegesRequired=lowest):
;   program  -> %LOCALAPPDATA%\Programs\Starmetry   ({autopf} without admin)
;   data     -> %LOCALAPPDATA%\Starmetry            (written by the app, removed on uninstall)
; No service, no firewall rule.
; Update: the app downloads this setup, checks its signature and runs it with /SILENT (UpdateInstall in Update.cs).

#ifndef MyAppVersion
  #error Pass the version: ISCC.exe /DMyAppVersion=0.22.0 Starmetry.iss
#endif
#define PublishDir "..\publish\win-x64"

[Setup]
; never change the AppId - it identifies the installation for updates and uninstall
AppId={{0BB3CAD4-F8EC-47B6-B787-7F269AE079EE}
AppName=Starmetry
AppVersion={#MyAppVersion}
AppVerName=Starmetry {#MyAppVersion}
AppPublisher=TirolaBua
AppPublisherURL=https://github.com/TirolaBua/Starmetry
AppSupportURL=https://github.com/TirolaBua/Starmetry
AppUpdatesURL=https://github.com/TirolaBua/Starmetry/releases
VersionInfoVersion={#MyAppVersion}
PrivilegesRequired=lowest
DefaultDirName={autopf}\Starmetry
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir=..\publish\setup
OutputBaseFilename=Starmetry-Setup-{#MyAppVersion}
SetupIconFile=..\src\ScTelemetrie.Web\starmetry.ico
UninstallDisplayIcon={app}\Starmetry.exe
UninstallDisplayName=Starmetry
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; the running app is stopped in [Code] (PrepareToInstall); the Restart Manager only closes services in /VERYSILENT
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
FinishedLabel=Starmetry is installed. If Windows asks whether Starmetry may use the network, allow it for private networks - otherwise your tablet cannot connect.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; leftovers of 0.21 and older (own setup and self-update); the data next to the exe stays,
; the app copies it to %LOCALAPPDATA%\Starmetry on its first start
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\update"
Type: filesandordirs; Name: "{app}\update-guard"
Type: files; Name: "{app}\*.old"
Type: files; Name: "{app}\*.bak"
Type: files; Name: "{app}\update-pending.json"
Type: files; Name: "{app}\update-result.json"
Type: files; Name: "{app}\update-guard.log"
Type: files; Name: "{app}\install.log"
Type: files; Name: "{app}\status.json"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[INI]
; install time for "Check local" (Settings): a local setup of the same version only counts as newer if it was built
; after this install. The app reads the modification time of install.ini (LocalSetup.InstallStampName in Update.cs).
Filename: "{app}\install.ini"; Section: "Setup"; Key: "InstalledAt"; String: "{code:InstallTime}"

[Icons]
Name: "{autoprograms}\Starmetry"; Filename: "{app}\Starmetry.exe"; WorkingDir: "{app}"; Comment: "Starmetry - Star Citizen telemetry on your tablet"; Flags: runminimized
Name: "{autodesktop}\Starmetry"; Filename: "{app}\Starmetry.exe"; WorkingDir: "{app}"; Comment: "Starmetry - Star Citizen telemetry on your tablet"; Tasks: desktopicon; Flags: runminimized

[Run]
; interactive setup: start and open the settings page (Star Citizen folder, QR code for the tablet)
Filename: "{app}\Starmetry.exe"; Parameters: "--installed"; WorkingDir: "{app}"; Description: "Start Starmetry"; Flags: postinstall nowait skipifsilent runminimized
; update (/SILENT): start the new version in the background, the page reconnects
Filename: "{app}\Starmetry.exe"; Parameters: "--server"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent runhidden

[UninstallDelete]
; uninstall removes everything, including settings, certificate and recordings (Alu, 04.12.2026)
Type: filesandordirs; Name: "{localappdata}\Starmetry"
Type: filesandordirs; Name: "{app}"

[Code]
const
  MutexName = 'Global\Starmetry-Server';
  DefaultPort = 5090;
  LegacyUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Starmetry';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';

{ "HttpPort": 5090 from a settings.json; 0 if not found }
function PortFromFile(const FileName: String): Integer;
var
  Json: AnsiString;
  S, Digits: String;
  P, I: Integer;
begin
  Result := 0;
  if not LoadStringFromFile(FileName, Json) then Exit;
  S := String(Json);
  P := Pos('"HttpPort"', S);
  if P = 0 then Exit;
  S := Copy(S, P + 10, 40);
  Digits := '';
  for I := 1 to Length(S) do
  begin
    if (S[I] >= '0') and (S[I] <= '9') then
      Digits := Digits + S[I]
    else if Digits <> '' then
      Break;
  end;
  Result := StrToIntDef(Digits, 0);
end;

function StarmetryPort(): Integer;
begin
  Result := PortFromFile(ExpandConstant('{localappdata}\Starmetry\settings.json'));
  if Result = 0 then Result := PortFromFile(ExpandConstant('{app}\settings.json'));
  if Result = 0 then Result := DefaultPort;
end;

{ Stops a running Starmetry: politely (/quit, only answered from this PC), then by force after 10 s. }
procedure StopStarmetry();
var
  Http: Variant;
  Waited, ResultCode: Integer;
begin
  if not CheckForMutexes(MutexName) then Exit;
  Log('Stopping the running Starmetry');
  try
    Http := CreateOleObject('WinHttp.WinHttpRequest.5.1');
    Http.SetTimeouts(2000, 2000, 2000, 3000);
    Http.Open('POST', 'http://localhost:' + IntToStr(StarmetryPort()) + '/quit', False);
    Http.Send('');
  except
    Log('Starmetry did not answer /quit');
  end;
  Waited := 0;
  while CheckForMutexes(MutexName) and (Waited < 10000) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
  if CheckForMutexes(MutexName) then
  begin
    Log('Starmetry still running - ending it');
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Starmetry.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1000);
  end;
end;

{ for [INI]: a new value on every install, so that install.ini is written each time }
function InstallTime(Param: String): String;
begin
  Result := GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopStarmetry();
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { 0.21 and older had their own entry in "Installed apps" - otherwise there would be two }
  if CurStep = ssInstall then
    RegDeleteKeyIncludingSubkeys(HKCU, LegacyUninstallKey);
end;

function InitializeUninstall(): Boolean;
begin
  StopStarmetry();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { "Start with Windows" (Settings -> Starmetry) }
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, RunKey, 'Starmetry');
    RegDeleteValue(HKCU, ApprovedKey, 'Starmetry');
  end;
end;
