; SteamMetricsOverlay — Inno Setup 6 Script
; Produces: dist\SteamMetricsOverlay-Setup-1.0.0.exe

#define MyAppName "Hippolay"
#define MyAppVersion "2.11.3"
#define MyAppPublisher "HippoLay"
#define MyAppExeName "Hippolay.exe"
#define MyAppMutex "Global\SteamMetricsOverlay_SingleInstance_Mutex"
#define PublishDir "..\publish\win-x64"

[Setup]
AppId={{8E92D3E1-64B5-4C9E-9A3B-2A7F9B14C810}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=Hippolay-Setup-{#MyAppVersion}
SetupIconFile=..\Assets\app.ico
WizardImageFile=..\Assets\wizard_banner.bmp
WizardSmallImageFile=..\Assets\wizard_small.bmp
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AppMutex={#MyAppMutex}
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start automatically when Windows logs in (no UAC prompt)"; GroupDescription: "Startup:"

[Files]
; Standalone single-file executable (plus any sidecar files if built non-single-file)
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\Assets\app.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion
Source: "..\Assets\wizard_showcase.bmp"; Flags: dontcopy
Source: "PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Install signed PawnIO driver silently if not present (enables CPU/Mobo temps on Windows 11 when WinRing0 is blocked)
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; Flags: runhidden waituntilterminated skipifdoesntexist; Check: not PawnIOInstalled
; Grant Performance Log Users + one-time elevated launch task so CPU temps & ETW FPS work with zero UAC prompts
Filename: "net.exe"; Parameters: "localgroup ""Performance Log Users"" ""{username}"" /add"; Flags: runhidden
Filename: "schtasks.exe"; Parameters: "/Create /F /TN ""HippoLayElevated"" /TR ""\""{app}\{#MyAppExeName}\"" --elevated-hop"" /SC ONCE /ST 00:00 /RL HIGHEST /IT"; Flags: runhidden
; Optional elevated startup scheduled task so UAC does not block auto-start
Filename: "schtasks.exe"; Parameters: "/Create /F /TN ""SteamMetricsOverlay"" /TR ""\""{app}\{#MyAppExeName}\"" --elevated-hop"" /SC ONLOGON /RL HIGHEST"; Flags: runhidden; Tasks: autostart
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; Terminate running overlay and remove logon scheduled task cleanly
Filename: "taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillOverlay"
Filename: "schtasks.exe"; Parameters: "/Delete /F /TN ""SteamMetricsOverlay"""; Flags: runhidden; RunOnceId: "DeleteStartupTask"
Filename: "schtasks.exe"; Parameters: "/Delete /F /TN ""HippoLayElevated"""; Flags: runhidden; RunOnceId: "DeleteElevatedTask"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\SteamMetricsOverlay"

[InstallDelete]
; Remove out-of-date/legacy binaries, sidecar DLLs, and previous install locations
Type: files; Name: "{app}\SteamMetricsOverlay.exe"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.deps.json"
Type: files; Name: "{app}\*.runtimeconfig.json"
Type: filesandordirs; Name: "{autopf}\SteamMetricsOverlay"
Type: filesandordirs; Name: "{autopf32}\SteamMetricsOverlay"
Type: filesandordirs; Name: "{autopf32}\Hippolay"
Type: filesandordirs; Name: "{localappdata}\Programs\Hippolay"
Type: filesandordirs; Name: "{localappdata}\Programs\SteamMetricsOverlay"
Type: filesandordirs; Name: "{userprograms}\SteamMetricsOverlay"
Type: filesandordirs; Name: "{commonprograms}\SteamMetricsOverlay"
Type: files; Name: "{userdesktop}\SteamMetricsOverlay.lnk"
Type: files; Name: "{commondesktop}\SteamMetricsOverlay.lnk"
Type: files; Name: "{userstartup}\SteamMetricsOverlay.lnk"
Type: files; Name: "{userstartup}\Hippolay.lnk"

[Code]
procedure InitializeWizard();
var
  ShowcasePage: TWizardPage;
  ShowcaseImg: TBitmapImage;
  DescLbl: TNewStaticText;
begin
  ShowcasePage := CreateCustomPage(wpWelcome, 'What HippoLay Offers', 'Lightweight gaming overlay, 2nd-screen dashboard, and custom crosshair.');
  ExtractTemporaryFile('wizard_showcase.bmp');

  ShowcaseImg := TBitmapImage.Create(ShowcasePage);
  ShowcaseImg.Parent := ShowcasePage.Surface;
  ShowcaseImg.Left := 0;
  ShowcaseImg.Top := 0;
  ShowcaseImg.Width := ScaleX(416);
  ShowcaseImg.Height := ScaleY(194);
  ShowcaseImg.Stretch := True;
  ShowcaseImg.Bitmap.LoadFromFile(ExpandConstant('{tmp}\wizard_showcase.bmp'));

  DescLbl := TNewStaticText.Create(ShowcasePage);
  DescLbl.Parent := ShowcasePage.Surface;
  DescLbl.Left := 0;
  DescLbl.Top := ShowcaseImg.Top + ShowcaseImg.Height + ScaleY(10);
  DescLbl.Width := ShowcasePage.SurfaceWidth;
  DescLbl.WordWrap := True;
  DescLbl.Caption := 'Zero kernel bloat by default, Day & Dark mode Dashboard, interactive 16:9 HUD preview, and 1-click remote updates.';
end;

function PawnIOInstalled(): Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO')
         or RegKeyExists(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO')
         or FileExists(ExpandConstant('{autopf}\PawnIO\PawnIO.sys'))
         or FileExists(ExpandConstant('{sys}\drivers\PawnIO.sys'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode, I: Integer;
  TargetExe: String;
begin
  Exec('taskkill.exe', '/F /T /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/F /T /IM SteamMetricsOverlay.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  TargetExe := ExpandConstant('{app}\{#MyAppExeName}');
  for I := 1 to 15 do
  begin
    if not FileExists(TargetExe) then Break;
    if DeleteFile(TargetExe) then Break;
    Sleep(300);
  end;
  Result := '';
end;
