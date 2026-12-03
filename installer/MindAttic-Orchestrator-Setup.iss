; One exe that turns this PC into a MindAttic Orchestrator mesh node and joins it to the mesh (M.ORCH-T2621).
; Built by installer\build.ps1; the wizard collects the folders, the GitHub account and topic and the Claude logins,
; then runs setup-node.ps1 (carried inside) with them. It asks for no password and stores none: Tailscale, GitHub and
; every Claude login are signed in through the browser. This file is in a public repo: no secrets, no addresses.
;
; Privileges: the installer runs unelevated (PrivilegesRequired=lowest). setup-node.ps1 must run as the signed-in user,
; so %APPDATA%, %LOCALAPPDATA%, gh, git and Claude Code are that user's; it starts its own administrator part with one
; UAC prompt. An elevated installer would either run setup as the administrator token (the wrong profile when the
; administrator is another account) or need ExecAsOriginalUser plus a second UAC prompt; unelevated needs neither.

#ifndef AppVersion
  #define AppVersion "0"
#endif
#ifndef SourceDir
  #define SourceDir ".."
#endif
#ifndef OutputDir
  #define OutputDir "Output"
#endif

[Setup]
AppId={{7E3C2A61-5B0D-4C8E-9F14-2D6A8B1C0E57}
AppName=MindAttic Orchestrator Mesh Node
AppVersion={#AppVersion}
AppVerName=MindAttic Orchestrator Mesh Node v{#AppVersion}
AppPublisher=MindAttic
VersionInfoVersion={#AppVersion}.0.0.0
PrivilegesRequired=lowest
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
MinVersion=10.0
CreateAppDir=no
DisableProgramGroupPage=yes
Uninstallable=no
DisableWelcomePage=no
DisableReadyPage=no
WizardStyle=modern
SetupIconFile={#SourceDir}\assets\logo.ico
OutputDir={#OutputDir}
OutputBaseFilename=MindAttic-Orchestrator-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes

[Messages]
WelcomeLabel2=This sets up this computer as a MindAttic Orchestrator mesh node and joins it to your existing mesh.%n%nYou choose the workspace folder, the Temp and Cache folder, the Release folder (where the apps are deployed), the GitHub account and topic of your repos, and the Claude logins this computer should have. Setup then installs git, the GitHub CLI, .NET, Python and Node.js, clones the workspace, deploys Vault, Tickets, the Orchestrator, the Launcher and the Scheduler (registering its upkeep jobs), makes this computer's own login on the shared database, starts the dashboard and joins the mesh.%n%nNo password is asked for or stored here: Tailscale, GitHub and each Claude login are signed in through your browser. It is safe to run again: every step checks first and does only what is missing.
ReadyLabel1=Setup is ready to make this computer a mesh node.
ReadyLabel2b=Click Install to start. A console window shows setup's progress; leave it open until it closes by itself.
FinishedHeadingLabel=Mesh node setup finished

[Files]
Source: "{#SourceDir}\setup-node.ps1"; DestDir: "{localappdata}\MindAttic\Setup\installer"; Flags: ignoreversion
Source: "{#SourceDir}\setup-common.ps1"; DestDir: "{localappdata}\MindAttic\Setup\installer"; Flags: ignoreversion
Source: "{#SourceDir}\Setup-Node.cmd"; DestDir: "{localappdata}\MindAttic\Setup\installer"; Flags: ignoreversion
Source: "{#SourceDir}\enable-mesh-install.ps1"; DestDir: "{localappdata}\MindAttic\Setup\installer"; Flags: ignoreversion
Source: "{#SourceDir}\enable-mesh-install.cmd"; DestDir: "{localappdata}\MindAttic\Setup\installer"; Flags: ignoreversion

[Code]
var
  FolderPage: TInputDirWizardPage;
  GitHubPage: TInputQueryWizardPage;
  LoginsPage: TWizardPage;
  LoginsMemo: TNewMemo;
  SignInPage: TWizardPage;
  RemotePage: TInputQueryWizardPage;
  TailscaleLabel: TNewStaticText;
  LoginRunPage: TOutputMsgWizardPage;
  DefaultTemp: String;
  DefaultRelease: String;
  SetupExitCode: Integer;
  SetupRan: Boolean;
  LogPath: String;

function Workspace: String;
begin
  Result := AddBackslash(Trim(FolderPage.Values[0]));
end;

function TempFolder: String;
begin
  Result := AddBackslash(Trim(FolderPage.Values[1]));
end;

{ Where every app's one deployed Release build goes, <Release folder>\<repo> (MAT-T550); default <Temp and Cache>\Apps. }
function ReleaseFolder: String;
begin
  Result := AddBackslash(Trim(FolderPage.Values[2]));
end;

{ The Orchestrator installs into the Release folder, like every app (M.ORCH-T2669). }
function OrchestratorCli: String;
begin
  Result := ReleaseFolder + 'MindAttic.Orchestrator\Cli\orchestrator.exe';
end;

function InstallerDir: String;
begin
  Result := ExpandConstant('{localappdata}\MindAttic\Setup\installer');
end;

function TailscaleExe: String;
begin
  Result := ExpandConstant('{commonpf64}\Tailscale\tailscale.exe');
end;

{ A command-line argument in quotes; a trailing \ is doubled so it doesn't escape the closing quote. }
function Quote(const S: String): String;
begin
  Result := S;
  if (Length(Result) > 0) and (Result[Length(Result)] = '\') then Result := Result + '\';
  Result := '"' + Result + '"';
end;

{ The folder the exe was started from counts as empty when it holds nothing but the exe itself. }
function SourceFolderIsEmpty: Boolean;
var
  Rec: TFindRec;
  Exe: String;
begin
  Result := True;
  Exe := ExtractFileName(ExpandConstant('{srcexe}'));
  if FindFirst(AddBackslash(ExpandConstant('{src}')) + '*', Rec) then
  try
    repeat
      if (Rec.Name <> '.') and (Rec.Name <> '..') and (CompareText(Rec.Name, Exe) <> 0) then
      begin
        Result := False;
        Exit;
      end;
    until not FindNext(Rec);
  finally
    FindClose(Rec);
  end;
end;

function DefaultWorkspace: String;
var
  Src: String;
begin
  Src := ExpandConstant('{src}');
  if SourceFolderIsEmpty or (CompareText(ExtractFileName(RemoveBackslashUnlessRoot(Src)), 'MindAttic') = 0) then
    Result := AddBackslash(Src)
  else if DirExists('D:\') then
    Result := 'D:\Projects\MindAttic\'
  else
    Result := 'C:\Projects\MindAttic\';
end;

function TempDefaultFor(const Ws: String): String;
begin
  if DirExists('R:\') then
    Result := 'R:\'
  else
    Result := Copy(Ws, 1, 2) + '\MindAttic-Temp\';
end;

function IsFullFolder(const P: String): Boolean;
begin
  Result := (Length(P) >= 3) and (Copy(P, 2, 2) = ':\') and (Pos('"', P) = 0);
end;

function TailscaleSignedIn: Boolean;
var
  Code: Integer;
begin
  Result := FileExists(TailscaleExe) and
    Exec(TailscaleExe, 'status', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure UpdateTailscaleLabel;
begin
  if TailscaleSignedIn then
    TailscaleLabel.Caption := 'Tailscale: installed and signed in. Ready.'
  else if FileExists(TailscaleExe) then
    TailscaleLabel.Caption := 'Tailscale: installed, not signed in. Click "Sign in to Tailscale".'
  else
    TailscaleLabel.Caption := 'Tailscale: not installed. Click "Install Tailscale", then "Sign in to Tailscale".';
end;

procedure InstallTailscaleClick(Sender: TObject);
var
  Code: Integer;
begin
  Exec(ExpandConstant('{cmd}'), '/c winget install --id Tailscale.Tailscale -e --accept-source-agreements --accept-package-agreements || pause',
    '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
  UpdateTailscaleLabel;
end;

procedure SignInTailscaleClick(Sender: TObject);
var
  Code: Integer;
begin
  if not FileExists(TailscaleExe) then
  begin
    MsgBox('Install Tailscale first.', mbInformation, MB_OK);
    Exit;
  end;
  MsgBox('A console window runs "tailscale login" and a browser page opens (if none opens, open the link the console shows).' + #13#10#13#10 +
    'Sign in with the same Tailscale account as your other machines; the console closes when it is done.', mbInformation, MB_OK);
  Exec(ExpandConstant('{cmd}'), '/c ' + Quote(TailscaleExe) + ' login || pause', '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
  UpdateTailscaleLabel;
end;

procedure RefreshTailscaleClick(Sender: TObject);
begin
  UpdateTailscaleLabel;
end;

function NewButton(Page: TWizardPage; const Caption: String; Left, Top: Integer; OnClick: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(Page);
  Result.Parent := Page.Surface;
  Result.Caption := Caption;
  Result.Left := Left;
  Result.Top := Top;
  Result.Width := ScaleX(150);
  Result.Height := ScaleY(25);
  Result.OnClick := OnClick;
end;

function NewText(Page: TWizardPage; const Caption: String; Top: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(Page);
  Result.Parent := Page.Surface;
  Result.Caption := Caption;
  Result.Top := Top;
  Result.Width := Page.SurfaceWidth;
  Result.WordWrap := True;
  Result.AutoSize := True;
end;

procedure InitializeWizard;
var
  Intro: TNewStaticText;
  Top: Integer;
begin
  FolderPage := CreateInputDirPage(wpWelcome, 'Folders',
    'Where the workspace, the Temp and Cache folder and the Release folder go.',
    'The workspace holds every repo, one folder each. Temp and Cache holds logs, build output and caches, and can be ' +
    'a fast or scratch drive. The Release folder holds every app''s one deployed Release build, the Orchestrator''s too. ' +
    'Missing folders are created.', False, '');
  FolderPage.Add('Workspace folder:');
  FolderPage.Add('Temp and Cache folder:');
  FolderPage.Add('Release folder:');
  FolderPage.Values[0] := DefaultWorkspace;
  DefaultTemp := TempDefaultFor(FolderPage.Values[0]);
  FolderPage.Values[1] := DefaultTemp;
  DefaultRelease := DefaultTemp + 'Apps\';
  FolderPage.Values[2] := DefaultRelease;

  GitHubPage := CreateInputQueryPage(FolderPage.ID, 'GitHub',
    'Where the workspace and its repos come from.',
    'The GitHub account that owns the repos, and the topic that marks the ones this mesh works on.');
  GitHubPage.Add('GitHub account:', False);
  GitHubPage.Add('Roster topic:', False);
  GitHubPage.Values[0] := 'mindattic';
  GitHubPage.Values[1] := 'wip';

  LoginsPage := CreateCustomPage(GitHubPage.ID, 'Claude logins',
    'The Claude logins this computer should have (optional).');
  Intro := NewText(LoginsPage, 'One email per line. After setup each is signed in through the browser, in turn ' +
    '(orchestrator login <email>). No password is asked for here. Leave it empty to sign logins in later from the dashboard.', 0);
  LoginsMemo := TNewMemo.Create(LoginsPage);
  LoginsMemo.Parent := LoginsPage.Surface;
  LoginsMemo.Top := Intro.Top + Intro.Height + ScaleY(8);
  LoginsMemo.Width := LoginsPage.SurfaceWidth;
  LoginsMemo.Height := LoginsPage.SurfaceHeight - LoginsMemo.Top;
  LoginsMemo.ScrollBars := ssVertical;
  LoginsMemo.WantReturns := True;

  SignInPage := CreateCustomPage(LoginsPage.ID, 'Sign-ins',
    'Three kinds of browser sign-in; Tailscale comes first.');
  Intro := NewText(SignInPage,
    '1. Tailscale (now): the private network the mesh runs on. Sign in with the same account as your other machines.' + #13#10 +
    '2. GitHub (during setup): the console window opens a browser page and shows a one-time code; sign in with the ' +
    'account that can push to your repos. Setup also asks Tailscale to approve one "tailscale ssh" check in the browser.' + #13#10 +
    '3. Claude (after setup): each login you listed opens its own browser sign-in, one after the other.', 0);
  Top := Intro.Top + Intro.Height + ScaleY(12);
  TailscaleLabel := NewText(SignInPage, '', Top);
  Top := Top + ScaleY(36);
  NewButton(SignInPage, 'Install Tailscale', 0, Top, @InstallTailscaleClick);
  NewButton(SignInPage, 'Sign in to Tailscale', ScaleX(160), Top, @SignInTailscaleClick);
  NewButton(SignInPage, 'Check again', ScaleX(320), Top, @RefreshTailscaleClick);

  RemotePage := CreateInputQueryPage(SignInPage.ID, 'Remote install',
    'Let other mesh machines install and update this PC (optional).',
    'Turns on Windows'' OpenSSH Server on the Tailscale interface only, key sign-in only, and trusts the mesh install key ' +
    '(fetched from the mesh machine named here; it must have run "orchestrator node install-key"). Afterwards any mesh ' +
    'machine can run "orchestrator node install <this PC>". Asks for one more UAC prompt. Leave it empty to skip; ' +
    'enable-mesh-install.cmd -Disable turns it off.');
  RemotePage.Add('Mesh machine to fetch the install key from (tailnet name):', False);

  LoginRunPage := CreateOutputMsgPage(wpInstalling, 'Claude logins',
    'Sign in each Claude login, in turn.',
    'Setup finished. Click Next: for each login you listed, a console window runs "orchestrator login <email>" and ' +
    'a browser page opens. Sign in, and the next one follows. Passwords stay in the browser; nothing is stored by this installer.');
end;

function Emails: TArrayOfString;
var
  I, N: Integer;
  Line: String;
begin
  N := 0;
  SetArrayLength(Result, LoginsMemo.Lines.Count);
  for I := 0 to LoginsMemo.Lines.Count - 1 do
  begin
    Line := Trim(LoginsMemo.Lines[I]);
    if Line <> '' then
    begin
      Result[N] := Line;
      N := N + 1;
    end;
  end;
  SetArrayLength(Result, N);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  I, Code: Integer;
  List: TArrayOfString;
begin
  Result := True;
  if CurPageID = FolderPage.ID then
  begin
    if not IsFullFolder(Trim(FolderPage.Values[0])) or not IsFullFolder(Trim(FolderPage.Values[1])) or
       not IsFullFolder(Trim(FolderPage.Values[2])) then
    begin
      MsgBox('Give every folder as a full path, like D:\Projects\MindAttic\.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    if (FolderPage.Values[1] = DefaultTemp) and not DirExists('R:\') then
      FolderPage.Values[1] := TempDefaultFor(Workspace);
    { A Release folder left at its default follows the Temp and Cache folder. }
    if FolderPage.Values[2] = DefaultRelease then
      FolderPage.Values[2] := TempFolder + 'Apps\';
    FolderPage.Values[0] := Workspace;
    FolderPage.Values[1] := TempFolder;
    FolderPage.Values[2] := ReleaseFolder;
    DefaultTemp := FolderPage.Values[1];
    DefaultRelease := DefaultTemp + 'Apps\';
  end
  else if CurPageID = GitHubPage.ID then
  begin
    GitHubPage.Values[0] := Trim(GitHubPage.Values[0]);
    GitHubPage.Values[1] := Lowercase(Trim(GitHubPage.Values[1]));
    if (GitHubPage.Values[0] = '') or (GitHubPage.Values[1] = '') or
       (Pos(' ', GitHubPage.Values[0]) > 0) or (Pos(' ', GitHubPage.Values[1]) > 0) or
       (Pos('"', GitHubPage.Values[0]) > 0) or (Pos('"', GitHubPage.Values[1]) > 0) then
    begin
      MsgBox('Give a GitHub account name and a topic, without spaces.', mbError, MB_OK);
      Result := False;
    end;
  end
  else if CurPageID = LoginsPage.ID then
  begin
    List := Emails;
    for I := 0 to GetArrayLength(List) - 1 do
      if (Pos('@', List[I]) < 2) or (Pos(' ', List[I]) > 0) or (Pos('"', List[I]) > 0) then
      begin
        MsgBox('"' + List[I] + '" is not an email address. One email per line.', mbError, MB_OK);
        Result := False;
        Exit;
      end;
  end
  else if CurPageID = SignInPage.ID then
  begin
    if not TailscaleSignedIn then
    begin
      UpdateTailscaleLabel;
      MsgBox('Tailscale must be installed and signed in first: setup stops without it.', mbError, MB_OK);
      Result := False;
    end;
  end
  else if CurPageID = LoginRunPage.ID then
  begin
    List := Emails;
    for I := 0 to GetArrayLength(List) - 1 do
    begin
      MsgBox('Claude login ' + IntToStr(I + 1) + ' of ' + IntToStr(GetArrayLength(List)) + ': ' + List[I] + #13#10#13#10 +
        'A console window and a browser page open. Sign in as ' + List[I] + '; the console closes when it is done.',
        mbInformation, MB_OK);
      if not Exec(ExpandConstant('{cmd}'), '/c ' + Quote(OrchestratorCli) + ' login ' + List[I] + ' || pause', '',
                  SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
        MsgBox('Could not start ' + OrchestratorCli + '. Sign ' + List[I] + ' in later from the dashboard.', mbError, MB_OK);
    end;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = LoginRunPage.ID) and (not SetupRan or (SetupExitCode <> 0) or (GetArrayLength(Emails) = 0));
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  I: Integer;
  List: TArrayOfString;
  Logins: String;
begin
  List := Emails;
  Logins := '';
  for I := 0 to GetArrayLength(List) - 1 do Logins := Logins + Space + List[I] + NewLine;
  if Logins = '' then Logins := Space + '(none now; sign them in later from the dashboard)' + NewLine;
  Result :=
    'Workspace folder:' + NewLine + Space + Workspace + NewLine + NewLine +
    'Temp and Cache folder:' + NewLine + Space + TempFolder + NewLine + NewLine +
    'Release folder:' + NewLine + Space + ReleaseFolder + NewLine + NewLine +
    'GitHub account and roster topic:' + NewLine + Space + GitHubPage.Values[0] + ' / ' + GitHubPage.Values[1] + NewLine + NewLine +
    'Claude logins (signed in after setup):' + NewLine + Logins + NewLine +
    'Setup runs from:' + NewLine + Space + InstallerDir + '\setup-node.ps1' + NewLine + NewLine +
    'Expect one UAC prompt (the administrator part), a GitHub sign-in and a Tailscale SSH approval in the browser.';
end;

{ setup-node writes its log under the Temp and Cache folder once the folders are chosen, before that under C:\MindAttic-Setup. }
function FindLog: String;
var
  Candidates: TArrayOfString;
  I: Integer;
begin
  SetArrayLength(Candidates, 2);
  Candidates[0] := TempFolder + 'MindAttic\Setup\setup-node.log';
  Candidates[1] := 'C:\MindAttic-Setup\setup-node.log';
  Result := Candidates[0];
  for I := 0 to GetArrayLength(Candidates) - 1 do
    if FileExists(Candidates[I]) then
    begin
      Result := Candidates[I];
      Exit;
    end;
end;


function LogTail(const Path: String; Count: Integer): String;
var
  Lines: TArrayOfString;
  I, First: Integer;
begin
  Result := '';
  if not LoadStringsFromFile(Path, Lines) then
  begin
    Result := '(no log at ' + Path + ')';
    Exit;
  end;
  First := GetArrayLength(Lines) - Count;
  if First < 0 then First := 0;
  for I := First to GetArrayLength(Lines) - 1 do Result := Result + Lines[I] + #13#10;
end;

function RerunHelp: String;
begin
  Result := 'To retry, run this installer again (safe: every step checks first), or double-click' + #13#10 +
    InstallerDir + '\Setup-Node.cmd';
end;

procedure RunSetupNode;
var
  Params: String;
begin
  Params := '-NoProfile -ExecutionPolicy Bypass -File ' + Quote(InstallerDir + '\setup-node.ps1') +
    ' -Workspace ' + Quote(Workspace) + ' -TempFolder ' + Quote(TempFolder) + ' -ReleaseFolder ' + Quote(ReleaseFolder) +
    ' -GitHubOwner ' + Quote(GitHubPage.Values[0]) + ' -Topic ' + Quote(GitHubPage.Values[1]);
  WizardForm.StatusLabel.Caption := 'Setting up this computer as a mesh node. Progress is in the console window.';
  WizardForm.FilenameLabel.Caption := 'The log is under ' + TempFolder + 'MindAttic\Setup\ (C:\MindAttic-Setup\ until that folder is ready).';
  SetupRan := Exec('powershell.exe', Params, InstallerDir, SW_SHOWNORMAL, ewWaitUntilTerminated, SetupExitCode);
  LogPath := FindLog;
  if not SetupRan then
  begin
    MsgBox('Could not start PowerShell: ' + SysErrorMessage(SetupExitCode) + #13#10#13#10 + RerunHelp, mbCriticalError, MB_OK);
    SetupExitCode := -1;
  end
  else if SetupExitCode <> 0 then
    MsgBox('Setup stopped (exit ' + IntToStr(SetupExitCode) + '). The last lines of ' + LogPath + ':' + #13#10#13#10 +
      LogTail(LogPath, 15) + #13#10 + RerunHelp, mbError, MB_OK);
end;

{ enable-mesh-install.ps1, elevated (one UAC prompt), when a mesh machine was named on the Remote install page (M.ORCH-T2628). }
procedure RunEnableMeshInstall;
var
  Node: String;
  Code: Integer;
begin
  Node := Trim(RemotePage.Values[0]);
  if Node = '' then Exit;
  if not ShellExec('runas', 'powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File ' + Quote(InstallerDir + '\enable-mesh-install.ps1') +
    ' -FromNode ' + Quote(Node), InstallerDir, SW_SHOWNORMAL, ewWaitUntilTerminated, Code) or (Code <> 0) then
    MsgBox('Remote install was not turned on (exit ' + IntToStr(Code) + '); see C:\MindAttic-Setup\enable-mesh-install.log. ' +
      'Run ' + InstallerDir + '\enable-mesh-install.cmd -FromNode ' + Node + ' to retry.', mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RunSetupNode;
    RunEnableMeshInstall;
  end;
end;

function FinishedText: String;
begin
  if SetupRan and (SetupExitCode = 0) then
    Result := 'This computer is a mesh node: the dashboard is running and the mesh is joined.' + #13#10#13#10 +
      'Sign in more Claude logins any time from the dashboard or with "orchestrator login <email>".' + #13#10#13#10 +
      'Log: ' + LogPath
  else
    Result := 'Setup did not finish (exit ' + IntToStr(SetupExitCode) + ').' + #13#10#13#10 +
      'Log: ' + LogPath + #13#10#13#10 + RerunHelp;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = SignInPage.ID then UpdateTailscaleLabel
  else if CurPageID = wpFinished then WizardForm.FinishedLabel.Caption := FinishedText;
end;
