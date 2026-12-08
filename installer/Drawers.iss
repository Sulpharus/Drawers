; Drawers installer (Inno Setup 6). Build with scripts\build-installer.ps1.
; Per-user install (no admin), install folder AND data folder chosen by the user.
; Defaults avoid the system drive: first other fixed drive → X:\Programs\Drawers (+ \Data).

#define AppName "Drawers"
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define PublishDir "..\artifacts\publish"

[Setup]
AppId={{8F3A2C1E-5B7D-4E9A-A1C2-D3E4F5A6B7C8}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Sulpharus
DefaultDirName={code:DefaultInstallDir}
DisableDirPage=no
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=DrawersSetup-{#AppVersion}
SetupIconFile=..\src\Drawers\Assets\Drawers.ico
UninstallDisplayIcon={app}\Drawers.exe
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes

[Tasks]
Name: "startup"; Description: "Start Drawers when I sign in"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Drawers.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Drawers.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Drawers"; \
    ValueData: """{app}\Drawers.exe"" --autostart"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\Drawers.exe"; Description: "Launch Drawers now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\drawers.datadir"

[Code]
const
  DRIVE_FIXED = 3;
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F3A2C1E-5B7D-4E9A-A1C2-D3E4F5A6B7C8}_is1';
  DataKey = 'Software\Drawers';

var
  DataPage: TInputDirWizardPage;
  ModePage: TInputOptionWizardPage;
  AutoDataDir: String;
  KeptDataDir: String;
  { An existing install: its app folder, data folder and version (PrevApp = '' when none). }
  PrevApp, PrevData, PrevVersion: String;

function IsUpgrade: Boolean;
begin
  Result := PrevApp <> '';
end;

{ Mode page choices: 0 = update in place, 1 = new location + move data, 2 = new location, fresh start. }
function UpdateMode: Boolean;
begin
  Result := IsUpgrade and (ModePage.SelectedValueIndex = 0);
end;

function MoveData: Boolean;
begin
  Result := IsUpgrade and (ModePage.SelectedValueIndex = 1);
end;

function FreshStart: Boolean;
begin
  Result := IsUpgrade and (ModePage.SelectedValueIndex = 2);
end;

procedure DetectPrevious;
var
  S: AnsiString;
begin
  if not RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', PrevApp) then PrevApp := '';
  PrevApp := RemoveBackslashUnlessRoot(PrevApp);
  if (PrevApp <> '') and not FileExists(AddBackslash(PrevApp) + 'Drawers.exe') then PrevApp := '';
  if PrevApp = '' then Exit;
  if not RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', PrevVersion) then PrevVersion := '?';
  if LoadStringFromFile(AddBackslash(PrevApp) + 'drawers.datadir', S) then
    PrevData := RemoveBackslashUnlessRoot(Trim(String(S)));
end;

{ Deletes everything in Dir except Keep (and any folder that contains Keep). }
procedure DeleteFolderExcept(Dir, Keep: String);
var
  F: TFindRec;
  P: String;
begin
  if Keep <> '' then Keep := Lowercase(AddBackslash(Keep));
  if FindFirst(AddBackslash(Dir) + '*', F) then
  try
    repeat
      if (F.Name <> '.') and (F.Name <> '..') then
      begin
        P := AddBackslash(Dir) + F.Name;
        if Pos(Lowercase(AddBackslash(P)), Keep) <> 1 then
        begin
          if (F.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then DelTree(P, True, True, True)
          else DeleteFile(P);
        end;
      end;
    until not FindNext(F);
  finally
    FindClose(F);
  end;
end;

{ After installing somewhere new: move or release the old data, then remove the old program files. }
procedure FinishRelocation;
var
  Exe, NewApp: String;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\Drawers.exe');
  NewApp := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if (PrevData <> '') and DirExists(PrevData) then
  begin
    if MoveData then
    begin
      WizardForm.StatusLabel.Caption := 'Moving your drawers and data...';
      Exec(Exe, '--import-data "' + PrevData + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
      if (Code <> 0) and not WizardSilent then
        MsgBox('Some files could not be moved. They are still in:'#13#10 + PrevData, mbError, MB_OK);
    end
    else
      { Fresh start: files the old drawers took off the Desktop go back there. }
      Exec(Exe, '--data "' + PrevData + '" --restore-desktop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;

  { Remove the old program files, never the data, and only when the folders are clearly separate. }
  if SameText(NewApp, PrevApp) or (Pos(Lowercase(AddBackslash(PrevApp)), Lowercase(AddBackslash(NewApp))) = 1)
    or (Pos(Lowercase(AddBackslash(NewApp)), Lowercase(AddBackslash(PrevApp))) = 1)
    or not FileExists(AddBackslash(PrevApp) + 'Drawers.exe') then Exit;
  DeleteFolderExcept(PrevApp, PrevData);
  if PrevData <> '' then RemoveDir(PrevData); { only succeeds when it was emptied by the move }
  RemoveDir(PrevApp);
end;

function GetDriveType(lpRootPathName: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';

{ Drawers lives in the tray: stop it so files can be replaced/removed. It is asked to save and quit
  first (--exit waits until it has); the kill is only a fallback for hung or very old versions. }
procedure StopDrawers(AppDir: String);
var
  Code: Integer;
  Exe: String;
begin
  Exe := AddBackslash(AppDir) + 'Drawers.exe';
  if (AppDir <> '') and FileExists(Exe) then
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(1000);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im Drawers.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(400);
end;

{ Keeps a copy of the settings as they were before this update: <data>\config.before-<version>.json. }
procedure BackupConfig;
begin
  if (PrevData <> '') and FileExists(AddBackslash(PrevData) + 'config.json') then
    FileCopy(AddBackslash(PrevData) + 'config.json', AddBackslash(PrevData) + 'config.before-{#AppVersion}.json', False);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if PrevApp <> '' then StopDrawers(PrevApp) else StopDrawers(ExpandConstant('{app}'));
  BackupConfig;
  Result := '';
end;

{ Files moved off the Desktop would otherwise stay hidden in the data folder: offer to put them back. }
procedure OfferRestoreDesktop;
var
  Exe: String;
  Moved, Code: Integer;
begin
  Exe := ExpandConstant('{app}\Drawers.exe');
  if not FileExists(Exe) or not Exec(Exe, '--moved-count', '', SW_HIDE, ewWaitUntilTerminated, Moved) or (Moved <= 0) then Exit;
  if not UninstallSilent then
    if MsgBox(Format('Drawers is holding %d file(s) that you moved off your Desktop.'#13#10#13#10 +
      'Put them back on the Desktop now?', [Moved]), mbConfirmation, MB_YESNO) <> IDYES then Exit;
  Exec(Exe, '--restore-desktop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if (Code <> 0) and not UninstallSilent then
    MsgBox(Format('%d file(s) could not be put back. They are still in the data folder.', [Code]), mbError, MB_OK);
end;

function InitializeUninstall: Boolean;
begin
  StopDrawers(ExpandConstant('{app}'));
  OfferRestoreDesktop;
  Result := True;
end;

{ First fixed drive that isn't the Windows drive and has > 2 GB free; else the per-user default on C:. }
function DefaultInstallDir(Param: String): String;
var
  I: Integer;
  Root, SysDrive: String;
  FreeMB, TotalMB: Cardinal;
begin
  Result := ExpandConstant('{localappdata}\Programs\Drawers');
  SysDrive := Uppercase(Copy(ExpandConstant('{win}'), 1, 1));
  for I := Ord('D') to Ord('Z') do
  begin
    Root := Chr(I) + ':\';
    if (Chr(I) <> SysDrive) and (GetDriveType(Root) = DRIVE_FIXED) and DirExists(Root) then
      if GetSpaceOnDisk(Root, True, FreeMB, TotalMB) and (FreeMB > 2048) then
      begin
        Result := Root + 'Programs\Drawers';
        Exit;
      end;
  end;
end;

procedure InitializeWizard;
var
  S: String;
begin
  DetectPrevious;
  if IsUpgrade then
  begin
    ModePage := CreateInputOptionPage(wpWelcome, 'Drawers is already installed',
      'Version ' + PrevVersion + ' is installed in ' + PrevApp + '.',
      'What would you like to do?', True, False);
    ModePage.Add('Update it (same folders, keeps your drawers and settings)');
    ModePage.Add('Install to a new location and move my drawers and data there');
    ModePage.Add('Install to a new location and start fresh (Desktop files go back on the Desktop, the old data folder is kept)');
    { /MODE=update|move|fresh picks the choice for silent installs }
    case Lowercase(ExpandConstant('{param:MODE|update}')) of
      'move': ModePage.SelectedValueIndex := 1;
      'fresh': ModePage.SelectedValueIndex := 2;
    else
      ModePage.SelectedValueIndex := 0;
    end;
  end;

  DataPage := CreateInputDirPage(wpSelectDir,
    'Data location', 'Where should Drawers keep its data?',
    'Settings, the icon cache, the log and the files you move off your Desktop into drawers are stored here. ' +
    'Nothing else is written to your system drive apart from the Start menu shortcut.' + #13#10#13#10 +
    'Choose a folder, then click Next.', False, '');
  DataPage.Add('');
  DataPage.Values[0] := ExpandConstant('{param:DATADIR|}');
  if DataPage.Values[0] = '' then DataPage.Values[0] := PrevData;
  if DataPage.Values[0] = '' then DataPage.Values[0] := GetPreviousData('DataDir', '');
  { Reinstall after an uninstall: the data folder was kept, so offer it again. }
  if (DataPage.Values[0] = '') and RegQueryStringValue(HKCU, DataKey, 'DataDir', S) and DirExists(S) then
    DataPage.Values[0] := S;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  { Updating in place: folders stay as they are. }
  Result := UpdateMode and ((PageID = wpSelectDir) or (PageID = DataPage.ID));
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { Follow the install folder unless the user picked a data folder themselves.
    When relocating, the old data folder is not a sensible default for the new place. }
  if (CurPageID = DataPage.ID) and ((DataPage.Values[0] = '') or (DataPage.Values[0] = AutoDataDir)
    or ((MoveData or FreshStart) and SameText(DataPage.Values[0], PrevData))) then
  begin
    AutoDataDir := AddBackslash(WizardDirValue) + 'Data';
    DataPage.Values[0] := AutoDataDir;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and (MoveData or FreshStart)
    and SameText(RemoveBackslashUnlessRoot(WizardDirValue), PrevApp) then
  begin
    MsgBox('Drawers is already installed in this folder. Choose a different folder, or go Back and pick "Update it".', mbError, MB_OK);
    Result := False;
  end
  else if (CurPageID = DataPage.ID) and (Trim(DataPage.Values[0]) = '') then
  begin
    MsgBox('Please choose a data folder.', mbError, MB_OK);
    Result := False;
  end
  else if (CurPageID = DataPage.ID) and FreshStart and SameText(RemoveBackslashUnlessRoot(DataPage.Values[0]), PrevData) then
  begin
    MsgBox('That is the old data folder. For a fresh start, choose a different one.', mbError, MB_OK);
    Result := False;
  end;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'DataDir', DataPage.Values[0]);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  Action: String;
begin
  if UpdateMode then Action := 'Update Drawers ' + PrevVersion + ' to {#AppVersion} in place'
  else if MoveData then Action := 'Install in a new folder and move your drawers and data from:' + NewLine + Space + PrevData
  else if FreshStart then Action := 'Install in a new folder and start fresh (old data stays in ' + PrevData + ')';
  Result := '';
  if Action <> '' then Result := 'Action:' + NewLine + Space + Action + NewLine + NewLine;
  Result := Result + MemoDirInfo + NewLine + NewLine +
    'Data folder:' + NewLine + Space + DataPage.Values[0] + NewLine + NewLine + MemoTasksInfo;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if UpdateMode and (PrevData <> '') then DataPage.Values[0] := PrevData;
    if Trim(DataPage.Values[0]) = '' then DataPage.Values[0] := ExpandConstant('{app}\Data'); { silent installs }
    ForceDirectories(DataPage.Values[0]);
    SaveStringToFile(ExpandConstant('{app}\drawers.datadir'), DataPage.Values[0], False);
    { Outlives an uninstall, so a later install finds the same drawers again. }
    RegWriteStringValue(HKCU, DataKey, 'DataDir', DataPage.Values[0]);
    if MoveData or FreshStart then FinishRelocation;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  S: AnsiString;
begin
  if CurUninstallStep = usUninstall then
    if LoadStringFromFile(ExpandConstant('{app}\drawers.datadir'), S) then KeptDataDir := Trim(String(S));
  if (CurUninstallStep = usPostUninstall) and (KeptDataDir <> '') and DirExists(KeptDataDir) and not UninstallSilent then
    MsgBox('Your drawers and settings were kept in:' + #13#10#13#10 +
      KeptDataDir + #13#10#13#10 + 'Delete that folder yourself if you no longer need it.', mbInformation, MB_OK);
end;
