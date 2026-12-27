#define AppName "NavisHelper"
#define AutoConfigureClients "claude-code,codex,cursor,opencode,kimi,zcode,antigravity,deepseek,qwen"
#ifndef AppVersion
#define AppVersion "2.50.0.0"
#endif
#ifndef SourceDir
#define SourceDir "..\artifacts\distribution\NavisHelper-full-win-x64-framework-dependent-installer-source"
#endif
#ifndef BundleInstallDir
#ifdef InstallerSmokeTest
#error InstallerSmokeTest requires an explicit isolated BundleInstallDir
#endif
#define BundleInstallDir "{userappdata}\Autodesk\ApplicationPlugins\NavisHelper.bundle"
#endif

[Setup]
AppId={{C2BD54D7-2F4E-4A8E-8ED5-9FDF784638AD}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
AppPublisher=NavisHelper
DefaultDirName={localappdata}\NavisHelper
DefaultGroupName=NavisHelper
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
OutputBaseFilename=NavisHelperSetup-{#AppVersion}
SetupIconFile=..\NavisHelper\Resources\NavisHelper.ico
UninstallDisplayIcon={uninstallexe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
RestartApplications=no
#ifdef InstallerSmokeTest
CloseApplications=no
UsePreviousAppDir=no
UsePreviousGroup=no
; The smoke uninstalls through {app}\unins000.exe; no Apps & Features entry is written.
CreateUninstallRegKey=no
#else
CloseApplications=yes
#endif

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

#ifndef InstallerSmokeTest
[InstallDelete]
Type: files; Name: "{group}\Configure MCP clients.lnk"
Type: files; Name: "{group}\Configure detected MCP clients.lnk"
Type: files; Name: "{group}\Настроить обнаруженные MCP-клиенты.lnk"
Type: files; Name: "{group}\Detect MCP clients.lnk"
Type: files; Name: "{group}\Обнаружить MCP-клиенты.lnk"
#endif

[Files]
Source: "{#SourceDir}\checksums.sha256"; DestDir: "{tmp}"; Flags: ignoreversion
Source: "{#SourceDir}\ClaudeDesktop\NavisHelper.mcpb"; DestDir: "{app}\ClaudeDesktop"; Flags: ignoreversion
Source: "{#SourceDir}\McpServer\*"; DestDir: "{tmp}\McpServerPayload"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\McpConfigurator\*"; DestDir: "{app}\McpConfigurator"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\tools\*"; DestDir: "{app}\tools"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\SETUP_PROMPT.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SourceDir}\UPDATE_PROMPT.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SourceDir}\manifest.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\mcp-client-config.example.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\NavisHelper.bundle\*"; DestDir: "{#BundleInstallDir}.setup\candidate"; Flags: ignoreversion recursesubdirs createallsubdirs uninsneveruninstall

[Icons]
#ifndef InstallerSmokeTest
Name: "{group}\{cm:ConfigureMcpShortcut}"; Filename: "{app}\McpConfigurator\NavisHelper.McpConfigurator.exe"; \
  Parameters: "--configure --clients {#AutoConfigureClients} --mcp-server ""{app}\McpServer\NavisHelper.McpServer.exe"""
Name: "{group}\{cm:DetectMcpShortcut}"; Filename: "{app}\McpConfigurator\NavisHelper.McpConfigurator.exe"; Parameters: "--detect --mcp-server ""{app}\McpServer\NavisHelper.McpServer.exe"""
Name: "{group}\{cm:ClaudeDesktopShortcut}"; Filename: "{app}\ClaudeDesktop"
#endif

[Run]
#ifndef InstallerSmokeTest
Filename: "{app}\McpConfigurator\NavisHelper.McpConfigurator.exe"; \
  Parameters: "--configure --clients {#AutoConfigureClients} --mcp-server ""{app}\McpServer\NavisHelper.McpServer.exe"""; \
  Description: "{cm:ConfigureMcpClients}"; Flags: postinstall skipifsilent; Check: InstallationSucceeded
#endif

[UninstallRun]
#ifndef InstallerSmokeTest
Filename: "{app}\McpConfigurator\NavisHelper.McpConfigurator.exe"; \
  Parameters: "--remove --clients all --owned-by ""{app}"""; Flags: runhidden skipifdoesntexist; RunOnceId: "RemoveNavisHelperMcpClients"
#endif

[UninstallDelete]
Type: filesandordirs; Name: "{#BundleInstallDir}"
Type: filesandordirs; Name: "{app}\versions"
Type: files; Name: "{app}\versions.lock"
Type: filesandordirs; Name: "{app}\McpServer.legacy-*"
Type: filesandordirs; Name: "{app}\ClaudeDesktop"

[Code]
var
  McpServerActivationFailed: Boolean;
  OwnStage: Boolean;
  Bundle, Stage, Candidate, Previous: String;

function InstallationSucceeded(): Boolean;
begin
  Result := not McpServerActivationFailed;
end;

{ Only the names this setup gives: ".retired" from older versions and ".retired-<number>". }
function IsRetiredName(Suffix: String): Boolean;
var
  Number: Integer;
begin
  Number := StrToIntDef(Copy(Suffix, 10, 9), 0);
  Result := (Suffix = '.retired') or ((Number > 0) and (Suffix = '.retired-' + IntToStr(Number)));
end;

{ Old plugin files that were locked during an earlier update. What is still locked stays for the next one. }
procedure DeleteRetiredBundles(StageDir: String);
var
  Rec: TFindRec;
  StageName, Dir: String;
begin
  StageName := ExtractFileName(StageDir);
  if not FindFirst(StageDir + '.retired*', Rec) then exit;
  try
    repeat
      { A link with such a name leads to a folder that is not ours. }
      if (Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) and (Rec.Attributes and FILE_ATTRIBUTE_REPARSE_POINT = 0) and
        IsRetiredName(Copy(Rec.Name, Length(StageName) + 1, Length(Rec.Name))) then
      begin
        { A retired stage holds the old bundle in "previous"; anything else is not ours, so the folder }
        { itself goes only when it is empty (RemoveDir). }
        Dir := ExtractFilePath(StageDir) + Rec.Name;
        if DirExists(Dir + '\previous') and not DelTree(Dir + '\previous', True, True, True) then
          Log('Old plugin files are still in use: ' + Rec.Name);
        RemoveDir(Dir);
      end;
    until not FindNext(Rec);
  finally
    FindClose(Rec);
  end;
end;

{ A name no earlier update left behind; a fixed name made every later rename fail. }
function RetiredName(): String;
var
  I: Integer;
begin
  I := 1;
  while FileOrDirExists(Stage + '.retired-' + IntToStr(I)) do
    I := I + 1;
  Result := Stage + '.retired-' + IntToStr(I);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if OwnStage then exit;
  Bundle := ExpandConstant('{#BundleInstallDir}');
  Stage := Bundle + '.setup';
  Candidate := Stage + '\candidate';
  Previous := Stage + '\previous';
  { Reserve a sibling directory exclusively. Never overwrite an interrupted swap. }
  if ForceDirectories(ExtractFileDir(Bundle)) then
    OwnStage := CreateDir(Stage);
  if OwnStage then
    DeleteRetiredBundles(Stage)
  else
    Result := FmtMessage(ExpandConstant('{cm:BundleRecovery}'), [Stage]);
end;

procedure DeinitializeSetup();
begin
  if OwnStage and not DirExists(Previous) then
    DelTree(Stage, True, True, True);
end;

function PayloadComplete(): Boolean;
var
  Lines: TArrayOfString;
  I: Integer;
  Rel, Path: String;
  FoundBundle, FoundServer: Boolean;
begin
  Result := False;
  FoundBundle := False;
  FoundServer := False;
  if not LoadStringsFromFile(ExpandConstant('{tmp}\checksums.sha256'), Lines) then exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    if Copy(Lines[I], 65, 2) <> ' *' then exit;
    Rel := Copy(Lines[I], 67, Length(Lines[I]));
    StringChangeEx(Rel, '/', '\', True);
    Path := '';
    if Pos('NavisHelper.bundle\', Rel) = 1 then
    begin
      Path := Candidate + Copy(Rel, Length('NavisHelper.bundle') + 1, Length(Rel));
      if Rel = 'NavisHelper.bundle\PackageContents.xml' then FoundBundle := True;
    end
    else if Pos('McpServer\', Rel) = 1 then
    begin
      Path := ExpandConstant('{tmp}\McpServerPayload') + Copy(Rel, Length('McpServer') + 1, Length(Rel));
      if Rel = 'McpServer\NavisHelper.McpServer.exe' then FoundServer := True;
    end
    else if Pos('McpConfigurator\', Rel) = 1 then Path := ExpandConstant('{app}\') + Rel;
    if Path <> '' then
    begin
      if not FileExists(Path) then exit;
      if CompareText(GetSHA256OfFile(Path), Copy(Lines[I], 1, 64)) <> 0 then exit;
    end;
  end;
  Result := FoundBundle and FoundServer;
end;

function SwitchBundleAndServer(): Boolean;
var
  Code: Integer;
  HadBundle, CandidateMoved: Boolean;
  Retired: String;
begin
  Result := False;
  CandidateMoved := False;
  try
    if not PayloadComplete() then exit;
  except
    Log(GetExceptionMessage());
    exit;
  end;
  HadBundle := DirExists(Bundle);
  if HadBundle and not RenameFile(Bundle, Previous) then exit;
  try
    CandidateMoved := RenameFile(Candidate, Bundle);
    if not CandidateMoved then exit;
    if Exec(ExpandConstant('{app}\McpConfigurator\NavisHelper.McpConfigurator.exe'),
      '--install-server "' + ExpandConstant('{tmp}\McpServerPayload') + '" --install-root "' + ExpandConstant('{app}') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Result := Code = 0;
  finally
    if not Result then
    begin
      if CandidateMoved and not RenameFile(Bundle, Candidate) then
        OwnStage := False;
      if HadBundle and not RenameFile(Previous, Bundle) then
        OwnStage := False;
    end;
  end;
  if Result and HadBundle then
    if not DelTree(Previous, True, True, True) then
    begin
      OwnStage := False;
      Retired := RetiredName();
      if RenameFile(Stage, Retired) then
        Log('Old plugin files retained in ' + Retired)
      else
        Log('Old plugin files retained at ' + Previous);
    end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not SwitchBundleAndServer() then
    begin
      McpServerActivationFailed := True;
      if OwnStage then
        SuppressibleMsgBox(ExpandConstant('{cm:McpServerActivationFailed}'), mbError, MB_OK, IDOK)
      else
        SuppressibleMsgBox(FmtMessage(ExpandConstant('{cm:BundleRecovery}'), [Stage]), mbError, MB_OK, IDOK);
    end;
  end;
end;

{ /SUPPRESSMSGBOXES hides the failure message; the exit code still reports it. }
function GetCustomSetupExitCode(): Integer;
begin
  if McpServerActivationFailed then
    Result := 100
  else
    Result := 0;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    { Remove the junction itself before deleting stored versions. }
    RemoveDir(ExpandConstant('{app}\McpServer'));
    DeleteRetiredBundles(ExpandConstant('{#BundleInstallDir}') + '.setup');
  end;
end;

function IsProcessRunning(ProcessName: string): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  { Full paths: a tasklist.exe or find.exe earlier on PATH must not decide this. The outer quotes
    are the pair cmd /C strips, so the quoted program paths inside reach it intact. }
  if Exec(ExpandConstant('{cmd}'),
    '/C ""' + ExpandConstant('{sys}\tasklist.exe') + '" /FI "IMAGENAME eq ' + ProcessName + '" | "' +
      ExpandConstant('{sys}\find.exe') + '" /I "' + ProcessName + '""',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Result := ResultCode = 0;
  end;
end;

#ifndef SelfContained
function OpenDotNet10DownloadPage(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := ShellExec('', 'https://dotnet.microsoft.com/download/dotnet/10.0/runtime', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

function IsGaDotNet10RuntimeLine(Line: string): Boolean;
var
  Prefix: string;
  Rest: string;
  SpacePos: Integer;
  VersionPart: string;
  DotPos: Integer;
  MinorPart: string;
  PatchPart: string;
  I: Integer;
begin
  Result := False;
  Prefix := 'Microsoft.NETCore.App ';
  if Pos(Prefix, Line) <> 1 then
    exit;

  Rest := TrimLeft(Copy(Line, Length(Prefix) + 1, Length(Line)));
  if Pos('10.', Rest) <> 1 then
    exit;

  SpacePos := Pos(' ', Rest);
  if SpacePos <= 1 then
    exit;

  VersionPart := Copy(Rest, 4, SpacePos - 4);
  DotPos := Pos('.', VersionPart);
  if (DotPos <= 1) or (DotPos >= Length(VersionPart)) then
    exit;

  MinorPart := Copy(VersionPart, 1, DotPos - 1);
  PatchPart := Copy(VersionPart, DotPos + 1, Length(VersionPart) - DotPos);
  for I := 1 to Length(MinorPart) do
    if (MinorPart[I] < '0') or (MinorPart[I] > '9') then
      exit;
  for I := 1 to Length(PatchPart) do
    if (PatchPart[I] < '0') or (PatchPart[I] > '9') then
      exit;

  Result := True;
end;

function CheckDotNet10Runtime(DotNetExe: string): Boolean;
var
  ResultCode: Integer;
  Output: TExecOutput;
  Index: Integer;
begin
  Result := False;
  if ExecAndCaptureOutput(DotNetExe, '--list-runtimes', '', SW_HIDE, ewWaitUntilTerminated, ResultCode, Output) then
  begin
    if (ResultCode = 0) and not Output.Error then
    begin
      for Index := 0 to GetArrayLength(Output.StdOut) - 1 do
      begin
        if IsGaDotNet10RuntimeLine(Output.StdOut[Index]) then
        begin
          Result := True;
          exit;
        end;
      end;
    end;
  end;
end;

function HasDotNet10Runtime(): Boolean;
var
  LocalDotNet: string;
  ProgramFilesDotNet: string;
begin
  Result := False;
  LocalDotNet := ExpandConstant('{localappdata}\Microsoft\dotnet\dotnet.exe');
  ProgramFilesDotNet := ExpandConstant('{pf}\dotnet\dotnet.exe');

  if FileExists(LocalDotNet) and CheckDotNet10Runtime(LocalDotNet) then
  begin
    Result := True;
    exit;
  end;

  if FileExists(ProgramFilesDotNet) and CheckDotNet10Runtime(ProgramFilesDotNet) then
  begin
    Result := True;
    exit;
  end;

  Result := CheckDotNet10Runtime('dotnet');
end;
#endif

function HasLegacyMachineWideInstall(): Boolean;
begin
  Result :=
    DirExists(ExpandConstant('{commonappdata}\Autodesk\ApplicationPlugins\NavisHelper.bundle')) or
    DirExists(ExpandConstant('{autopf}\NavisHelper'));
end;

function InitializeSetup(): Boolean;
begin
#ifndef InstallerSmokeTest
  if IsProcessRunning('Roamer.exe') then
  begin
    SuppressibleMsgBox(ExpandConstant('{cm:CloseNavisworksBeforeInstall}'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;

  if HasLegacyMachineWideInstall() then
  begin
    SuppressibleMsgBox(ExpandConstant('{cm:LegacyMachineWideInstallDetected}'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;

#ifndef SelfContained
  if not HasDotNet10Runtime() then
  begin
    if SuppressibleMsgBox(ExpandConstant('{cm:DotNet10RuntimeRequired}'), mbError, MB_YESNO, IDNO) = IDYES then
      OpenDotNet10DownloadPage();
    Result := False;
    exit;
  end;
#endif
#endif

  Result := True;
end;

function InitializeUninstall(): Boolean;
begin
#ifndef InstallerSmokeTest
  { Navisworks keeps the plugin DLLs loaded; removing them under it fails half-way. }
  if IsProcessRunning('Roamer.exe') then
  begin
    SuppressibleMsgBox(ExpandConstant('{cm:CloseNavisworksBeforeUninstall}'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
#endif

  Result := True;
end;

[CustomMessages]
english.ConfigureMcpClients=Connect NavisHelper to the AI apps on this computer (all except Claude Desktop)
english.ConfigureMcpShortcut=Connect NavisHelper to AI apps
english.DetectMcpShortcut=Show which AI apps were found
english.ClaudeDesktopShortcut=NavisHelper extension for Claude Desktop
english.McpServerActivationFailed=The plugin and MCP update failed. The previous plugin state was restored. Close Navisworks and AI apps and run setup again.
english.BundleRecovery=Close Navisworks and other setup processes. Check %1 for an interrupted update. If present, move this folder to a safe location before retrying. Keep any previous plugin backup until recovery is complete.
english.CloseNavisworksBeforeInstall=Close Autodesk Navisworks and run the setup again.
english.CloseNavisworksBeforeUninstall=Close Autodesk Navisworks and remove NavisHelper again.
english.DotNet10RuntimeRequired=NavisHelper needs the free Microsoft .NET 10 Runtime to work with AI apps. Open the Microsoft download page? Install it, then run the NavisHelper setup again. Choose No to cancel.
english.LegacyMachineWideInstallDetected=An old NavisHelper installation for all users was found in Program Files or ProgramData. The new version installs for your account only and cannot remove the old one. Ask your computer administrator to run tools\remove_machinewide_bundle.ps1 -Force from the NavisHelper ZIP in PowerShell opened as administrator, then run the setup again.
russian.ConfigureMcpClients=Подключить NavisHelper к AI-программам на этом компьютере (кроме Claude Desktop)
russian.ConfigureMcpShortcut=Подключить NavisHelper к AI-программам
russian.DetectMcpShortcut=Показать найденные AI-программы
russian.ClaudeDesktopShortcut=Расширение NavisHelper для Claude Desktop
russian.McpServerActivationFailed=Не удалось обновить плагин и MCP. Прежнее состояние плагина восстановлено. Закройте Navisworks и программы с ИИ, затем повторите установку.
russian.BundleRecovery=Закройте Navisworks и другие установщики. Если после сбоя осталась папка %1, перенесите её в безопасное место перед повторной установкой. Сохраните резервную копию плагина до завершения восстановления.
russian.CloseNavisworksBeforeInstall=Закройте Autodesk Navisworks и запустите установку ещё раз.
russian.CloseNavisworksBeforeUninstall=Закройте Autodesk Navisworks и удалите NavisHelper ещё раз.
russian.DotNet10RuntimeRequired=Для работы NavisHelper с AI-программами нужен бесплатный компонент Microsoft .NET 10 Runtime. Открыть страницу загрузки Microsoft? Установите его и запустите установку NavisHelper ещё раз. «Нет» — отменить установку.
russian.LegacyMachineWideInstallDetected=На компьютере осталась старая установка NavisHelper для всех пользователей (в Program Files или ProgramData). Новая версия ставится только для вашей учётной записи и не может удалить старую сама. Попросите администратора компьютера выполнить tools\remove_machinewide_bundle.ps1 -Force из ZIP-архива NavisHelper в PowerShell, запущенном от имени администратора, затем запустите установку ещё раз.

[Messages]
english.FinishedLabel=NavisHelper is installed. Next steps:%n%n1. Open Navisworks. The ribbon gets a NavisHelper tab; its NavisHelper button opens the panel.%n2. Click Finish, then restart the AI apps you use (Claude Code, Codex, Cursor and others). If the box below is checked, clicking Finish also connects NavisHelper to them.%n3. Claude Desktop: open Settings → Desktop app → Extensions → Manage → Advanced settings → Install Extension… and pick NavisHelper.mcpb (the older app: Settings → Extensions), then restart Claude Desktop. The Start-menu shortcut "NavisHelper extension for Claude Desktop" opens its folder.
russian.FinishedLabel=NavisHelper установлен. Что дальше:%n%n1. Откройте Navisworks. На ленте появится вкладка NavisHelper, а кнопка NavisHelper на ней открывает панель.%n2. Нажмите «Завершить», затем перезапустите AI-программы, которыми пользуетесь (Claude Code, Codex, Cursor и другие). Если флажок ниже включён, при нажатии «Завершить» NavisHelper подключится к ним.%n3. Claude Desktop: откройте Settings → Desktop app → Extensions → Manage → Advanced settings → Install Extension… и укажите NavisHelper.mcpb (в старых версиях: Settings → Extensions), затем перезапустите Claude Desktop. Папку с ним открывает ярлык «Расширение NavisHelper для Claude Desktop» в меню «Пуск».
english.FinishedLabelNoIcons=NavisHelper is installed. Next steps:%n%n1. Open Navisworks. The ribbon gets a NavisHelper tab; its NavisHelper button opens the panel.%n2. Click Finish, then restart the AI apps you use (Claude Code, Codex, Cursor and others). If the box below is checked, clicking Finish also connects NavisHelper to them.%n3. Claude Desktop: open Settings → Desktop app → Extensions → Manage → Advanced settings → Install Extension… and pick NavisHelper.mcpb (the older app: Settings → Extensions) from the ClaudeDesktop folder of the NavisHelper installation (by default %LOCALAPPDATA%\NavisHelper\ClaudeDesktop), then restart Claude Desktop.
russian.FinishedLabelNoIcons=NavisHelper установлен. Что дальше:%n%n1. Откройте Navisworks. На ленте появится вкладка NavisHelper, а кнопка NavisHelper на ней открывает панель.%n2. Нажмите «Завершить», затем перезапустите AI-программы, которыми пользуетесь (Claude Code, Codex, Cursor и другие). Если флажок ниже включён, при нажатии «Завершить» NavisHelper подключится к ним.%n3. Claude Desktop: откройте Settings → Desktop app → Extensions → Manage → Advanced settings → Install Extension… и укажите NavisHelper.mcpb (в старых версиях: Settings → Extensions) из папки ClaudeDesktop в папке установки NavisHelper (по умолчанию %LOCALAPPDATA%\NavisHelper\ClaudeDesktop), затем перезапустите Claude Desktop.
