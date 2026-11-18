[Setup]
AppId={{FA1838C8-1D2B-432C-B94E-241950A5C560}
AppName=CodexStatusbar
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=CodexStatusbar contributors
AppPublisherURL=https://github.com/duoxini/codex-statusbar
AppUpdatesURL=https://github.com/duoxini/codex-statusbar/releases
DefaultDirName={localappdata}\Programs\CodexStatusbar
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\CodexStatusbar.exe
PrivilegesRequired=lowest
MinVersion=10.0
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
CloseApplications=no
RestartApplications=no
SetupMutex=Local\CodexStatusbar.Setup
SetupLogging=yes
UninstallLogging=yes
WizardStyle=modern dynamic
Compression=lzma2/fast
OutputDir=..\dist
OutputBaseFilename=CodexStatusbar-Setup
SetupIconFile=..\src\CodexStatusbar\Assets\CodexStatusbar.ico

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
en.InstallingStatusbar=Installing and checking CodexStatusbar...
zh.InstallingStatusbar=正在安装并检查 CodexStatusbar…
en.InstallFailure=CodexStatusbar could not be installed. See the setup log in the temporary folder for details.
zh.InstallFailure=CodexStatusbar 安装失败。详细信息见临时文件夹中的安装日志。
en.UninstallFailure=CodexStatusbar could not be removed. See the uninstall log in the temporary folder for details.
zh.UninstallFailure=CodexStatusbar 卸载失败。详细信息见临时文件夹中的卸载日志。
en.InstallDirectoryFixed=Install CodexStatusbar in %1 to upgrade the current-user installation.
zh.InstallDirectoryFixed=请使用 %1 安装 CodexStatusbar，以覆盖当前用户的已有版本。

[Files]
; The shared installer stops the running process, replaces the EXE and verifies the launch.
; Keep these payloads out of Inno's normal file-copy stage.
Source: "..\dist\CodexStatusbar.exe"; Flags: dontcopy noencryption
Source: "..\install.ps1"; Flags: dontcopy noencryption
Source: "..\LICENSE"; Flags: dontcopy noencryption
Source: "..\LICENSE-codex-token-overlay"; Flags: dontcopy noencryption
Source: "..\THIRD-PARTY-NOTICES.md"; Flags: dontcopy noencryption
Source: "..\VERSION"; Flags: dontcopy noencryption
Source: "..\release\README.md"; Flags: dontcopy noencryption

[Icons]
Name: "{userprograms}\CodexStatusbar"; Filename: "{app}\CodexStatusbar.exe"; Parameters: "--background"

[UninstallDelete]
Type: files; Name: "{app}\install.ps1"
Type: files; Name: "{app}\LICENSE"
Type: files; Name: "{app}\LICENSE-codex-token-overlay"
Type: files; Name: "{app}\THIRD-PARTY-NOTICES.md"
Type: files; Name: "{app}\VERSION"
Type: files; Name: "{app}\README.md"
Type: dirifempty; Name: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  StableDirectory: String;
begin
  StableDirectory := ExpandConstant('{localappdata}\Programs\CodexStatusbar');
  Result := '';
  if CompareText(RemoveBackslashUnlessRoot(WizardDirValue), StableDirectory) <> 0 then
    Result := FmtMessage(ExpandConstant('{cm:InstallDirectoryFixed}'), [StableDirectory]);
end;

procedure RunInstallerScript(const ScriptPath, Arguments, ErrorText: String);
var
  ExitCode: Integer;
  Params: String;
begin
  Params := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ScriptPath + '" ' + Arguments;
  if not ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    Params, ExtractFileDir(ScriptPath), SW_HIDE, ewWaitUntilTerminated, ExitCode, nil) then
  begin
    Log(SysErrorMessage(ExitCode));
    RaiseException(ErrorText);
  end;
  if ExitCode <> 0 then
  begin
    Log(Format('install.ps1 exited with status %d', [ExitCode]));
    RaiseException(ErrorText);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssInstall then
    Exit;
  WizardForm.StatusLabel.Caption := ExpandConstant('{cm:InstallingStatusbar}');
  WizardForm.StatusLabel.Update;
  ExtractTemporaryFile('install.ps1');
  ExtractTemporaryFile('CodexStatusbar.exe');
  ExtractTemporaryFile('LICENSE');
  ExtractTemporaryFile('LICENSE-codex-token-overlay');
  ExtractTemporaryFile('THIRD-PARTY-NOTICES.md');
  ExtractTemporaryFile('VERSION');
  ExtractTemporaryFile('README.md');
  RunInstallerScript(ExpandConstant('{tmp}\install.ps1'),
    ExpandConstant('-Mode Install -SourceExecutable "{tmp}\CodexStatusbar.exe"'),
    ExpandConstant('{cm:InstallFailure}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and FileExists(ExpandConstant('{app}\CodexStatusbar.exe')) then
    RunInstallerScript(ExpandConstant('{app}\install.ps1'), '-Mode Uninstall',
      ExpandConstant('{cm:UninstallFailure}'));
end;
