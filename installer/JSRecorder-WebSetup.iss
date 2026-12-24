#ifndef AppVersion
#define AppVersion "1.0.0"
#endif

[Setup]
AppId={{8F2C1A55-6B1D-4B7E-9A30-5C4D2E7F1A11}
AppName=JS Recorder
AppVersion={#AppVersion}
AppPublisher=JS Recorder
AppPublisherURL=https://jsrecorder.com
DefaultDirName={autopf}\JS Recorder
DefaultGroupName=JS Recorder
OutputDir=..\dist
OutputBaseFilename=JSRecorder-WebSetup
SetupIconFile=..\src\JeetScreenRecorder\Assets\JeetScreenRecorder.ico
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
UninstallDisplayIcon={app}\JeetScreenRecorder.exe

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: checkedonce

[Icons]
Name: "{group}\JS Recorder"; Filename: "{app}\JeetScreenRecorder.exe"
Name: "{autodesktop}\JS Recorder"; Filename: "{app}\JeetScreenRecorder.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\JeetScreenRecorder.exe"; Description: "Launch JS Recorder"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  DownloadPage: TDownloadWizardPage;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if Progress = ProgressMax then
    Log(Format('Successfully downloaded %s', [FileName]))
  else
    Log(Format('Downloading %s: %d of %d bytes', [FileName, Progress, ProgressMax]));
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), @OnDownloadProgress);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  if CurPageID = wpReady then begin
    DownloadPage.Clear;
    DownloadPage.Add('https://github.com/Amarjeet786/JeetScreenRecorder/releases/latest/download/JeetScreenRecorder-win-x64.zip', 'JSRecorder.zip', '');
    DownloadPage.Msg1Label.Caption := 'Downloading JS Recorder application files...';
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        Result := True;
      except
        if DownloadPage.AbortedByUser then
          Log('Aborted by user.')
        else
          SuppressibleMsgBox(AddPeriod(GetExceptionMessage), mbCriticalError, MB_OK, IDOK);
        Result := False;
      end;
    finally
      DownloadPage.Hide;
    end;
  end else
    Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ZipPath, AppDir, PsArgs: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then begin
    ZipPath := ExpandConstant('{tmp}\JSRecorder.zip');
    AppDir := ExpandConstant('{app}');
    ForceDirectories(AppDir);
    PsArgs := '-NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath ''' + ZipPath + ''' -DestinationPath ''' + AppDir + ''' -Force"';
    if not Exec('powershell.exe', PsArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then begin
      MsgBox('Failed to extract JS Recorder files (exit code ' + IntToStr(ResultCode) + ').', mbError, MB_OK);
    end;
  end;
end;
