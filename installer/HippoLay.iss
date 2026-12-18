; HippoLay — Inno Setup 6 Script
; Produces: dist\Hippolay-Setup-<version>.exe

#define MyAppName "Hippolay"
#define MyAppVersion "2.12.2"
#define MyAppPublisher "HippoLay"
#define MyAppExeName "Hippolay.exe"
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
CloseApplications=no
RestartApplications=no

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
Filename: "{sys}\net.exe"; Parameters: "localgroup ""Performance Log Users"" ""{username}"" /add"; Flags: runhidden
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /F /TN ""HippoLayElevated"" /TR ""\""{app}\{#MyAppExeName}\"" --elevated-hop"" /SC ONCE /ST 00:00 /RL HIGHEST /IT"; Flags: runhidden
; Optional elevated startup scheduled task so UAC does not block auto-start
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /F /TN ""HippoLay"" /TR ""\""{app}\{#MyAppExeName}\"" --elevated-hop"" /SC ONLOGON /RL HIGHEST"; Flags: runhidden; Tasks: autostart
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; Terminate running overlay and remove logon scheduled task cleanly
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillOverlay"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""HippoLay"""; Flags: runhidden; RunOnceId: "DeleteStartupTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""HippoLayElevated"""; Flags: runhidden; RunOnceId: "DeleteElevatedTask"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\HippoLay"

[InstallDelete]
; Remove out-of-date binaries, sidecar DLLs, and duplicate per-user install locations
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.deps.json"
Type: files; Name: "{app}\*.runtimeconfig.json"
Type: filesandordirs; Name: "{autopf32}\Hippolay"
Type: filesandordirs; Name: "{localappdata}\Programs\Hippolay"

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
  AppDir, TargetExe, OldSlot: String;
  FindRec: TFindRec;
begin
  AppDir := ExpandConstant('{app}');
  TargetExe := AppDir + '\{#MyAppExeName}';

  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM SteamMetricsOverlay.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  if FindFirst(TargetExe + '.old*', FindRec) then
  begin
    try
      repeat
        DeleteFile(AppDir + '\' + FindRec.Name);
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;

  for I := 1 to 10 do
  begin
    if not FileExists(TargetExe) then Break;
    if DeleteFile(TargetExe) then Break;
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(250);
  end;

  if FileExists(TargetExe) then
  begin
    for I := 1 to 50 do
    begin
      OldSlot := TargetExe + '.old.' + IntToStr(I);
      DeleteFile(OldSlot);
      if not FileExists(OldSlot) then
      begin
        if RenameFile(TargetExe, OldSlot) then Break;
      end;
    end;
  end;

  Result := '';
end;
