#define MyAppName "SmartWallpaper"
#define MyAppVersion "1.1.1"

[Setup]
AppId={{7E8DEB6D-0A16-48D7-9E73-46783A1C982D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=SmartWallpaper
DefaultDirName={localappdata}\Programs\SmartWallpaper
DisableDirPage=no
UsePreviousAppDir=yes
Uninstallable=yes
DefaultGroupName=SmartWallpaper
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64os
OutputDir=dist
OutputBaseFilename=SmartWallpaperSetup
UninstallDisplayName=SmartWallpaper
UninstallDisplayIcon={app}\SmartWallpaper.UI.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=SmartWallpaper.UI\Assets\SmartWallpaper.UI.ico

[Files]
Source: "dist\apps\*"; DestDir: "{app}"; Flags: ignoreversion; Excludes: "*.pdb"

[Icons]
Name: "{autoprograms}\SmartWallpaper"; Filename: "{app}\SmartWallpaper.UI.exe"; IconFilename: "{app}\SmartWallpaper.UI.exe"
Name: "{autoprograms}\Uninstall SmartWallpaper"; Filename: "{uninstallexe}"

[Code]
procedure InitializeWizard;
var
  AuthorLabel: TNewStaticText;
begin
  AuthorLabel := TNewStaticText.Create(WizardForm);
  AuthorLabel.Parent := WizardForm.WelcomePage;
  AuthorLabel.Caption := 'Author: Buch';
  AuthorLabel.Font.Size := 8;
  AuthorLabel.Left := WizardForm.WelcomeLabel2.Left;
  AuthorLabel.Top := WizardForm.WelcomeLabel2.Top + WizardForm.WelcomeLabel2.Height + ScaleY(8);
  AuthorLabel.Width := WizardForm.WelcomeLabel2.Width;
  AuthorLabel.Height := ScaleY(16);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  DaemonPath: string;
  StartupRegistered: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    DaemonPath := ExpandConstant('{app}\SmartWallpaper.Daemon.exe');
    ResultCode := 0;
    StartupRegistered := Exec(ExpandConstant('{sys}\schtasks.exe'),
      '/Create /SC ONLOGON /TN "SmartWallpaper" /TR "\"' +
      DaemonPath + '\"" /RL LIMITED /F',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
    if not StartupRegistered then
    begin
      Log('Task Scheduler registration failed with exit code ' + IntToStr(ResultCode) + '; using the per-user Run key.');
      if not RegWriteStringValue(HKCU,
        'Software\Microsoft\Windows\CurrentVersion\Run',
        'SmartWallpaper', '"' + DaemonPath + '"') then
      begin
        RaiseException('Could not configure SmartWallpaper to start when you sign in.');
      end;
    end
    else
    begin
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SmartWallpaper');
    end;

    if not Exec(DaemonPath, '',
      ExpandConstant('{app}'), SW_HIDE, ewNoWait, ResultCode) then
    begin
      RaiseException('The SmartWallpaper engine could not start. Try restarting Windows or reinstalling SmartWallpaper.');
    end;

    if not Exec(ExpandConstant('{app}\SmartWallpaper.UI.exe'), '',
      ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
    begin
      RaiseException('SmartWallpaper settings could not open. Try reinstalling SmartWallpaper.');
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'),
      '/IM SmartWallpaper.Daemon.exe /T /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\schtasks.exe'),
      '/Delete /TN "SmartWallpaper" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SmartWallpaper');
  end;
end;