; The Windows installer. Built by windows\build.ps1, which passes the version
; and where the published app is.
;
; It installs for the current user only, into their own folder, so Windows
; never asks for an administrator.

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef Published
  #error Pass /DPublished=folder
#endif

[Setup]
AppId={{6E1B0E0C-3B0B-4C0E-9C53-5B0B7C2E7A41}
AppName=Cache
AppVersion={#AppVersion}
AppVerName=Cache
AppPublisher=Sagarmohan Singh
AppPublisherURL=https://github.com/sagarmohansingh02-cloud/cache
AppSupportURL=https://github.com/sagarmohansingh02-cloud/cache/issues
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Cache Setup
DefaultDirName={localappdata}\Programs\Cache
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
SetupIconFile=..\src\Cache.App\Assets\Cache.ico
UninstallDisplayIcon={app}\Cache.exe
UninstallDisplayName=Cache
OutputBaseFilename=Cache-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no

[Tasks]
; Asked once. After that the switch in Cache's own Settings decides.
Name: startup; Description: "Open Cache when I sign in, so nothing you copy is missed"; Flags: checkedonce

[Files]
Source: "{#Published}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Cache"; Filename: "{app}\Cache.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Cache"; ValueData: """{app}\Cache.exe"" --background"; Tasks: startup
; Cleared on the way out, whether it was set here or in Settings.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Cache"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Cache.exe"; Description: "Open Cache"; Flags: nowait postinstall skipifsilent

[Code]
{ A running program can't be opened for writing. }
function IsOpen: Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(ExpandConstant('{app}\Cache.exe')) then
    Exit;
  try
    Stream := TFileStream.Create(ExpandConstant('{app}\Cache.exe'), fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ Asks a running Cache to save and close. False if it is still open after that. }
function CloseCache: Boolean;
var
  Code, Tries: Integer;
begin
  if IsOpen then
    Exec(ExpandConstant('{app}\Cache.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Tries := 0;
  while IsOpen and (Tries < 20) do
  begin
    Sleep(250);
    Tries := Tries + 1;
  end;
  Result := not IsOpen;
end;

{ An update has nothing to ask: the choice on that page was made the first time. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = wpSelectTasks then
    Result := FileExists(ExpandConstant('{app}\Cache.exe'));
end;

const
  StillOpen = 'Cache is still open. Right-click its icon near the clock, choose Quit Cache, then try again.';

{ Nothing is replaced until Cache has closed, so an update can't leave half of each version. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CloseCache then
    Result := ''
  else
    Result := StillOpen;
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseCache;
  if not Result and not UninstallSilent then
    MsgBox(StillOpen, mbError, MB_OK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if (Step = usPostUninstall) and not UninstallSilent then
    if DirExists(ExpandConstant('{localappdata}\Cache\Clips')) then
      if MsgBox('Delete your Cache history too?' + #13#10#13#10 + 'Everything Cache kept is in one folder on this PC. Choose No to keep it for later.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(ExpandConstant('{localappdata}\Cache'), True, True, True);
end;
