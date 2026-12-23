; Built by build-installer.ps1
[Setup]
AppId={{6E0C2B0E-5C5B-4C39-9B63-5E2F0C1A7D11}
AppName=SPrimePC
AppVersion=1.0.0
AppPublisher=SPrimePC
DefaultDirName={localappdata}\Programs\SPrimePC
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=SPrimePC-Setup
SetupIconFile=..\src\SPrimePC.App\Assets\app.ico
UninstallDisplayIcon={app}\SPrimePC.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
AppMutex=SPrimePC.Single

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Excludes: "*.pdb,opencv_videoio_ffmpeg*"

[Icons]
Name: "{autoprograms}\SPrimePC"; Filename: "{app}\SPrimePC.exe"
Name: "{autodesktop}\SPrimePC"; Filename: "{app}\SPrimePC.exe"; Tasks: desktopicon

[Registry]
; Only removes the "Start with Windows" entry on uninstall. The app itself creates it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SPrimePC"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\SPrimePC.exe"; Description: "Open SPrimePC"; Flags: nowait postinstall skipifsilent

[Code]
{ Uninstalling while something is locked would strand the user's files, so it is refused. }
function InitializeUninstall(): Boolean;
var Code: Integer;
begin
  Result := True;
  if Exec(ExpandConstant('{app}\SPrimePC.exe'), '--has-locks', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 1) then
  begin
    SuppressibleMsgBox('Some of your files, folders or drives are still locked. Open SPrimePC, unlock them, then uninstall.', mbError, MB_OK, IDOK);
    Result := False;
  end;
end;
