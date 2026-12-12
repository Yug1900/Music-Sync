#define AppExe "Music-Sync.exe"
#define Payload "..\dist\" + AppExe
#define AppVersion GetVersionNumbersString(Payload)

[Setup]
AppId=Music-Sync.Wpf
AppName=Music-Sync
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Music-Sync
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern dynamic
SetupIconFile=Desktop\MusicSync.ico
UninstallDisplayIcon={app}\{#AppExe}
AppMutex=Local\MusicSync.Desktop.Running
SetupMutex=Local\MusicSync.Desktop.Setup
CloseApplications=no
OutputDir=..\dist
OutputBaseFilename=Music-Sync-Setup
Compression=lzma2/fast

[Messages]
SetupAppRunningError=Quit Music-Sync from the tray and wait for any sync to finish before continuing.%n%nClick OK to retry or Cancel to exit.
UninstallAppRunningError=Quit Music-Sync from the tray and wait for any sync to finish before uninstalling.%n%nClick OK to retry or Cancel to exit.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#Payload}"; DestDir: "{app}"; Flags: ignoreversion nocompression
Source: "..\dist\ffmpeg\ffmpeg.exe"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\ffprobe.exe"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\avcodec-63.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\avdevice-63.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\avfilter-12.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\avformat-63.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\avutil-61.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\swresample-7.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\swscale-10.dll"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\COPYING.*"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\FFmpeg-NOTICE.txt"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "..\dist\ffmpeg\ffmpeg-source.tar.gz"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion nocompression
Source: "..\dist\ffmpeg\ffmpeg-scripts.tar.gz"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion nocompression

[Icons]
Name: "{userprograms}\Music-Sync"; Filename: "{app}\{#AppExe}"
Name: "{userdesktop}\Music-Sync"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon; Check: NoDesktopLink

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open Music-Sync"; Flags: nowait postinstall skipifsilent

Filename: "{app}\{#AppExe}"; Parameters: "{code:RestartArgs}"; Flags: nowait skipifnotsilent; Check: IsUpdate

[Code]
function IsUpdate(): Boolean;
var
  Profile, Mode: String;
begin
  Profile := ExpandConstant('{param:PROFILE|}');
  Mode := ExpandConstant('{param:UPDATE|}');
  Result := ((Mode = 'tray') or (Mode = 'window')) and
    (CompareText(ExtractFileExt(Profile), '.json') = 0) and (Pos('"', Profile) = 0);
end;

function RestartArgs(Param: String): String;
begin
  Result := '--config "' + ExpandConstant('{param:PROFILE|}') + '"';
  if ExpandConstant('{param:UPDATE|}') = 'tray' then Result := '--tray ' + Result;
end;

function NoDesktopLink(): Boolean;
begin
  Result := not FileExists(ExpandConstant('{userdesktop}\Music-Sync.lnk'));
end;

// Only remove entries owned by this installation. Other builds may share the same settings.
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Service, Folder, Tasks, Task, Actions, Action, Shell, Link: Variant;
  I: Integer;
  Entry: TFindRec;
  Exe, Startup, Path, TaskName, Target, Args: String;
begin
  if Step <> usUninstall then exit;
  Exe := ExpandConstant('{app}\{#AppExe}');
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect();
    Folder := Service.GetFolder('\');
    Tasks := Folder.GetTasks(0);
    for I := Tasks.Count downto 1 do begin
      Task := Tasks.Item(I);
      TaskName := Task.Name;
      if (Length(TaskName) <> 35) or (Pos('Music-Sync-', TaskName) <> 1) then continue;
      try
        Actions := Task.Definition.Actions;
        if Actions.Count <> 1 then continue;
        Action := Actions.Item(1);
        Target := Action.Path;
        Args := Action.Arguments;
        if (CompareText(Target, Exe) = 0) and (Pos('--worker --config "', Args) = 1) then
          Folder.DeleteTask(TaskName, 0);
      except
        Log('Could not remove ' + TaskName + ': ' + GetExceptionMessage);
      end;
    end;
  except
    Log('Could not clean up scheduled syncs: ' + GetExceptionMessage);
  end;
  Startup := ExpandConstant('{userstartup}\');
  if FindFirst(Startup + 'Music-Sync-????????????????????.lnk', Entry) then
  try
    Shell := CreateOleObject('WScript.Shell');
    repeat
      Path := Startup + Entry.Name;
      try
        Link := Shell.CreateShortcut(Path);
        Target := Link.TargetPath;
        Args := Link.Arguments;
        if (CompareText(Target, Exe) = 0) and (Pos('--tray --config "', Args) = 1) then
          DeleteFile(Path);
      except
        Log('Could not clean up sign-in shortcut: ' + GetExceptionMessage);
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;
