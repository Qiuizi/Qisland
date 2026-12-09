; Qisland 安装程序（Inno Setup 6.5+）
; 简体中文界面：Inno Setup 官方安装包不带 ChineseSimplified.isl（只在 issrc 的 Unofficial 译本里），
; 所以仓库附带一份 installer\Languages\ChineseSimplified.isl（取自 issrc is-6_7_3）；编译器目录里有同名文件时优先用编译器的。
;
; 平时不用手动编译：scripts\release.ps1 检测到 ISCC.exe 时会基于自带运行时的发布目录自动打出
; releases\Qisland-<版本>-Setup.exe。手动编译（在仓库根目录）：
;   ISCC.exe /DAppVersion=5.0.0 /DAppVersionNumeric=5.0.0.0 /DSourceDir=..\publish\Qisland-full installer\Qisland.iss
;
; 约定（和 src\Qisland.Core\SetupInfo.cs 一致，自检逐项比对）：
; · AppId 固定，覆盖安装 / 升级 / 卸载都认它；
; · 默认装到 {localappdata}\Programs\Qisland，免管理员；程序目录可写，应用内自动更新能直接覆盖；
; · 装的是自带 .NET 8 运行时的全量发布（有 hostfxr.dll），更新器据此只挑 -full-x64.zip；
; · 用户数据在 {userappdata}\Qisland，卸载时默认保留，只在你点「是」时才删。

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#ifndef AppVersionNumeric
  #define AppVersionNumeric "0.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\Qisland-full"
#endif
#ifndef OutputDir
  #define OutputDir "..\releases"
#endif
#define AppName "Qisland"
#define AppExe "Qisland.exe"
#define AppIdGuid "835DC0CA-BDF5-4972-AAA4-1BC585564F72"

#if FileExists(AddBackslash(CompilerPath) + "Languages\ChineseSimplified.isl")
  #define HaveChinese
  #define ChineseIsl "compiler:Languages\ChineseSimplified.isl"
#elif FileExists(AddBackslash(SourcePath) + "Languages\ChineseSimplified.isl")
  #define HaveChinese
  #define ChineseIsl AddBackslash(SourcePath) + "Languages\ChineseSimplified.isl"
#else
  #pragma message "ChineseSimplified.isl not found (neither in the compiler nor in installer\Languages). The installer will be English only."
#endif

[Setup]
AppId={{{#AppIdGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Qisland
AppPublisherURL=https://github.com/Qiuizi/Qisland
AppSupportURL=https://github.com/Qiuizi/Qisland/issues
AppUpdatesURL=https://github.com/Qiuizi/Qisland/releases
AppCopyright=MIT License
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductVersion={#AppVersionNumeric}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={localappdata}\Programs\Qisland
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
UsePreviousTasks=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=Qisland-{#AppVersion}-Setup
SetupIconFile=..\src\Qisland.App\Assets\qisland.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter={#AppExe}
RestartApplications=no
ShowLanguageDialog=auto
SetupLogging=yes
UninstallLogMode=overwrite

[Languages]
#ifdef HaveChinese
Name: "chinesesimplified"; MessagesFile: "{#ChineseIsl}"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.GroupExtras=Extras:
english.TaskDesktop=Create a &desktop shortcut
english.TaskAutostart=Start Qisland when I sign in to Windows
english.LaunchNow=Launch Qisland now
english.AppRunning=Qisland is running. It needs to close before setup can continue.%n%nClick OK to close it now (your data is kept).
english.AppRunningUninstall=Qisland is running. Click OK to close it and continue uninstalling.
english.AskDeleteData=Also delete your Qisland settings and data?%n%n%1%n%nChoose No to keep them (recommended if you may reinstall later).
english.SnapshotFailed=Cannot verify or back up the existing Qisland uninstaller before upgrading (%1). Setup stopped without modifying any files or uninstall entries.
english.HandoffFailed=Could not complete the update handoff with Qisland. Setup stopped before copying program files.
english.RollbackVerifyFailed=Upgrade did not complete and restoring the previous uninstaller was incomplete (%1). Recovery files were preserved in:%n%2
english.RollbackPreserveFailed=Upgrade did not complete, restoring the previous uninstaller was incomplete (%1), and exporting verified recovery files also failed (%2). Please reinstall Qisland from the official release page.
#ifdef HaveChinese
chinesesimplified.GroupExtras=附加选项：
chinesesimplified.TaskDesktop=创建桌面快捷方式(&D)
chinesesimplified.TaskAutostart=登录 Windows 时自动启动 Qisland
chinesesimplified.LaunchNow=立即启动 Qisland
chinesesimplified.AppRunning=Qisland 正在运行，需要先关闭它才能继续安装。%n%n点「确定」自动关闭（你的数据不会受影响）。
chinesesimplified.AppRunningUninstall=Qisland 正在运行。点「确定」关闭它并继续卸载。
chinesesimplified.AskDeleteData=要一并删除 Qisland 的设置和数据吗？%n%n%1%n%n选「否」会保留它们（以后重装还能接着用，推荐）。
chinesesimplified.SnapshotFailed=升级前无法核验或完整备份现有 Qisland 卸载入口与日志（%1）。已立即停止安装，原有文件与卸载入口保持不变。
chinesesimplified.HandoffFailed=无法完成与 Qisland 的更新交接。安装已在复制程序文件前停止。
chinesesimplified.RollbackVerifyFailed=覆盖安装未完成，且恢复原有卸载入口时部分校验未通过（%1）。恢复材料已完整保留并校验通过：%n%2
chinesesimplified.RollbackPreserveFailed=覆盖安装未完成，恢复原有卸载入口时部分校验未通过（%1），且恢复材料导出或校验也未成功（%2）。请保留现场后从官方发布页重新安装。
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:GroupExtras}"; Flags: unchecked
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:GroupExtras}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: CanInstallStageProceed; AfterInstall: MarkFilesInstalled

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; 和程序自己的约定一致：HKCU\...\Run 里的 Qisland = "<程序>" --autostart；静默覆盖升级保留现行自启状态，主动勾选安装时才按归属写入
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Qisland"; ValueData: """{app}\{#AppExe}"" --autostart"; Tasks: autostart; Check: ShouldWriteRunAutostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent; Check: DidSetupSucceed
Filename: "{app}\{#AppExe}"; Flags: nowait postinstall skipifnotsilent; Check: ShouldRelaunchAfterSilentUpdate

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  UninstallRegSubkey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + '{#AppIdGuid}' + '}_is1';
  TH32CS_SNAPPROCESS = $00000002;
  PROCESS_QUERY_LIMITED_INFORMATION = $1000;
  INVALID_HANDLE_VALUE_U32 = $FFFFFFFF;
  INVALID_FILE_ATTRIBUTES_U32 = $FFFFFFFF;
  FILE_SHARE_ALL = $00000007;
  FILE_FLAG_BACKUP_SEMANTICS = $02000000;
  MOVEFILE_REPLACE_EXISTING = $00000001;
  MOVEFILE_WRITE_THROUGH = $00000008;
  InstallManifestName = 'qisland-files.json';
  AutostartStateName = 'autostart.state';

type
  TProcessEntry32W = record
    dwSize: DWORD;
    cntUsage: DWORD;
    th32ProcessID: DWORD;
    th32DefaultHeapID: DWORD;
    th32ModuleID: DWORD;
    cntThreads: DWORD;
    th32ParentProcessID: DWORD;
    pcPriClassBase: Longint;
    dwFlags: DWORD;
    szExeFile: array[0..259] of WideChar;
  end;

  TManifestEntry = record
    FullPath: String;
    Sha256: String;
  end;
  TManifestEntryList = array of TManifestEntry;

  TRegBackupItem = record
    Name: String;
    IsDWord: Boolean;
    StrVal: String;
    DWordVal: DWORD;
  end;
  TRegBackupItemList = array of TRegBackupItem;

var
  UninstallManifestValid: Boolean;
  UninstallManifestEntries: TManifestEntryList;
  UninstallAppDir: String;
  PreInstallWasExisting: Boolean;
  PreInstallEvaluated: Boolean;
  LegacyLogResetOk: Boolean;
  ManifestMigrationOk: Boolean;
  PreInstallOwnedUninstaller: Boolean;
  EnteredInstallStep: Boolean;
  PreRollbackValid: Boolean;
  PreRollbackRoot: Integer;
  PreRollbackAppDir: String;
  PreRollbackRecoveryDir: String;
  PreRollbackPhase: String;
  PreRollbackHadExe: Boolean;
  PreRollbackHadDat: Boolean;
  PreRollbackExe: String;
  PreRollbackDat: String;
  PreRollbackMsg: String;
  PreRollbackBakExe: String;
  PreRollbackBakDat: String;
  PreRollbackBakMsg: String;
  PreRollbackExeSha256: String;
  PreRollbackDatSha256: String;
  PreRollbackHadMsg: Boolean;
  PreRollbackMsgSha256: String;
  PreRollbackHadManifest: Boolean;
  PreRollbackBakManifest: String;
  PreRollbackManifestSha256: String;
  PreRollbackHadCleanOne: Boolean;
  PreRollbackParsedRaw: AnsiString;
  PreRollbackParsedStream: AnsiString;
  PreRollbackNumRecs: Integer;
  PreRollbackCodeCnt: Integer;
  PreRollbackHasLegacy: Boolean;
  PreRollbackFileCands: TArrayOfString;
  PreRollbackRegItems: TRegBackupItemList;
  SetupSucceededAll: Boolean;
  InstallStageAborted: Boolean;
  AppClosedBySetup: Boolean;
  FilesInstalledAny: Boolean;
  PreInstallFailureDetail: String;
  PreInstallAppExeExisted: Boolean;
  PreInstallAppExeSha256: String;
  UniqueStageCounter: Integer;

function CreateToolhelp32Snapshot(dwFlags, th32ProcessID: DWORD): THandle;
  external 'CreateToolhelp32Snapshot@kernel32.dll stdcall';
function Process32FirstW(hSnapshot: THandle; var lppe: TProcessEntry32W): BOOL;
  external 'Process32FirstW@kernel32.dll stdcall';
function Process32NextW(hSnapshot: THandle; var lppe: TProcessEntry32W): BOOL;
  external 'Process32NextW@kernel32.dll stdcall';
function OpenProcess(dwDesiredAccess: DWORD; bInheritHandle: BOOL; dwProcessId: DWORD): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageNameW(hProcess: THandle; dwFlags: DWORD; lpExeName: String; var lpdwSize: DWORD): BOOL;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';
function GetFullPathNameW(lpFileName: String; nBufferLength: DWORD; lpBuffer: String; lpFilePart: DWORD): DWORD;
  external 'GetFullPathNameW@kernel32.dll stdcall';
function ExpandEnvironmentStringsW(lpSrc: String; lpDst: String; nSize: DWORD): DWORD;
  external 'ExpandEnvironmentStringsW@kernel32.dll stdcall';
function MultiByteToWideChar(CodePage: UINT; dwFlags: DWORD; lpMultiByteStr: AnsiString; cbMultiByte: Integer; lpWideCharStr: String; cchWideChar: Integer): Integer;
  external 'MultiByteToWideChar@kernel32.dll stdcall';
function CreateFileW(lpFileName: String; dwDesiredAccess, dwShareMode, lpSecurityAttributes, dwCreationDisposition, dwFlagsAndAttributes, hTemplateFile: DWORD): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function WriteFileBytes(hFile: THandle; var lpBuffer: Byte; nNumberOfBytesToWrite: DWORD; var lpNumberOfBytesWritten: DWORD; lpOverlapped: DWORD): BOOL;
  external 'WriteFile@kernel32.dll stdcall';
function GetFileAttributesW(lpFileName: String): DWORD;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function GetFinalPathNameByHandleW(hFile: THandle; lpszFilePath: String; cchFilePath, dwFlags: DWORD): DWORD;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';
function MoveFileExW(lpExistingFileName, lpNewFileName: String; dwFlags: DWORD): BOOL;
  external 'MoveFileExW@kernel32.dll stdcall';
function GetCurrentProcessId(): DWORD;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function DataDir(): String;
begin
  Result := ExpandConstant('{userappdata}\Qisland');
end;

function NormalizeFullPath(const S: String): String;
var
  T, Buf: String;
  N: DWORD;
begin
  Result := '';
  T := Trim(S);
  if T = '' then Exit;
  StringChangeEx(T, '/', '\', True);
  SetLength(Buf, 2048);
  N := GetFullPathNameW(T, 2048, Buf, 0);
  if (N > 0) and (N < 2048) then
    Result := Copy(Buf, 1, N)
  else
    Result := T;
  Result := RemoveBackslashUnlessRoot(Result);
end;

function ExpandEnvVars(const S: String): String;
var
  Buf: String;
  N: DWORD;
begin
  Result := S;
  if Pos('%', S) = 0 then Exit;
  SetLength(Buf, 2048);
  N := ExpandEnvironmentStringsW(S, Buf, 2048);
  if (N > 0) and (N <= 2048) then
    Result := Copy(Buf, 1, N - 1);
end;

function IsSameExePath(const A, B: String): Boolean;
var
  NA, NB: String;
begin
  NA := NormalizeFullPath(A);
  NB := NormalizeFullPath(B);
  Result := (NA <> '') and (NB <> '') and (CompareText(NA, NB) = 0);
end;

function ExtractExeFromCommand(const Cmd: String): String;
var
  S, LowerS, Candidate: String;
  P, EndQ, NextPos: Integer;
  AfterCh: Char;
begin
  Result := '';
  S := Trim(Cmd);
  if S = '' then Exit;
  if S[1] = '"' then
  begin
    EndQ := 0;
    for P := 2 to Length(S) do
    begin
      if S[P] = '"' then
      begin
        EndQ := P;
        Break;
      end;
    end;
    if EndQ > 2 then
      Result := Trim(Copy(S, 2, EndQ - 2));
    Exit;
  end;
  LowerS := Lowercase(S);
  NextPos := 1;
  while NextPos <= Length(LowerS) do
  begin
    P := Pos('.exe', Copy(LowerS, NextPos, Length(LowerS) - NextPos + 1));
    if P = 0 then Exit;
    P := NextPos + P - 1;
    if P > 1 then
    begin
      if P + 4 > Length(S) then
      begin
        Result := Copy(S, 1, P + 3);
        Exit;
      end;
      AfterCh := S[P + 4];
      if (AfterCh = ' ') or (AfterCh = #9) then
      begin
        Candidate := Copy(S, 1, P + 3);
        Result := Candidate;
        Exit;
      end;
    end;
    NextPos := P + 4;
  end;
end;

function QueryProcessImagePath(Pid: DWORD): String;
var
  H: THandle;
  Buf: String;
  Sz: DWORD;
begin
  Result := '';
  H := OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, Pid);
  if H = 0 then Exit;
  try
    Sz := 1024;
    SetLength(Buf, Sz);
    if QueryFullProcessImageNameW(H, 0, Buf, Sz) then
      if Sz > 0 then
        Result := Copy(Buf, 1, Sz);
  finally
    CloseHandle(H);
  end;
end;

procedure FindOurRunningPids(var Pids: array of DWORD; var Count: Integer);
var
  Snap: THandle;
  PE: TProcessEntry32W;
  TargetExe, ExePath: String;
  Ok: BOOL;
begin
  Count := 0;
  SetArrayLength(Pids, 0);
  TargetExe := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if TargetExe = '' then Exit;
  Snap := CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
  if Snap = INVALID_HANDLE_VALUE_U32 then Exit;
  try
    PE.dwSize := SizeOf(PE);
    Ok := Process32FirstW(Snap, PE);
    while Ok do
    begin
      if PE.th32ProcessID <> 0 then
      begin
        ExePath := QueryProcessImagePath(PE.th32ProcessID);
        if (ExePath <> '') and IsSameExePath(ExePath, TargetExe) then
        begin
          SetArrayLength(Pids, Count + 1);
          Pids[Count] := PE.th32ProcessID;
          Count := Count + 1;
        end;
      end;
      Ok := Process32NextW(Snap, PE);
    end;
  finally
    CloseHandle(Snap);
  end;
end;

function IsAppRunning(): Boolean;
var
  Pids: array of DWORD;
  Count: Integer;
begin
  FindOurRunningPids(Pids, Count);
  Result := Count > 0;
end;

{ 先礼后兵：按规范化完整映像路径精确匹配 PID，温和退出后超时再按 PID 强制结束，绝不波及其他安装 }
procedure CloseRunningApp();
var
  Pids: array of DWORD;
  Count, I, Code: Integer;
begin
  FindOurRunningPids(Pids, Count);
  if Count = 0 then Exit;
  for I := 0 to Count - 1 do
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/PID ' + IntToStr(Pids[I]), '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 20 do
  begin
    FindOurRunningPids(Pids, Count);
    if Count = 0 then Exit;
    Sleep(250);
  end;
  FindOurRunningPids(Pids, Count);
  for I := 0 to Count - 1 do
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /PID ' + IntToStr(Pids[I]), '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(600);
end;

function IsExistingInstallation(): Boolean; forward;
procedure ResetPreRollbackSnapshot(); forward;
function PrepareRollbackSnapshotAndVerify(var ErrMsg: String): Boolean; forward;
function SaveUtf8LinesAtomic(const Dir, TargetPath: String; const Lines: TArrayOfString): Boolean; forward;
function ReadUtf8FileText(const Path: String; var Text: String): Boolean; forward;
function TrySafeSha256(const FilePath: String; var ShaOut: String): Boolean; forward;
procedure CleanupPersistentRecoveryDir(const RecDir: String); forward;

function WaitForAppHandoff(const AttemptId: String): Boolean;
var
  AckPath, AckDir, ProceedPath, Signal: String;
  Lines: TArrayOfString;
  I: Integer;
  CanProceed: Boolean;
begin
  Result := False;
  AckPath := Trim(ExpandConstant('{param:QISLAND_HANDOFF_ACK|}'));
  if AckPath = '' then Exit;
  AckDir := ExtractFileDir(AckPath);
  if (AckDir = '') or (not ForceDirectories(AckDir)) then Exit;
  SetArrayLength(Lines, 4);
  Lines[0] := 'Format=qisland-setup-ack/2';
  Lines[1] := 'AttemptId=' + AttemptId;
  Lines[2] := 'AppDir=' + NormalizeFullPath(ExpandConstant('{app}'));
  Lines[3] := 'SetupPid=' + IntToStr(GetCurrentProcessId());
  if not SaveUtf8LinesAtomic(AckDir, AckPath, Lines) then Exit;
  ProceedPath := AckPath + '.go';
  CanProceed := False;
  for I := 1 to 150 do
  begin
    CanProceed := ReadUtf8FileText(ProceedPath, Signal) and (Trim(Signal) = AttemptId);
    if CanProceed and (not IsAppRunning()) then
    begin
      Result := True;
      Break;
    end;
    Sleep(100);
  end;
  if CanProceed then DeleteFile(ProceedPath);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  SnapErr, AppExePath, ExeSha, AttemptId: String;
  Canceled: Boolean;
begin
  Result := '';
  EnteredInstallStep := False;
  InstallStageAborted := False;
  AppClosedBySetup := False;
  FilesInstalledAny := False;
  PreInstallFailureDetail := '';
  PreInstallAppExeExisted := False;
  PreInstallAppExeSha256 := '';
  AppExePath := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if (AppExePath <> '') and FileExists(AppExePath) then
  begin
    PreInstallAppExeExisted := True;
    if TrySafeSha256(AppExePath, ExeSha) then
      PreInstallAppExeSha256 := ExeSha;
  end;

  PreInstallWasExisting := IsExistingInstallation();
  PreInstallEvaluated := True;
  if not PrepareRollbackSnapshotAndVerify(SnapErr) then
  begin
    { Stop BEFORE closing running app or modifying files when pre-install snapshot/recovery fails }
    PreInstallFailureDetail := SnapErr;
    Result := SnapErr;
    Exit;
  end;

  AttemptId := Trim(ExpandConstant('{param:QISLAND_ATTEMPT|}'));
  if AttemptId <> '' then
  begin
    if not WaitForAppHandoff(AttemptId) then
    begin
      PreInstallFailureDetail := CustomMessage('HandoffFailed');
      Result := PreInstallFailureDetail;
    end;
  end
  else if IsAppRunning() then
  begin
    Canceled := False;
    if not WizardSilent() then
      if MsgBox(CustomMessage('AppRunning'), mbConfirmation, MB_OKCANCEL) <> IDOK then
        Canceled := True;
    if Canceled then
    begin
      PreInstallFailureDetail := 'cancelled_by_user';
      if PreRollbackValid and (PreRollbackPhase = 'snapshot') then
        CleanupPersistentRecoveryDir(PreRollbackRecoveryDir);
      Result := CustomMessage('AppRunning');
      Exit;
    end;
    CloseRunningApp();
    AppClosedBySetup := True;
  end;
end;

function CanClaimRunAutostart(): Boolean;
var
  V, Exe, OurExe: String;
begin
  Result := True;
  if not RegQueryStringValue(HKCU, RunKey, 'Qisland', V) then Exit;
  if Trim(V) = '' then Exit;
  Exe := ExtractExeFromCommand(V);
  if (Exe = '') or (CompareText(ExtractFileName(Exe), '{#AppExe}') <> 0) then
  begin
    Result := False;
    Exit;
  end;
  OurExe := ExpandConstant('{app}\{#AppExe}');
  if IsSameExePath(Exe, OurExe) then Exit;
  if FileExists(Exe) then Result := False;
end;

{ 解析 Run 值里的实际可执行文件并与本安装完整路径比对；无法确认归属时保留现状 }
procedure RemoveRunValueIfOurs();
var
  V, Exe: String;
begin
  if RegQueryStringValue(HKCU, RunKey, 'Qisland', V) then
  begin
    Exe := ExtractExeFromCommand(V);
    if (Exe <> '') and IsSameExePath(Exe, ExpandConstant('{app}\{#AppExe}')) then
      RegDeleteValue(HKCU, RunKey, 'Qisland');
  end;
end;

function CountSubstrCI(const HaystackLower, NeedleLower: String): Integer;
var
  P, NextPos: Integer;
begin
  Result := 0;
  NextPos := 1;
  while NextPos <= Length(HaystackLower) do
  begin
    P := Pos(NeedleLower, Copy(HaystackLower, NextPos, Length(HaystackLower) - NextPos + 1));
    if P = 0 then Exit;
    Result := Result + 1;
    NextPos := NextPos + P + Length(NeedleLower) - 1;
  end;
end;

function ExtractSingleTagText(const Xml, TagName: String): String;
var
  LowerXml, OpenTag, CloseTag: String;
  PStart, PEnd, PBody: Integer;
begin
  Result := '';
  LowerXml := Lowercase(Xml);
  OpenTag := '<' + Lowercase(TagName);
  CloseTag := '</' + Lowercase(TagName) + '>';
  PStart := Pos(OpenTag, LowerXml);
  if PStart = 0 then Exit;
  PBody := Pos('>', Copy(LowerXml, PStart, Length(LowerXml) - PStart + 1));
  if PBody = 0 then Exit;
  PBody := PStart + PBody;
  PEnd := Pos(CloseTag, Copy(LowerXml, PBody, Length(LowerXml) - PBody + 1));
  if PEnd = 0 then Exit;
  Result := Copy(Xml, PBody, PEnd - 1);
end;

function DecodeXmlBasic(S: String): String;
begin
  StringChangeEx(S, '&quot;', '"', True);
  StringChangeEx(S, '&apos;', '''', True);
  StringChangeEx(S, '&lt;', '<', True);
  StringChangeEx(S, '&gt;', '>', True);
  StringChangeEx(S, '&amp;', '&', True);
  Result := S;
end;

function TaskXmlMatchesOurExe(const Xml, OurExe: String): Boolean;
var
  LowerXml, ActionsXml, LowerActions, CmdRaw, CmdPath: String;
begin
  Result := False;
  LowerXml := Lowercase(Xml);
  if CountSubstrCI(LowerXml, '<actions') <> 1 then Exit;
  ActionsXml := ExtractSingleTagText(Xml, 'Actions');
  if ActionsXml = '' then Exit;
  LowerActions := Lowercase(ActionsXml);
  if CountSubstrCI(LowerActions, '<exec') <> 1 then Exit;
  if (Pos('<comhandler', LowerActions) > 0) or (Pos('<sendemail', LowerActions) > 0) or (Pos('<showmessage', LowerActions) > 0) then Exit;
  if CountSubstrCI(LowerActions, '<command') <> 1 then Exit;
  CmdRaw := Trim(DecodeXmlBasic(ExtractSingleTagText(ActionsXml, 'Command')));
  if (Length(CmdRaw) >= 2) and (CmdRaw[1] = '"') and (CmdRaw[Length(CmdRaw)] = '"') then
    CmdRaw := Trim(Copy(CmdRaw, 2, Length(CmdRaw) - 2));
  if CmdRaw = '' then Exit;
  CmdPath := ExpandEnvVars(CmdRaw);
  Result := IsSameExePath(CmdPath, OurExe);
end;

{ 核对根任务 \Qisland 的任务路径与唯一 Exec 动作；指向本安装才删除，无法确认归属时保留现状 }
procedure RemoveLogonTaskIfOurs();
var
  Tmp, Xml: String;
  RawBytes: AnsiString;
  Lines: TArrayOfString;
  Code, I, WideLen: Integer;
begin
  Tmp := AddBackslash(GetTempDir()) + 'qisland-task-' + GetDateTimeString('yyyymmddhhnnss', '-', '-') + '.xml';
  DeleteFile(Tmp);
  try
    if Exec(ExpandConstant('{cmd}'), '/C ""' + ExpandConstant('{sys}\schtasks.exe') + '" /query /tn \Qisland /xml > "' + Tmp + '""', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    begin
      if Code = 0 then
      begin
        Xml := '';
        if LoadStringFromFile(Tmp, RawBytes) and (Length(RawBytes) > 0) then
        begin
          WideLen := MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), '', 0);
          if WideLen > 0 then
          begin
            SetLength(Xml, WideLen);
            if MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), Xml, WideLen) <= 0 then Xml := '';
          end;
        end;
        if (Xml = '') and LoadStringsFromFile(Tmp, Lines) then
          for I := 0 to GetArrayLength(Lines) - 1 do Xml := Xml + Lines[I] + #10;
        if (Xml <> '') and TaskXmlMatchesOurExe(Xml, ExpandConstant('{app}\{#AppExe}')) then
          Exec(ExpandConstant('{sys}\schtasks.exe'), '/delete /tn \Qisland /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
      end;
    end;
  finally
    DeleteFile(Tmp);
  end;
end;

function CanInstallStageProceed(): Boolean;
begin
  Result := not InstallStageAborted;
end;

procedure MarkFilesInstalled();
begin
  FilesInstalledAny := True;
end;

function DidSetupSucceed(): Boolean;
begin
  Result := SetupSucceededAll and (not InstallStageAborted);
end;

function ShouldRelaunchAfterSilentUpdate(): Boolean;
begin
  Result := SetupSucceededAll and (not InstallStageAborted) and (ExpandConstant('{param:QISLAND_RELAUNCH|0}') = '1');
end;

function ReadUtf8FileText(const Path: String; var Text: String): Boolean;
var
  RawBytes: AnsiString;
  WideLen: Integer;
begin
  Result := False;
  Text := '';
  if not FileExists(Path) then Exit;
  if not LoadStringFromFile(Path, RawBytes) then Exit;
  Result := True;
  if Length(RawBytes) = 0 then Exit;
  WideLen := MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), '', 0);
  if WideLen > 0 then
  begin
    SetLength(Text, WideLen);
    if MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), Text, WideLen) <= 0 then Text := '';
  end;
  if (Text <> '') and (Ord(Text[1]) = $FEFF) then
    Text := Copy(Text, 2, Length(Text) - 1);
end;

procedure SplitNonEmptyLines(const S: String; var Lines: TArrayOfString);
var
  Norm, Line: String;
  I, N, Count: Integer;
  Ch: Char;
begin
  SetArrayLength(Lines, 0);
  Count := 0;
  Norm := S;
  StringChangeEx(Norm, #13#10, #10, True);
  N := Length(Norm);
  Line := '';
  for I := 1 to N + 1 do
  begin
    if I <= N then Ch := Norm[I] else Ch := #10;
    if (Ch = #10) or (Ch = #13) then
    begin
      Line := Trim(Line);
      if Line <> '' then
      begin
        SetArrayLength(Lines, Count + 1);
        Lines[Count] := Line;
        Count := Count + 1;
      end;
      Line := '';
    end
    else
      Line := Line + Ch;
  end;
end;

procedure ParseAutostartStateLine(const Raw: String; var IsOn: Boolean; var LineExe: String; var Valid: Boolean);
var
  T: String;
begin
  Valid := False;
  IsOn := False;
  LineExe := '';
  T := Trim(Raw);
  if T = '' then Exit;
  if CompareText(Copy(T, 1, 4), 'off|') = 0 then
  begin
    IsOn := False;
    LineExe := NormalizeFullPath(Copy(T, 5, Length(T) - 4));
  end
  else if CompareText(Copy(T, 1, 3), 'on|') = 0 then
  begin
    IsOn := True;
    LineExe := NormalizeFullPath(Copy(T, 4, Length(T) - 3));
  end
  else
  begin
    IsOn := False;
    LineExe := NormalizeFullPath(T);
  end;
  Valid := LineExe <> '';
end;

function TryAutostartStateSetOurExe(Enable: Boolean): Boolean;
var
  StatePath, Exe, Content, Prefix, LineExe, DataDirPath: String;
  Lines, OutLines: TArrayOfString;
  I, OutCount: Integer;
  Already, LineOn, LineValid: Boolean;
begin
  Result := False;
  DataDirPath := DataDir();
  StatePath := DataDirPath + '\' + AutostartStateName;
  Exe := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if Exe = '' then Exit;
  if Enable then Prefix := 'on|' else Prefix := 'off|';
  if not ForceDirectories(DataDirPath) then Exit;
  SetArrayLength(OutLines, 0);
  OutCount := 0;
  Already := False;
  if ReadUtf8FileText(StatePath, Content) then
  begin
    SplitNonEmptyLines(Content, Lines);
    for I := 0 to GetArrayLength(Lines) - 1 do
    begin
      ParseAutostartStateLine(Lines[I], LineOn, LineExe, LineValid);
      if LineValid and IsSameExePath(LineExe, Exe) then
      begin
        if not Already then
        begin
          SetArrayLength(OutLines, OutCount + 1);
          OutLines[OutCount] := Prefix + Exe;
          OutCount := OutCount + 1;
          Already := True;
        end;
      end
      else if LineValid then
      begin
        SetArrayLength(OutLines, OutCount + 1);
        if LineOn then OutLines[OutCount] := 'on|' + LineExe else OutLines[OutCount] := 'off|' + LineExe;
        OutCount := OutCount + 1;
      end;
    end;
  end;
  if not Already then
  begin
    SetArrayLength(OutLines, OutCount + 1);
    OutLines[OutCount] := Prefix + Exe;
  end;
  Result := SaveUtf8LinesAtomic(DataDirPath, StatePath, OutLines);
end;

procedure AutostartStateRemoveOurExe();
var
  StatePath, Exe, Content, LineExe: String;
  Lines, Remaining: TArrayOfString;
  I, RemCount: Integer;
  LineOn, LineValid: Boolean;
begin
  StatePath := DataDir() + '\' + AutostartStateName;
  Exe := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if not FileExists(StatePath) then Exit;
  if not ReadUtf8FileText(StatePath, Content) then Exit;
  SplitNonEmptyLines(Content, Lines);
  SetArrayLength(Remaining, 0);
  RemCount := 0;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    ParseAutostartStateLine(Lines[I], LineOn, LineExe, LineValid);
    if LineValid and (not IsSameExePath(LineExe, Exe)) then
    begin
      SetArrayLength(Remaining, RemCount + 1);
      if LineOn then Remaining[RemCount] := 'on|' + LineExe else Remaining[RemCount] := 'off|' + LineExe;
      RemCount := RemCount + 1;
    end;
  end;
  if RemCount = 0 then
    DeleteFile(StatePath)
  else
    SaveStringsToUTF8File(StatePath, Remaining, False);
end;

function IsOurRunActive(): Boolean;
var
  V, Exe: String;
begin
  Result := False;
  if not RegQueryStringValue(HKCU, RunKey, 'Qisland', V) then Exit;
  Exe := ExtractExeFromCommand(V);
  Result := (Exe <> '') and IsSameExePath(Exe, ExpandConstant('{app}\{#AppExe}'));
end;

function IsOurTaskActive(): Boolean;
var
  Tmp, Xml: String;
  RawBytes: AnsiString;
  Lines: TArrayOfString;
  Code, I, WideLen: Integer;
begin
  Result := False;
  Tmp := AddBackslash(GetTempDir()) + 'qisland-taskchk-' + GetDateTimeString('yyyymmddhhnnss', '-', '-') + '.xml';
  DeleteFile(Tmp);
  try
    if Exec(ExpandConstant('{cmd}'), '/C ""' + ExpandConstant('{sys}\schtasks.exe') + '" /query /tn \Qisland /xml > "' + Tmp + '""', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    begin
      if Code = 0 then
      begin
        Xml := '';
        if LoadStringFromFile(Tmp, RawBytes) and (Length(RawBytes) > 0) then
        begin
          WideLen := MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), '', 0);
          if WideLen > 0 then
          begin
            SetLength(Xml, WideLen);
            if MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), Xml, WideLen) <= 0 then Xml := '';
          end;
        end;
        if (Xml = '') and LoadStringsFromFile(Tmp, Lines) then
          for I := 0 to GetArrayLength(Lines) - 1 do Xml := Xml + Lines[I] + #10;
        Result := (Xml <> '') and TaskXmlMatchesOurExe(Xml, ExpandConstant('{app}\{#AppExe}'));
      end;
    end;
  finally
    DeleteFile(Tmp);
  end;
end;

function HasOurAutostartStateEntry(): Boolean;
var
  StatePath, Exe, Content, LineExe: String;
  Lines: TArrayOfString;
  I: Integer;
  LineOn, LineValid: Boolean;
begin
  Result := False;
  StatePath := DataDir() + '\' + AutostartStateName;
  Exe := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if (Exe = '') or (not ReadUtf8FileText(StatePath, Content)) then Exit;
  SplitNonEmptyLines(Content, Lines);
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    ParseAutostartStateLine(Lines[I], LineOn, LineExe, LineValid);
    if LineValid and IsSameExePath(LineExe, Exe) then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function HasKnownAutostartStateForOurExe(): Boolean;
begin
  Result := IsOurRunActive() or IsOurTaskActive() or HasOurAutostartStateEntry() or FileExists(DataDir() + '\autostart.off');
end;

function HasExplicitTasksParam(): Boolean;
var
  Cmd: String;
begin
  Cmd := ' ' + Uppercase(GetCmdTail()) + ' ';
  Result := (Pos(' /TASKS=', Cmd) > 0) or (Pos(' /MERGETASKS=', Cmd) > 0) or (Pos(' -TASKS=', Cmd) > 0);
end;

function IsUninstallerExeName(const FileName: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := False;
  if Length(FileName) <> 12 then Exit;
  if CompareText(Copy(FileName, 1, 5), 'unins') <> 0 then Exit;
  if CompareText(Copy(FileName, 9, 4), '.exe') <> 0 then Exit;
  for I := 6 to 8 do
  begin
    C := FileName[I];
    if (C < '0') or (C > '9') then Exit;
  end;
  Result := True;
end;

function IsUninstallerSidecarFile(const FileName: String): Boolean;
var
  Base: String;
begin
  Result := False;
  if Length(FileName) <> 12 then Exit;
  Base := Copy(FileName, 1, 8);
  if IsUninstallerExeName(Base + '.exe') then
    Result := (CompareText(Copy(FileName, 9, 4), '.exe') = 0)
      or (CompareText(Copy(FileName, 9, 4), '.dat') = 0)
      or (CompareText(Copy(FileName, 9, 4), '.msg') = 0);
end;

function HasQislandOwnedDatInDir(const AppNorm: String): Boolean;
var
  I: Integer;
  NumStr, DatPath: String;
  Raw: AnsiString;
  IdStr, AppIdStr, AppNameStr: String;
  J: Integer;
  B: Byte;
begin
  Result := False;
  if AppNorm = '' then Exit;
  for I := 0 to 9 do
  begin
    NumStr := IntToStr(I);
    while Length(NumStr) < 3 do NumStr := '0' + NumStr;
    DatPath := AddBackslash(AppNorm) + 'unins' + NumStr + '.dat';
    if FileExists(DatPath) and FileExists(AddBackslash(AppNorm) + 'unins' + NumStr + '.exe') then
    begin
      if LoadStringFromFile(DatPath, Raw) and (Length(Raw) >= 448) then
      begin
        IdStr := '';
        for J := 1 to 64 do
        begin
          B := Byte(Ord(Raw[J]));
          if B = 0 then Break;
          IdStr := IdStr + Chr(B);
        end;
        AppIdStr := '';
        for J := 65 to 192 do
        begin
          B := Byte(Ord(Raw[J]));
          if B = 0 then Break;
          AppIdStr := AppIdStr + Chr(B);
        end;
        AppNameStr := '';
        for J := 193 to 320 do
        begin
          B := Byte(Ord(Raw[J]));
          if B = 0 then Break;
          AppNameStr := AppNameStr + Chr(B);
        end;
        if (CompareText(Copy(IdStr, 1, 28), 'Inno Setup Uninstall Log (b)') = 0)
          and (CompareText(AppIdStr, '{' + '{#AppIdGuid}' + '}') = 0)
          and (CompareText(AppNameStr, '{#AppName}') = 0) then
        begin
          Result := True;
          Exit;
        end;
      end;
    end;
  end;
end;

function IsExistingInstallation(): Boolean;
var
  Loc, UninsStr, UninsDir, OurExe, AppNorm: String;
begin
  if PreInstallEvaluated then
  begin
    Result := PreInstallWasExisting;
    Exit;
  end;
  Result := False;
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  OurExe := ExpandConstant('{app}\{#AppExe}');
  if RegQueryStringValue(HKCU, UninstallRegSubkey, 'InstallLocation', Loc) then
    if IsSameExePath(AddBackslash(Loc) + '{#AppExe}', OurExe) then
    begin
      Result := True;
      Exit;
    end;
  if RegQueryStringValue(HKCU, UninstallRegSubkey, 'UninstallString', UninsStr) then
  begin
    UninsDir := ExtractFileDir(ExtractExeFromCommand(UninsStr));
    if (UninsDir <> '') and IsSameExePath(AddBackslash(UninsDir) + '{#AppExe}', OurExe) then
    begin
      Result := True;
      Exit;
    end;
  end;
  Result := FileExists(OurExe) and HasQislandOwnedDatInDir(AppNorm);
end;

function PreserveExistingAutostart(): Boolean;
begin
  Result := (ExpandConstant('{param:QISLAND_KEEP_AUTOSTART|0}') = '1')
    or (WizardSilent() and IsExistingInstallation() and (not HasExplicitTasksParam()) and HasKnownAutostartStateForOurExe());
end;

function ShouldWriteRunAutostart(): Boolean;
begin
  if InstallStageAborted or PreserveExistingAutostart() then
  begin
    Result := False;
    Exit;
  end;
  Result := CanClaimRunAutostart();
end;

{ 仅在主动勾选任务（或非静默覆盖）时写入自启选择；静默覆盖升级保留用户当前真实自启设置，并写入新版 autostart.state 绝不写旧版 autostart.off }
function ApplyAutostartChoice(): Boolean;
begin
  Result := True;
  if PreserveExistingAutostart() then Exit;
  if WizardIsTaskSelected('autostart') then
  begin
    Result := TryAutostartStateSetOurExe(True);
  end
  else
  begin
    Result := TryAutostartStateSetOurExe(False);
    if Result then
    begin
      RemoveRunValueIfOurs();
      RemoveLogonTaskIfOurs();
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if IsAppRunning() then
  begin
    if not UninstallSilent() then
      if MsgBox(CustomMessage('AppRunningUninstall'), mbConfirmation, MB_OKCANCEL) <> IDOK then
      begin
        Result := False;
        Exit;
      end;
    CloseRunningApp();
  end;
end;

procedure SkipJsonWs(const S: String; var P: Integer);
var
  N: Integer;
begin
  N := Length(S);
  while (P <= N) and ((S[P] = ' ') or (S[P] = #9) or (S[P] = #10) or (S[P] = #13)) do
    P := P + 1;
end;

function ParseJsonString(const S: String; var P: Integer; var OutStr: String): Boolean;
var
  N, CodeVal, K: Integer;
  Ch, Esc: Char;
  HexPart: String;
begin
  Result := False;
  OutStr := '';
  N := Length(S);
  SkipJsonWs(S, P);
  if (P > N) or (S[P] <> '"') then Exit;
  P := P + 1;
  while P <= N do
  begin
    Ch := S[P];
    if Ch = '"' then
    begin
      P := P + 1;
      Result := True;
      Exit;
    end;
    if Ch = '\' then
    begin
      P := P + 1;
      if P > N then Exit;
      Esc := S[P];
      case Esc of
        '"': OutStr := OutStr + '"';
        '\': OutStr := OutStr + '\';
        '/': OutStr := OutStr + '/';
        'b': OutStr := OutStr + #8;
        'f': OutStr := OutStr + #12;
        'n': OutStr := OutStr + #10;
        'r': OutStr := OutStr + #13;
        't': OutStr := OutStr + #9;
        'u':
        begin
          if P + 4 > N then Exit;
          HexPart := Copy(S, P + 1, 4);
          CodeVal := 0;
          for K := 1 to 4 do
          begin
            CodeVal := CodeVal * 16;
            case HexPart[K] of
              '0'..'9': CodeVal := CodeVal + Ord(HexPart[K]) - Ord('0');
              'a'..'f': CodeVal := CodeVal + 10 + Ord(HexPart[K]) - Ord('a');
              'A'..'F': CodeVal := CodeVal + 10 + Ord(HexPart[K]) - Ord('A');
            else
              Exit;
            end;
          end;
          OutStr := OutStr + Chr(CodeVal);
          P := P + 4;
        end;
      else
        Exit;
      end;
      P := P + 1;
    end
    else
    begin
      if Ord(Ch) < 32 then Exit;
      OutStr := OutStr + Ch;
      P := P + 1;
    end;
  end;
end;

function SkipJsonValue(const S: String; var P: Integer): Boolean;
var
  N, Depth: Integer;
  Dummy: String;
  Ch: Char;
begin
  Result := False;
  N := Length(S);
  SkipJsonWs(S, P);
  if P > N then Exit;
  Ch := S[P];
  if Ch = '"' then
  begin
    Result := ParseJsonString(S, P, Dummy);
    Exit;
  end;
  if (Ch = #123) or (Ch = '[') then
  begin
    Depth := 0;
    while P <= N do
    begin
      Ch := S[P];
      if Ch = '"' then
      begin
        if not ParseJsonString(S, P, Dummy) then Exit;
        Continue;
      end;
      if (Ch = #123) or (Ch = '[') then
        Depth := Depth + 1
      else if (Ch = #125) or (Ch = ']') then
      begin
        Depth := Depth - 1;
        if Depth = 0 then
        begin
          P := P + 1;
          Result := True;
          Exit;
        end;
      end;
      P := P + 1;
    end;
    Exit;
  end;
  while (P <= N) and (S[P] <> ',') and (S[P] <> #125) and (S[P] <> ']') and (S[P] > ' ') do
    P := P + 1;
  Result := True;
end;

function IsValidSha256Hex(const S: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := Length(S) = 64;
  if not Result then Exit;
  for I := 1 to 64 do
  begin
    C := S[I];
    if not (((C >= '0') and (C <= '9')) or ((C >= 'a') and (C <= 'f')) or ((C >= 'A') and (C <= 'F'))) then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function IsSafeManifestRelPath(const Rel, AppRootPrefix: String; var ResolvedFull: String): Boolean;
var
  R, LowerRel, Full: String;
begin
  Result := False;
  ResolvedFull := '';
  R := Trim(Rel);
  if R = '' then Exit;
  StringChangeEx(R, '/', '\', True);
  if (R[1] = '\') or (Pos(':', R) > 0) then Exit;
  LowerRel := '\' + Lowercase(R) + '\';
  if Pos('\..\', LowerRel) > 0 then Exit;
  if Pos('\.\', LowerRel) > 0 then Exit;
  Full := NormalizeFullPath(AppRootPrefix + R);
  if Length(Full) <= Length(AppRootPrefix) then Exit;
  if CompareText(Copy(Full, 1, Length(AppRootPrefix)), AppRootPrefix) <> 0 then Exit;
  ResolvedFull := Full;
  Result := True;
end;

function ParseManifestFileObject(const S: String; var P: Integer; const AppRootPrefix: String; var Entry: TManifestEntry): Boolean;
var
  N: Integer;
  Key, Val, PathVal, HashVal, FullPath: String;
begin
  Result := False;
  PathVal := '';
  HashVal := '';
  N := Length(S);
  SkipJsonWs(S, P);
  if (P > N) or (S[P] <> #123) then Exit;
  P := P + 1;
  SkipJsonWs(S, P);
  if (P <= N) and (S[P] = #125) then
  begin
    P := P + 1;
    Exit;
  end;
  while P <= N do
  begin
    if not ParseJsonString(S, P, Key) then Exit;
    SkipJsonWs(S, P);
    if (P > N) or (S[P] <> ':') then Exit;
    P := P + 1;
    if (CompareText(Key, 'path') = 0) or (CompareText(Key, 'sha256') = 0) then
    begin
      if not ParseJsonString(S, P, Val) then Exit;
      if CompareText(Key, 'path') = 0 then PathVal := Val else HashVal := Lowercase(Val);
    end
    else
    begin
      if not SkipJsonValue(S, P) then Exit;
    end;
    SkipJsonWs(S, P);
    if (P <= N) and (S[P] = ',') then
    begin
      P := P + 1;
      Continue;
    end;
    if (P <= N) and (S[P] = #125) then
    begin
      P := P + 1;
      if not IsValidSha256Hex(HashVal) then Exit;
      if not IsSafeManifestRelPath(PathVal, AppRootPrefix, FullPath) then Exit;
      Entry.FullPath := FullPath;
      Entry.Sha256 := HashVal;
      Result := True;
      Exit;
    end;
    Exit;
  end;
end;

function LoadUninstallManifestFromFile(const ManifestPath, AppDir: String; var EntriesOut: TManifestEntryList): Boolean;
var
  AppRootPrefix, JsonText, Key, Val, FormatVal: String;
  RawBytes: AnsiString;
  P, N, Count, WideLen: Integer;
  FileSize: Int64;
  Entry: TManifestEntry;
  HaveFiles: Boolean;
begin
  Result := False;
  SetArrayLength(EntriesOut, 0);
  if (AppDir = '') or (ManifestPath = '') then Exit;
  if not FileExists(ManifestPath) then Exit;
  if not FileSize64(ManifestPath, FileSize) then Exit;
  if (FileSize <= 0) or (FileSize > 4 * 1024 * 1024) then Exit;
  if not LoadStringFromFile(ManifestPath, RawBytes) then Exit;
  if Length(RawBytes) = 0 then Exit;
  WideLen := MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), '', 0);
  if WideLen <= 0 then Exit;
  SetLength(JsonText, WideLen);
  if MultiByteToWideChar(65001, 8, RawBytes, Length(RawBytes), JsonText, WideLen) <= 0 then Exit;
  N := Length(JsonText);
  if N = 0 then Exit;
  if Ord(JsonText[1]) = $FEFF then
    JsonText := Copy(JsonText, 2, N - 1);

  AppRootPrefix := AddBackslash(AppDir);
  FormatVal := '';
  HaveFiles := False;
  Count := 0;
  P := 1;
  N := Length(JsonText);
  SkipJsonWs(JsonText, P);
  if (P > N) or (JsonText[P] <> #123) then Exit;
  P := P + 1;
  while P <= N do
  begin
    SkipJsonWs(JsonText, P);
    if (P <= N) and (JsonText[P] = #125) then
    begin
      P := P + 1;
      Break;
    end;
    if not ParseJsonString(JsonText, P, Key) then
    begin
      SetArrayLength(EntriesOut, 0);
      Exit;
    end;
    SkipJsonWs(JsonText, P);
    if (P > N) or (JsonText[P] <> ':') then
    begin
      SetArrayLength(EntriesOut, 0);
      Exit;
    end;
    P := P + 1;
    if Key = 'format' then
    begin
      if not ParseJsonString(JsonText, P, Val) then
      begin
        SetArrayLength(EntriesOut, 0);
        Exit;
      end;
      FormatVal := Val;
    end
    else if Key = 'files' then
    begin
      SkipJsonWs(JsonText, P);
      if (P > N) or (JsonText[P] <> '[') then
      begin
        SetArrayLength(EntriesOut, 0);
        Exit;
      end;
      P := P + 1;
      HaveFiles := True;
      SkipJsonWs(JsonText, P);
      if (P <= N) and (JsonText[P] = ']') then
      begin
        P := P + 1;
      end
      else
      begin
        while P <= N do
        begin
          if not ParseManifestFileObject(JsonText, P, AppRootPrefix, Entry) then
          begin
            SetArrayLength(EntriesOut, 0);
            Exit;
          end;
          if CompareText(ExtractFileName(Entry.FullPath), InstallManifestName) <> 0 then
          begin
            SetArrayLength(EntriesOut, Count + 1);
            EntriesOut[Count] := Entry;
            Count := Count + 1;
          end;
          SkipJsonWs(JsonText, P);
          if (P <= N) and (JsonText[P] = ',') then
          begin
            P := P + 1;
            Continue;
          end;
          if (P <= N) and (JsonText[P] = ']') then
          begin
            P := P + 1;
            Break;
          end;
          SetArrayLength(EntriesOut, 0);
          Exit;
        end;
      end;
    end
    else
    begin
      if not SkipJsonValue(JsonText, P) then
      begin
        SetArrayLength(EntriesOut, 0);
        Exit;
      end;
    end;
    SkipJsonWs(JsonText, P);
    if (P <= N) and (JsonText[P] = ',') then
    begin
      P := P + 1;
      Continue;
    end;
    if (P <= N) and (JsonText[P] = #125) then
    begin
      P := P + 1;
      Break;
    end;
    SetArrayLength(EntriesOut, 0);
    Exit;
  end;

  if (FormatVal = 'qisland-files/1') and HaveFiles then
    Result := True
  else
    SetArrayLength(EntriesOut, 0);
end;

procedure LoadUninstallManifest();
var
  ManifestPath: String;
begin
  UninstallManifestValid := False;
  SetArrayLength(UninstallManifestEntries, 0);
  UninstallAppDir := NormalizeFullPath(ExpandConstant('{app}'));
  if UninstallAppDir = '' then Exit;
  ManifestPath := AddBackslash(UninstallAppDir) + InstallManifestName;
  UninstallManifestValid := LoadUninstallManifestFromFile(ManifestPath, UninstallAppDir, UninstallManifestEntries);
end;

function JsonEscapeStr(const S: String): String;
var
  I: Integer;
  Ch: Char;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    Ch := S[I];
    if Ch = '\' then Result := Result + '\\'
    else if Ch = '"' then Result := Result + '\"'
    else Result := Result + Ch;
  end;
end;

function ContainsManifestEntry(const FullPath: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(UninstallManifestEntries) - 1 do
    if CompareText(UninstallManifestEntries[I].FullPath, FullPath) = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

procedure AppendManifestEntry(const FullPath, Sha256Hex: String);
var
  Count: Integer;
begin
  if ContainsManifestEntry(FullPath) then Exit;
  Count := GetArrayLength(UninstallManifestEntries);
  SetArrayLength(UninstallManifestEntries, Count + 1);
  UninstallManifestEntries[Count].FullPath := FullPath;
  UninstallManifestEntries[Count].Sha256 := Lowercase(Sha256Hex);
end;

function IsUninsDatStopChar(ChCode: Integer): Boolean;
begin
  Result := (ChCode < 32) or (ChCode = $00FE) or (ChCode = $00FF)
    or (ChCode = Ord('"')) or (ChCode = Ord('*')) or (ChCode = Ord('?'))
    or (ChCode = Ord('<')) or (ChCode = Ord('>')) or (ChCode = Ord('|'));
end;

function ReadUInt16LEAnsi(const S: AnsiString; P1: Integer): Integer;
begin
  Result := Ord(S[P1]) + (Ord(S[P1 + 1]) shl 8);
end;

function ReadUInt32LEAnsi(const S: AnsiString; P1: Integer): DWORD;
begin
  Result := DWORD(Ord(S[P1]))
    or (DWORD(Ord(S[P1 + 1])) shl 8)
    or (DWORD(Ord(S[P1 + 2])) shl 16)
    or (DWORD(Ord(S[P1 + 3])) shl 24);
end;

function ReadInt32LEAnsi(const S: AnsiString; P1: Integer): Integer;
var
  U: DWORD;
begin
  U := ReadUInt32LEAnsi(S, P1);
  if U <= $7FFFFFFF then
    Result := Integer(U)
  else
    Result := -Integer(($FFFFFFFF - U) + 1);
end;

procedure WriteUInt32LEBytes(var B: array of Byte; ZeroPos: Integer; Val: DWORD);
begin
  B[ZeroPos] := Byte(Val and $FF);
  B[ZeroPos + 1] := Byte((Val shr 8) and $FF);
  B[ZeroPos + 2] := Byte((Val shr 16) and $FF);
  B[ZeroPos + 3] := Byte((Val shr 24) and $FF);
end;

function Crc32AnsiSlice(const S: AnsiString; OneBasedStart, Len: Integer): DWORD;
var
  I, J: Integer;
  C: DWORD;
begin
  C := $FFFFFFFF;
  for I := 0 to Len - 1 do
  begin
    C := C xor DWORD(Ord(S[OneBasedStart + I]));
    for J := 0 to 7 do
    begin
      if (C and 1) <> 0 then
        C := (C shr 1) xor $EDB88320
      else
        C := C shr 1;
    end;
  end;
  Result := C xor $FFFFFFFF;
end;

function Crc32ByteSlice(var B: array of Byte; ZeroBasedStart, Len: Integer): DWORD;
var
  I, J: Integer;
  C: DWORD;
begin
  C := $FFFFFFFF;
  for I := 0 to Len - 1 do
  begin
    C := C xor DWORD(B[ZeroBasedStart + I]);
    for J := 0 to 7 do
    begin
      if (C and 1) <> 0 then
        C := (C shr 1) xor $EDB88320
      else
        C := C shr 1;
    end;
  end;
  Result := C xor $FFFFFFFF;
end;

function ReadNullTermAsciiAnsi(const S: AnsiString; OneBasedStart, MaxLen: Integer): String;
var
  I: Integer;
  B: Byte;
begin
  Result := '';
  for I := 0 to MaxLen - 1 do
  begin
    B := Byte(Ord(S[OneBasedStart + I]));
    if B = 0 then Break;
    Result := Result + Chr(B);
  end;
end;

function DecodeInnoLogString(const S: AnsiString; var P1: Integer; Limit1: Integer; var OutStr: String; var HitEndMarker: Boolean): Boolean;
var
  Tag, RawLen, ByteLen, K, CodeUnit: Integer;
begin
  Result := False;
  HitEndMarker := False;
  OutStr := '';
  if P1 > Limit1 then
  begin
    HitEndMarker := True;
    Exit;
  end;
  Tag := Ord(S[P1]);
  if Tag = $FF then
  begin
    HitEndMarker := True;
    P1 := P1 + 1;
    Exit;
  end;
  if Tag = $FE then
  begin
    if P1 + 4 > Limit1 then Exit;
    RawLen := ReadInt32LEAnsi(S, P1 + 1);
    P1 := P1 + 5;
    if RawLen = 0 then
    begin
      Result := True;
      Exit;
    end;
    if RawLen < 0 then
    begin
      ByteLen := -RawLen;
      if (ByteLen mod 2 <> 0) or (P1 + ByteLen - 1 > Limit1) then Exit;
      K := 0;
      while K < ByteLen do
      begin
        CodeUnit := Ord(S[P1 + K]) + (Ord(S[P1 + K + 1]) shl 8);
        OutStr := OutStr + Chr(CodeUnit);
        K := K + 2;
      end;
      P1 := P1 + ByteLen;
      Result := True;
      Exit;
    end;
    if P1 + RawLen - 1 > Limit1 then Exit;
    for K := 0 to RawLen - 1 do
      OutStr := OutStr + Chr(Ord(S[P1 + K]));
    P1 := P1 + RawLen;
    Result := True;
    Exit;
  end;
  if P1 + Tag > Limit1 then Exit;
  for K := 1 to Tag do
    OutStr := OutStr + Chr(Ord(S[P1 + K]));
  P1 := P1 + 1 + Tag;
  Result := True;
end;

function IsLegacyRunDeleteRecord(const Stream: AnsiString; DataStart1, DSize: Integer): Boolean;
var
  P1, Limit1: Integer;
  SubkeyStr, ValNameStr: String;
  HitEnd: Boolean;
begin
  Result := False;
  Limit1 := DataStart1 + DSize - 1;
  P1 := DataStart1;
  if not DecodeInnoLogString(Stream, P1, Limit1, SubkeyStr, HitEnd) then Exit;
  if not DecodeInnoLogString(Stream, P1, Limit1, ValNameStr, HitEnd) then Exit;
  Result := (CompareText(Trim(SubkeyStr), RunKey) = 0) and (CompareText(Trim(ValNameStr), 'Qisland') = 0);
end;

function ParseAndVerifyDatLog(const DatPath: String; var RawOut, StreamOut: AnsiString; var NumRecsOut, CompiledCodeCountOut: Integer; var HasLegacyRunDeleteOut: Boolean; var FileCandidatesOut: TArrayOfString): Boolean;
var
  RawLen, EndOff, BlockP1, ChunkSize, StreamLen, RecOffset1, RecType, DSize, Idx, CandCount: Integer;
  NotSize, BlockCrc, HeaderCrc: DWORD;
  IdStr, AppIdStr, AppNameStr, FileStr: String;
  DummyP1: Integer;
  HitEnd: Boolean;
begin
  Result := False;
  RawOut := '';
  StreamOut := '';
  NumRecsOut := 0;
  CompiledCodeCountOut := 0;
  HasLegacyRunDeleteOut := False;
  SetArrayLength(FileCandidatesOut, 0);

  if not FileExists(DatPath) then Exit;
  if not LoadStringFromFile(DatPath, RawOut) then Exit;
  RawLen := Length(RawOut);
  if RawLen < 448 then Exit;

  IdStr := ReadNullTermAsciiAnsi(RawOut, 1, 64);
  if CompareText(Copy(IdStr, 1, 28), 'Inno Setup Uninstall Log (b)') <> 0 then Exit;
  AppIdStr := ReadNullTermAsciiAnsi(RawOut, 65, 128);
  if CompareText(AppIdStr, '{' + '{#AppIdGuid}' + '}') <> 0 then Exit;
  AppNameStr := ReadNullTermAsciiAnsi(RawOut, 193, 128);
  if CompareText(AppNameStr, '{#AppName}') <> 0 then Exit;

  NumRecsOut := ReadInt32LEAnsi(RawOut, 325);
  EndOff := ReadInt32LEAnsi(RawOut, 329);
  if (NumRecsOut < 0) or (EndOff < 448) or (EndOff > RawLen) then Exit;

  HeaderCrc := ReadUInt32LEAnsi(RawOut, 445);
  if HeaderCrc <> Crc32AnsiSlice(RawOut, 1, 444) then Exit;

  BlockP1 := 449;
  while BlockP1 <= EndOff do
  begin
    if BlockP1 + 11 > EndOff then Exit;
    ChunkSize := ReadInt32LEAnsi(RawOut, BlockP1);
    NotSize := ReadUInt32LEAnsi(RawOut, BlockP1 + 4);
    BlockCrc := ReadUInt32LEAnsi(RawOut, BlockP1 + 8);
    if (ChunkSize <= 0) or (ChunkSize > 65536) then Exit;
    if (DWORD(ChunkSize) xor NotSize) <> $FFFFFFFF then Exit;
    if BlockP1 + 11 + ChunkSize > EndOff then Exit;
    if BlockCrc <> Crc32AnsiSlice(RawOut, BlockP1 + 12, ChunkSize) then Exit;
    StreamOut := StreamOut + Copy(RawOut, BlockP1 + 12, ChunkSize);
    BlockP1 := BlockP1 + 12 + ChunkSize;
  end;
  if BlockP1 <> EndOff + 1 then Exit;

  StreamLen := Length(StreamOut);
  RecOffset1 := 1;
  Idx := 0;
  CandCount := 0;
  while (Idx < NumRecsOut) and (RecOffset1 + 9 <= StreamLen) do
  begin
    RecType := ReadUInt16LEAnsi(StreamOut, RecOffset1);
    DSize := ReadInt32LEAnsi(StreamOut, RecOffset1 + 6);
    if (DSize < 0) or (RecOffset1 + 9 + DSize > StreamLen) then Exit;
    if RecType = $0020 then
      CompiledCodeCountOut := CompiledCodeCountOut + 1
    else if RecType = $0089 then
    begin
      if IsLegacyRunDeleteRecord(StreamOut, RecOffset1 + 10, DSize) then
        HasLegacyRunDeleteOut := True;
    end
    else if RecType = $0082 then
    begin
      DummyP1 := RecOffset1 + 10;
      if DecodeInnoLogString(StreamOut, DummyP1, RecOffset1 + 9 + DSize, FileStr, HitEnd) then
      begin
        if Trim(FileStr) <> '' then
        begin
          SetArrayLength(FileCandidatesOut, CandCount + 1);
          FileCandidatesOut[CandCount] := FileStr;
          CandCount := CandCount + 1;
        end;
      end;
    end;
    RecOffset1 := RecOffset1 + 10 + DSize;
    Idx := Idx + 1;
  end;
  if Idx <> NumRecsOut then Exit;
  Result := True;
end;

function IsSilentCmdArgs(const Cmd, ExpectedExe: String): Boolean;
var
  ExePart, UpperRest: String;
  P, EndQ: Integer;
begin
  Result := False;
  ExePart := ExtractExeFromCommand(Cmd);
  if (ExePart = '') or (not IsSameExePath(ExePart, ExpectedExe)) then Exit;
  UpperRest := Uppercase(Trim(Cmd));
  if (Length(UpperRest) > 0) and (UpperRest[1] = '"') then
  begin
    EndQ := 0;
    for P := 2 to Length(UpperRest) do
      if UpperRest[P] = '"' then begin EndQ := P; Break; end;
    if EndQ > 0 then
      UpperRest := ' ' + Trim(Copy(UpperRest, EndQ + 1, Length(UpperRest) - EndQ)) + ' ';
  end
  else
  begin
    P := Pos('.EXE', UpperRest);
    if P > 0 then
      UpperRest := ' ' + Trim(Copy(UpperRest, P + 4, Length(UpperRest) - (P + 3))) + ' ';
  end;
  Result := (Pos(' /SILENT ', UpperRest) > 0)
    or (Pos(' /VERYSILENT ', UpperRest) > 0)
    or (Pos(' -SILENT ', UpperRest) > 0)
    or (Pos(' -VERYSILENT ', UpperRest) > 0);
end;

function CreateUniqueStagingPath(const Dir, Prefix, Ext: String): String;
var
  DirBackslash, Stamp, Cand: String;
  I, RandPart: Integer;
begin
  Result := '';
  if Dir = '' then Exit;
  DirBackslash := AddBackslash(Dir);
  Stamp := GetDateTimeString('yyyymmddhhnnss', '-', '-');
  RandPart := Random(1000000);
  for I := 0 to 999 do
  begin
    UniqueStageCounter := UniqueStageCounter + 1;
    Cand := DirBackslash + Prefix + Stamp + '-' + IntToStr(RandPart) + '-' + IntToStr(UniqueStageCounter) + Ext;
    if (not FileExists(Cand)) and (not DirExists(Cand)) then
    begin
      Result := Cand;
      Exit;
    end;
  end;
end;

function TrySafeSha256(const FilePath: String; var ShaOut: String): Boolean;
begin
  Result := False;
  ShaOut := '';
  if (FilePath = '') or (not FileExists(FilePath)) then Exit;
  try
    ShaOut := Lowercase(GetSHA256OfFile(FilePath));
    Result := IsValidSha256Hex(ShaOut);
  except
    ShaOut := '';
    Result := False;
  end;
end;

function IsReparsePointPath(const P: String): Boolean;
var
  Attr: DWORD;
begin
  Result := False;
  if P = '' then Exit;
  Attr := GetFileAttributesW(P);
  if Attr = INVALID_FILE_ATTRIBUTES_U32 then Exit;
  Result := (Attr and FILE_ATTRIBUTE_REPARSE_POINT) <> 0;
end;

function HasReparsePointInSubpath(const RootNorm, FullPath: String): Boolean;
var
  RootPrefix, CurPath, RelPart: String;
  P, SlashPos: Integer;
begin
  Result := True;
  if (RootNorm = '') or (FullPath = '') then Exit;
  if IsReparsePointPath(RootNorm) then Exit;
  RootPrefix := AddBackslash(RootNorm);
  if (Length(FullPath) <= Length(RootPrefix))
    or (CompareText(Copy(FullPath, 1, Length(RootPrefix)), RootPrefix) <> 0) then Exit;
  RelPart := Copy(FullPath, Length(RootPrefix) + 1, Length(FullPath) - Length(RootPrefix));
  CurPath := RootNorm;
  P := 1;
  while P <= Length(RelPart) do
  begin
    SlashPos := Pos('\', Copy(RelPart, P, Length(RelPart) - P + 1));
    if SlashPos = 0 then
    begin
      CurPath := AddBackslash(CurPath) + Copy(RelPart, P, Length(RelPart) - P + 1);
      if IsReparsePointPath(CurPath) then Exit;
      Break;
    end;
    CurPath := AddBackslash(CurPath) + Copy(RelPart, P, SlashPos - 1);
    if IsReparsePointPath(CurPath) then Exit;
    P := P + SlashPos;
  end;
  Result := False;
end;

function StripExtendedWinPathPrefix(const S: String): String;
begin
  Result := S;
  if CompareText(Copy(Result, 1, 8), '\\?\UNC\') = 0 then
    Result := '\\' + Copy(Result, 9, Length(Result) - 8)
  else if Copy(Result, 1, 4) = '\\?\' then
    Result := Copy(Result, 5, Length(Result) - 4);
end;

function GetFinalRealPath(const Path: String; IsDir: Boolean; var RealPath: String): Boolean;
var
  Flags, N: DWORD;
  H: THandle;
  Buf: String;
begin
  Result := False;
  RealPath := '';
  if Path = '' then Exit;
  if IsDir then Flags := FILE_FLAG_BACKUP_SEMANTICS else Flags := $80;
  H := CreateFileW(Path, $00000080, FILE_SHARE_ALL, 0, 3, Flags, 0);
  if (H = 0) or (H = INVALID_HANDLE_VALUE_U32) or (H = THandle(-1)) then Exit;
  try
    SetLength(Buf, 2048);
    N := GetFinalPathNameByHandleW(H, Buf, 2048, 0);
    if (N > 0) and (N < 2048) then
    begin
      RealPath := NormalizeFullPath(StripExtendedWinPathPrefix(Copy(Buf, 1, N)));
      Result := RealPath <> '';
    end;
  finally
    CloseHandle(H);
  end;
end;

function VerifyFinalPathInsideAppDir(const AppDir, TargetPath: String): Boolean;
var
  RealApp, RealTarget, RealAppPrefix: String;
begin
  Result := False;
  if HasReparsePointInSubpath(AppDir, TargetPath) then Exit;
  if not GetFinalRealPath(AppDir, True, RealApp) then Exit;
  if not GetFinalRealPath(TargetPath, False, RealTarget) then Exit;
  RealAppPrefix := AddBackslash(RealApp);
  Result := (Length(RealTarget) > Length(RealAppPrefix))
    and (CompareText(Copy(RealTarget, 1, Length(RealAppPrefix)), RealAppPrefix) = 0);
end;

function EscapeLineField(const S: String): String;
var
  I: Integer;
  Ch: Char;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    Ch := S[I];
    if Ch = '\' then Result := Result + '\\'
    else if Ch = #13 then Result := Result + '\r'
    else if Ch = #10 then Result := Result + '\n'
    else Result := Result + Ch;
  end;
end;

function UnescapeLineField(const S: String): String;
var
  I, N: Integer;
  Ch, NextCh: Char;
begin
  Result := '';
  I := 1;
  N := Length(S);
  while I <= N do
  begin
    Ch := S[I];
    if (Ch = '\') and (I < N) then
    begin
      NextCh := S[I + 1];
      if NextCh = '\' then begin Result := Result + '\'; I := I + 2; Continue; end;
      if NextCh = 'r' then begin Result := Result + #13; I := I + 2; Continue; end;
      if NextCh = 'n' then begin Result := Result + #10; I := I + 2; Continue; end;
    end;
    Result := Result + Ch;
    I := I + 1;
  end;
end;

function VerifyUtf8LinesMatch(const FilePath: String; const Lines: TArrayOfString): Boolean;
var
  Expected, Actual: String;
  I: Integer;
begin
  Result := False;
  if FilePath = '' then Exit;
  if not ReadUtf8FileText(FilePath, Actual) then Exit;
  Expected := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Expected := Expected + Lines[I] + #13#10;
  StringChangeEx(Expected, #13#10, #10, True);
  StringChangeEx(Actual, #13#10, #10, True);
  Result := Expected = Actual;
end;

function SaveAndVerifyUtf8Lines(const FilePath: String; const Lines: TArrayOfString): Boolean;
begin
  Result := False;
  if FilePath = '' then Exit;
  if not SaveStringsToUTF8File(FilePath, Lines, False) then Exit;
  Result := VerifyUtf8LinesMatch(FilePath, Lines);
end;

function SaveUtf8LinesAtomic(const Dir, TargetPath: String; const Lines: TArrayOfString): Boolean;
var
  TmpPath: String;
begin
  Result := False;
  TmpPath := CreateUniqueStagingPath(Dir, '.qisland-state-tmp-', '.tmp');
  if TmpPath = '' then Exit;
  if not SaveAndVerifyUtf8Lines(TmpPath, Lines) then
  begin
    DeleteFile(TmpPath);
    Exit;
  end;
  if MoveFileExW(TmpPath, TargetPath, MOVEFILE_REPLACE_EXISTING or MOVEFILE_WRITE_THROUGH) then
  begin
    if VerifyUtf8LinesMatch(TargetPath, Lines) then
      Result := True
    else
      Log('SaveUtf8LinesAtomic: post-replace readback mismatch at ' + TargetPath);
  end
  else
  begin
    DeleteFile(TmpPath);
  end;
end;

function FindExistingQislandUninstallerCandidateInRoot(const AppNorm: String; RegRoot: Integer; var UninsExe, UninsDat, UninsMsg: String): Boolean;
var
  Loc, AppPathVal, UninsStr, QuietStr, CleanDirVal, ExeNorm, QuietNorm, BaseNoExt: String;
  HaveAnyOwnedHint: Boolean;
begin
  Result := False;
  UninsExe := '';
  UninsDat := '';
  UninsMsg := '';
  if AppNorm = '' then Exit;
  if not RegKeyExists(RegRoot, UninstallRegSubkey) then Exit;

  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'InstallLocation', Loc) and (Trim(Loc) <> '') then
    if not IsSameExePath(AddBackslash(Loc) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}') then Exit;
  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'Inno Setup: App Path', AppPathVal) and (Trim(AppPathVal) <> '') then
    if not IsSameExePath(AddBackslash(AppPathVal) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}') then Exit;

  ExeNorm := '';
  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'UninstallString', UninsStr) and (Trim(UninsStr) <> '') then
  begin
    ExeNorm := NormalizeFullPath(ExtractExeFromCommand(UninsStr));
    if (ExeNorm = '')
      or (not IsSameExePath(AddBackslash(ExtractFileDir(ExeNorm)) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}'))
      or (not IsUninstallerExeName(ExtractFileName(ExeNorm))) then
      Exit;
  end;

  QuietNorm := '';
  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QuietUninstallString', QuietStr) and (Trim(QuietStr) <> '') then
  begin
    QuietNorm := NormalizeFullPath(ExtractExeFromCommand(QuietStr));
    if (QuietNorm <> '')
      and ((not IsSameExePath(AddBackslash(ExtractFileDir(QuietNorm)) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}'))
           or (not IsUninstallerExeName(ExtractFileName(QuietNorm)))) then
      Exit;
  end;

  HaveAnyOwnedHint := (ExeNorm <> '') or (QuietNorm <> '');
  if not HaveAnyOwnedHint then
  begin
    if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'InstallLocation', Loc) and (Trim(Loc) <> '') then
      HaveAnyOwnedHint := IsSameExePath(AddBackslash(Loc) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}');
    if (not HaveAnyOwnedHint) and RegQueryStringValue(RegRoot, UninstallRegSubkey, 'Inno Setup: App Path', AppPathVal) and (Trim(AppPathVal) <> '') then
      HaveAnyOwnedHint := IsSameExePath(AddBackslash(AppPathVal) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}');
    if (not HaveAnyOwnedHint) and RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerDir', CleanDirVal) and (Trim(CleanDirVal) <> '') then
      HaveAnyOwnedHint := IsSameExePath(AddBackslash(CleanDirVal) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}');
  end;
  if not HaveAnyOwnedHint then Exit;

  if ExeNorm = '' then
  begin
    if QuietNorm <> '' then
      ExeNorm := QuietNorm
    else
      ExeNorm := AddBackslash(AppNorm) + 'unins000.exe';
  end;

  BaseNoExt := Copy(ExeNorm, 1, Length(ExeNorm) - 4);
  UninsExe := ExeNorm;
  UninsDat := BaseNoExt + '.dat';
  UninsMsg := BaseNoExt + '.msg';
  Result := True;
end;

function FindExistingQislandUninstallerCandidate(const AppNorm: String; var MatchedRoot: Integer; var UninsExe, UninsDat, UninsMsg: String): Boolean;
begin
  MatchedRoot := HKCU;
  if FindExistingQislandUninstallerCandidateInRoot(AppNorm, HKCU, UninsExe, UninsDat, UninsMsg) then
  begin
    MatchedRoot := HKCU;
    Result := True;
    Exit;
  end;
  if FindExistingQislandUninstallerCandidateInRoot(AppNorm, HKLM, UninsExe, UninsDat, UninsMsg) then
  begin
    MatchedRoot := HKLM;
    Result := True;
    Exit;
  end;
  Result := False;
end;

function ResolveOwnedQislandUninstallerInRoot(const AppNorm: String; RegRoot: Integer; var UninsExe, UninsDat, UninsMsg: String): Boolean;
var
  UninsStr: String;
  RawOut, StreamOut: AnsiString;
  NumRecs, CodeCnt: Integer;
  HasLegacy: Boolean;
  Cands: TArrayOfString;
begin
  Result := False;
  if not FindExistingQislandUninstallerCandidateInRoot(AppNorm, RegRoot, UninsExe, UninsDat, UninsMsg) then Exit;
  if not RegQueryStringValue(RegRoot, UninstallRegSubkey, 'UninstallString', UninsStr) then Exit;
  if not IsSameExePath(ExtractExeFromCommand(UninsStr), UninsExe) then Exit;
  if (not FileExists(UninsExe)) or (not FileExists(UninsDat)) then Exit;
  if not ParseAndVerifyDatLog(UninsDat, RawOut, StreamOut, NumRecs, CodeCnt, HasLegacy, Cands) then Exit;
  Result := True;
end;

function ResolveOwnedQislandUninstaller(const AppNorm: String; var MatchedRoot: Integer; var UninsExe, UninsDat, UninsMsg: String): Boolean;
begin
  MatchedRoot := HKCU;
  if ResolveOwnedQislandUninstallerInRoot(AppNorm, HKCU, UninsExe, UninsDat, UninsMsg) then
  begin
    MatchedRoot := HKCU;
    Result := True;
    Exit;
  end;
  if ResolveOwnedQislandUninstallerInRoot(AppNorm, HKLM, UninsExe, UninsDat, UninsMsg) then
  begin
    MatchedRoot := HKLM;
    Result := True;
    Exit;
  end;
  Result := False;
end;

function WriteManifestEntriesAtomic(const AppNorm: String; const Entries: TManifestEntryList; const VersionTag: String): Boolean;
var
  AppRootPrefix, ManifestPath, TmpPath, BakPath, RelOut: String;
  I, MatchLen: Integer;
  JsonLines: TArrayOfString;
  VerifyEntries: TManifestEntryList;
begin
  Result := False;
  AppRootPrefix := AddBackslash(AppNorm);
  ManifestPath := AppRootPrefix + InstallManifestName;
  MatchLen := GetArrayLength(Entries);

  SetArrayLength(JsonLines, MatchLen + 6);
  JsonLines[0] := '{';
  JsonLines[1] := '  "format": "qisland-files/1",';
  JsonLines[2] := '  "version": "' + JsonEscapeStr(VersionTag) + '",';
  JsonLines[3] := '  "files": [';
  for I := 0 to MatchLen - 1 do
  begin
    RelOut := Copy(Entries[I].FullPath, Length(AppRootPrefix) + 1, Length(Entries[I].FullPath) - Length(AppRootPrefix));
    if I < MatchLen - 1 then
      JsonLines[4 + I] := '    {"path": "' + JsonEscapeStr(RelOut) + '", "sha256": "' + Entries[I].Sha256 + '"},'
    else
      JsonLines[4 + I] := '    {"path": "' + JsonEscapeStr(RelOut) + '", "sha256": "' + Entries[I].Sha256 + '"}';
  end;
  JsonLines[4 + MatchLen] := '  ]';
  JsonLines[5 + MatchLen] := '}';

  TmpPath := CreateUniqueStagingPath(AppNorm, '.qisland-manifest-tmp-', '.json');
  if TmpPath = '' then Exit;
  if (not SaveAndVerifyUtf8Lines(TmpPath, JsonLines))
    or (not LoadUninstallManifestFromFile(TmpPath, AppNorm, VerifyEntries)) then
  begin
    DeleteFile(TmpPath);
    Exit;
  end;

  BakPath := '';
  if FileExists(ManifestPath) then
  begin
    BakPath := CreateUniqueStagingPath(AppNorm, '.qisland-manifest-bak-', '.bak');
    if BakPath = '' then
    begin
      DeleteFile(TmpPath);
      Exit;
    end;
    if not RenameFile(ManifestPath, BakPath) then
    begin
      DeleteFile(TmpPath);
      Exit;
    end;
  end;

  if RenameFile(TmpPath, ManifestPath) then
  begin
    if LoadUninstallManifestFromFile(ManifestPath, AppNorm, VerifyEntries) then
    begin
      if (BakPath <> '') and FileExists(BakPath) then DeleteFile(BakPath);
      Result := True;
    end
    else
    begin
      DeleteFile(ManifestPath);
      if (BakPath <> '') and FileExists(BakPath) then
        RenameFile(BakPath, ManifestPath);
    end;
  end
  else
  begin
    DeleteFile(TmpPath);
    if (BakPath <> '') and FileExists(BakPath) and (not FileExists(ManifestPath)) then
      RenameFile(BakPath, ManifestPath);
  end;
end;

function EnsureManifestFromCandidates(const AppNorm: String; const FileCandidates: TArrayOfString): Boolean;
var
  AppRootPrefix, ManifestPath, CandFull, RelCand, ResolvedFull, Sha, BaseName: String;
  I, ExistingCount, MatchLen: Integer;
  AddedNew: Boolean;
begin
  Result := False;
  AppRootPrefix := AddBackslash(AppNorm);
  ManifestPath := AppRootPrefix + InstallManifestName;
  LoadUninstallManifest();
  if FileExists(ManifestPath) and (not UninstallManifestValid) then
  begin
    SetArrayLength(UninstallManifestEntries, 0);
    Exit;
  end;
  ExistingCount := GetArrayLength(UninstallManifestEntries);
  AddedNew := False;

  for I := 0 to GetArrayLength(FileCandidates) - 1 do
  begin
    CandFull := NormalizeFullPath(FileCandidates[I]);
    if (Length(CandFull) > Length(AppRootPrefix))
      and (CompareText(Copy(CandFull, 1, Length(AppRootPrefix)), AppRootPrefix) = 0) then
    begin
      RelCand := Copy(CandFull, Length(AppRootPrefix) + 1, Length(CandFull) - Length(AppRootPrefix));
      if IsSafeManifestRelPath(RelCand, AppRootPrefix, ResolvedFull) then
      begin
        BaseName := Lowercase(ExtractFileName(ResolvedFull));
        if IsUninstallerSidecarFile(BaseName) or (BaseName = InstallManifestName) then Continue;
        if HasReparsePointInSubpath(AppNorm, ResolvedFull) then Continue;
        if FileExists(ResolvedFull) and (not ContainsManifestEntry(ResolvedFull)) then
        begin
          if TrySafeSha256(ResolvedFull, Sha) then
          begin
            AppendManifestEntry(ResolvedFull, Sha);
            AddedNew := True;
          end;
        end;
      end;
    end;
  end;

  if (not AddedNew) and ((ExistingCount = 0) or FileExists(ManifestPath)) then
  begin
    SetArrayLength(UninstallManifestEntries, 0);
    UninstallManifestValid := False;
    Result := True;
    Exit;
  end;

  MatchLen := GetArrayLength(UninstallManifestEntries);
  if MatchLen = 0 then
  begin
    Result := True;
    Exit;
  end;

  Result := WriteManifestEntriesAtomic(AppNorm, UninstallManifestEntries, '5.2.0-migrated');
  SetArrayLength(UninstallManifestEntries, 0);
  UninstallManifestValid := False;
end;

function WriteByteArrayToFile(const FilePath: String; var Data: array of Byte; TotalLen: Integer): Boolean;
var
  H: THandle;
  Written: DWORD;
begin
  Result := False;
  if TotalLen <= 0 then Exit;
  if FileExists(FilePath) or DirExists(FilePath) then Exit;
  H := CreateFileW(FilePath, $40000000, 0, 0, 1, $80, 0);
  if (H = 0) or (H = INVALID_HANDLE_VALUE_U32) or (H = THandle(-1)) then Exit;
  try
    if WriteFileBytes(H, Data[0], DWORD(TotalLen), Written, 0) then
      Result := Written = DWORD(TotalLen);
  finally
    CloseHandle(H);
  end;
end;

function BuildAndWriteSanitizedDat(const OrigRaw, OrigStream: AnsiString; OrigNumRecs, CompiledCodeCount: Integer; const OutDatPath: String): Boolean;
var
  CleanStream, OutBuf: array of Byte;
  RecOff1, StreamLen, RecType, DSize, Idx, SeenCode, CleanPos, KeepRecs, K, I, ChunkCnt, TotalFileLen, StreamCursor, OutCursor, CLen: Integer;
  ChunkCrc, HdrCrc: DWORD;
begin
  Result := False;
  StreamLen := Length(OrigStream);
  SetArrayLength(CleanStream, StreamLen);
  CleanPos := 0;
  RecOff1 := 1;
  Idx := 0;
  SeenCode := 0;
  KeepRecs := 0;

  while (Idx < OrigNumRecs) and (RecOff1 + 9 <= StreamLen) do
  begin
    RecType := ReadUInt16LEAnsi(OrigStream, RecOff1);
    DSize := ReadInt32LEAnsi(OrigStream, RecOff1 + 6);
    if (DSize < 0) or (RecOff1 + 9 + DSize > StreamLen) then Exit;
    Idx := Idx + 1;

    if RecType = $0089 then
    begin
      if IsLegacyRunDeleteRecord(OrigStream, RecOff1 + 10, DSize) then
      begin
        RecOff1 := RecOff1 + 10 + DSize;
        Continue;
      end;
    end
    else if RecType = $0020 then
    begin
      SeenCode := SeenCode + 1;
      if (CompiledCodeCount > 1) and (SeenCode < CompiledCodeCount) then
      begin
        RecOff1 := RecOff1 + 10 + DSize;
        Continue;
      end;
    end;

    for K := 0 to 9 + DSize do
    begin
      CleanStream[CleanPos] := Byte(Ord(OrigStream[RecOff1 + K]));
      CleanPos := CleanPos + 1;
    end;
    KeepRecs := KeepRecs + 1;
    RecOff1 := RecOff1 + 10 + DSize;
  end;
  if (Idx <> OrigNumRecs) or (CleanPos <= 0) then Exit;

  ChunkCnt := (CleanPos + 4095) div 4096;
  TotalFileLen := 448 + ChunkCnt * 12 + CleanPos;
  SetArrayLength(OutBuf, TotalFileLen);

  for I := 0 to 443 do
    OutBuf[I] := Byte(Ord(OrigRaw[I + 1]));
  WriteUInt32LEBytes(OutBuf, 324, DWORD(KeepRecs));
  WriteUInt32LEBytes(OutBuf, 328, DWORD(TotalFileLen));
  HdrCrc := Crc32ByteSlice(OutBuf, 0, 444);
  WriteUInt32LEBytes(OutBuf, 444, HdrCrc);

  StreamCursor := 0;
  OutCursor := 448;
  while StreamCursor < CleanPos do
  begin
    CLen := CleanPos - StreamCursor;
    if CLen > 4096 then CLen := 4096;
    for K := 0 to CLen - 1 do
      OutBuf[OutCursor + 12 + K] := CleanStream[StreamCursor + K];
    ChunkCrc := Crc32ByteSlice(OutBuf, OutCursor + 12, CLen);
    WriteUInt32LEBytes(OutBuf, OutCursor, DWORD(CLen));
    WriteUInt32LEBytes(OutBuf, OutCursor + 4, DWORD(CLen) xor $FFFFFFFF);
    WriteUInt32LEBytes(OutBuf, OutCursor + 8, ChunkCrc);
    StreamCursor := StreamCursor + CLen;
    OutCursor := OutCursor + 12 + CLen;
  end;

  Result := WriteByteArrayToFile(OutDatPath, OutBuf, TotalFileLen);
end;

function FindNextFreeUninstallerSlot(const AppNorm: String; var NewExe, NewDat, NewMsg: String): Boolean;
var
  I: Integer;
  NumStr, CandExe, CandDat, CandMsg: String;
begin
  Result := False;
  NewExe := '';
  NewDat := '';
  NewMsg := '';
  for I := 0 to 99 do
  begin
    NumStr := IntToStr(I);
    while Length(NumStr) < 3 do NumStr := '0' + NumStr;
    CandExe := AddBackslash(AppNorm) + 'unins' + NumStr + '.exe';
    CandDat := AddBackslash(AppNorm) + 'unins' + NumStr + '.dat';
    CandMsg := AddBackslash(AppNorm) + 'unins' + NumStr + '.msg';
    if (not FileExists(CandExe)) and (not FileExists(CandDat)) and (not FileExists(CandMsg)) then
    begin
      NewExe := CandExe;
      NewDat := CandDat;
      NewMsg := CandMsg;
      Result := True;
      Exit;
    end;
  end;
end;

function IsCurrentCleanUninstallerRecordedInRoot(const AppNorm: String; RegRoot: Integer): Boolean;
var
  VClean, VDir, VVer: String;
begin
  Result := RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerClean', VClean)
    and (Trim(VClean) = '1')
    and RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerDir', VDir)
    and IsSameExePath(AddBackslash(VDir) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}')
    and RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerVersion', VVer)
    and (Trim(VVer) <> '')
    and (Trim(VVer) <> '5.2.0');
end;

procedure ClearUninstallerRecordInRoot(RegRoot: Integer);
begin
  RegDeleteValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerVersion');
  RegDeleteValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerDir');
  RegDeleteValue(RegRoot, UninstallRegSubkey, 'QislandUninstallerClean');
end;

function IsExeReferencedInRootEntrypoints(const ExePath: String; RegRoot: Integer): Boolean;
var
  UninsStr, QuietStr: String;
begin
  Result := False;
  if ExePath = '' then Exit;
  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'UninstallString', UninsStr) then
    if IsSameExePath(ExtractExeFromCommand(UninsStr), ExePath) then begin Result := True; Exit; end;
  if RegQueryStringValue(RegRoot, UninstallRegSubkey, 'QuietUninstallString', QuietStr) then
    if IsSameExePath(ExtractExeFromCommand(QuietStr), ExePath) then begin Result := True; Exit; end;
end;

function IsExeReferencedByAnyEntrypoint(const ExePath: String): Boolean;
begin
  Result := IsExeReferencedInRootEntrypoints(ExePath, HKCU) or IsExeReferencedInRootEntrypoints(ExePath, HKLM);
end;

function CleanupOrphanedOwnedUninstallers(const AppNorm, KeepExePath, KeepDatPath, KnownPriorExe: String): Boolean;
var
  I, NumRecs, CodeCnt: Integer;
  NumStr, CandDat, CandExe, CandMsg: String;
  RawOut, StreamOut: AnsiString;
  HasLegacy, OwnedOrphan: Boolean;
  Cands: TArrayOfString;
begin
  Result := True;
  for I := 0 to 99 do
  begin
    NumStr := IntToStr(I);
    while Length(NumStr) < 3 do NumStr := '0' + NumStr;
    CandExe := AddBackslash(AppNorm) + 'unins' + NumStr + '.exe';
    CandDat := AddBackslash(AppNorm) + 'unins' + NumStr + '.dat';
    CandMsg := AddBackslash(AppNorm) + 'unins' + NumStr + '.msg';
    if (not FileExists(CandDat)) and (not FileExists(CandExe)) and (not FileExists(CandMsg)) then Continue;
    if IsSameExePath(CandDat, KeepDatPath) or IsSameExePath(CandExe, KeepExePath) then Continue;
    if IsExeReferencedByAnyEntrypoint(CandExe) then Continue;

    OwnedOrphan := False;
    if FileExists(CandDat) then
      OwnedOrphan := ParseAndVerifyDatLog(CandDat, RawOut, StreamOut, NumRecs, CodeCnt, HasLegacy, Cands)
    else if (KnownPriorExe <> '') and IsSameExePath(CandExe, KnownPriorExe) then
      OwnedOrphan := True;

    if OwnedOrphan then
    begin
      if FileExists(CandDat) and (not DeleteFile(CandDat)) then Result := False;
      if FileExists(CandExe) and (not DeleteFile(CandExe)) then Result := False;
      if FileExists(CandMsg) and (not DeleteFile(CandMsg)) then Result := False;
    end;
  end;
end;

function GetPersistentRecoveryDir(const AppNorm: String): String;
var
  Key: String;
begin
  Result := '';
  if AppNorm = '' then Exit;
  Key := Copy(Lowercase(GetSHA256OfString('{#AppIdGuid}|' + Uppercase(AppNorm))), 1, 16);
  Result := AddBackslash(DataDir()) + 'install-recovery\' + Key;
end;

procedure CleanupPersistentRecoveryDir(const RecDir: String);
var
  JournalPath, CandPath: String;
  FindRec: TFindRec;
begin
  if RecDir = '' then Exit;
  JournalPath := AddBackslash(RecDir) + 'recovery-state.txt';
  if (PreRollbackBakExe <> '') and FileExists(PreRollbackBakExe) then DeleteFile(PreRollbackBakExe);
  if (PreRollbackBakDat <> '') and FileExists(PreRollbackBakDat) then DeleteFile(PreRollbackBakDat);
  if (PreRollbackBakMsg <> '') and FileExists(PreRollbackBakMsg) then DeleteFile(PreRollbackBakMsg);
  if (PreRollbackBakManifest <> '') and FileExists(PreRollbackBakManifest) then DeleteFile(PreRollbackBakManifest);
  if FileExists(JournalPath) then DeleteFile(JournalPath);
  if DirExists(RecDir) and FindFirst(AddBackslash(RecDir) + '.qisland-state-*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        begin
          CandPath := AddBackslash(RecDir) + FindRec.Name;
          DeleteFile(CandPath);
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  if DirExists(RecDir) then RemoveDir(RecDir);
end;

procedure ResetPreRollbackSnapshot();
begin
  PreRollbackValid := False;
  PreRollbackRoot := HKCU;
  PreRollbackAppDir := '';
  PreRollbackRecoveryDir := '';
  PreRollbackPhase := '';
  PreRollbackHadExe := False;
  PreRollbackHadDat := False;
  PreRollbackExe := '';
  PreRollbackDat := '';
  PreRollbackMsg := '';
  PreRollbackBakExe := '';
  PreRollbackBakDat := '';
  PreRollbackBakMsg := '';
  PreRollbackExeSha256 := '';
  PreRollbackDatSha256 := '';
  PreRollbackHadMsg := False;
  PreRollbackMsgSha256 := '';
  PreRollbackHadManifest := False;
  PreRollbackBakManifest := '';
  PreRollbackManifestSha256 := '';
  PreRollbackHadCleanOne := False;
  PreRollbackParsedRaw := '';
  PreRollbackParsedStream := '';
  PreRollbackNumRecs := 0;
  PreRollbackCodeCnt := 0;
  PreRollbackHasLegacy := False;
  SetArrayLength(PreRollbackFileCands, 0);
  SetArrayLength(PreRollbackRegItems, 0);
end;

function RegHasCleanOneInBackup(const Items: TRegBackupItemList): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(Items) - 1 do
  begin
    if (not Items[I].IsDWord)
      and (CompareText(Items[I].Name, 'QislandUninstallerClean') = 0)
      and (Trim(Items[I].StrVal) = '1') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function WritePersistentRecoveryJournal(const RecDir, PhaseVal, FailedList: String): Boolean;
var
  Lines: TArrayOfString;
  RootName, JournalPath: String;
  I, BaseIdx: Integer;
begin
  Result := False;
  if RecDir = '' then Exit;
  if not ForceDirectories(RecDir) then Exit;
  if PreRollbackRoot = HKLM then RootName := 'HKLM' else RootName := 'HKCU';
  BaseIdx := 22;
  SetArrayLength(Lines, BaseIdx + GetArrayLength(PreRollbackRegItems));
  Lines[0] := 'Format=qisland-recovery/1';
  Lines[1] := 'AppId=' + '{#AppIdGuid}';
  Lines[2] := 'AppDir=' + EscapeLineField(PreRollbackAppDir);
  Lines[3] := 'Phase=' + EscapeLineField(PhaseVal);
  Lines[4] := 'RegRoot=' + RootName;
  Lines[5] := 'ExePath=' + EscapeLineField(PreRollbackExe);
  Lines[6] := 'DatPath=' + EscapeLineField(PreRollbackDat);
  Lines[7] := 'MsgPath=' + EscapeLineField(PreRollbackMsg);
  if PreRollbackHadExe then Lines[8] := 'HadExe=1' else Lines[8] := 'HadExe=0';
  Lines[9] := 'ExeSha256=' + PreRollbackExeSha256;
  Lines[10] := 'BakExeName=' + EscapeLineField(ExtractFileName(PreRollbackBakExe));
  if PreRollbackHadDat then Lines[11] := 'HadDat=1' else Lines[11] := 'HadDat=0';
  Lines[12] := 'DatSha256=' + PreRollbackDatSha256;
  Lines[13] := 'BakDatName=' + EscapeLineField(ExtractFileName(PreRollbackBakDat));
  if PreRollbackHadMsg then Lines[14] := 'HadMsg=1' else Lines[14] := 'HadMsg=0';
  Lines[15] := 'MsgSha256=' + PreRollbackMsgSha256;
  Lines[16] := 'BakMsgName=' + EscapeLineField(ExtractFileName(PreRollbackBakMsg));
  if PreRollbackHadManifest then Lines[17] := 'HadManifest=1' else Lines[17] := 'HadManifest=0';
  Lines[18] := 'ManifestSha256=' + PreRollbackManifestSha256;
  Lines[19] := 'BakManifestName=' + EscapeLineField(ExtractFileName(PreRollbackBakManifest));
  if PreRollbackHadCleanOne then Lines[20] := 'HadCleanOne=1' else Lines[20] := 'HadCleanOne=0';
  Lines[21] := 'FailedItems=' + EscapeLineField(FailedList);
  for I := 0 to GetArrayLength(PreRollbackRegItems) - 1 do
  begin
    if PreRollbackRegItems[I].IsDWord then
      Lines[BaseIdx + I] := 'RegItem=DWORD|' + EscapeLineField(PreRollbackRegItems[I].Name) + '|' + IntToStr(PreRollbackRegItems[I].DWordVal)
    else
      Lines[BaseIdx + I] := 'RegItem=SZ|' + EscapeLineField(PreRollbackRegItems[I].Name) + '|' + EscapeLineField(PreRollbackRegItems[I].StrVal);
  end;
  JournalPath := AddBackslash(RecDir) + 'recovery-state.txt';
  if SaveUtf8LinesAtomic(RecDir, JournalPath, Lines) then
  begin
    PreRollbackPhase := PhaseVal;
    Result := True;
  end;
end;

function LoadPersistentRecoverySnapshot(const RecDir, ExpectedAppNorm: String; var PhaseOut, ErrDetail: String): Boolean;
var
  JournalPath, Content, Line, Key, Val, Rest, KindStr, NameStr, ValStr: String;
  BakExeName, BakDatName, BakMsgName, BakManifestName, RootName, AppIdRead, ActualSha: String;
  Lines: TArrayOfString;
  I, EqPos, Pipe1, Pipe2, RegCnt, DVal: Integer;
  VerifyRaw, VerifyStream: AnsiString;
  VerifyNum, VerifyCode: Integer;
  VerifyLegacy: Boolean;
  VerifyCands: TArrayOfString;
begin
  Result := False;
  PhaseOut := '';
  ErrDetail := '';
  ResetPreRollbackSnapshot();
  JournalPath := AddBackslash(RecDir) + 'recovery-state.txt';
  if not FileExists(JournalPath) then
  begin
    ErrDetail := 'missing recovery journal';
    Exit;
  end;
  if not ReadUtf8FileText(JournalPath, Content) then
  begin
    ErrDetail := 'cannot read recovery journal';
    Exit;
  end;
  SplitNonEmptyLines(Content, Lines);
  if GetArrayLength(Lines) < 22 then
  begin
    ErrDetail := 'truncated recovery journal';
    Exit;
  end;

  AppIdRead := '';
  RootName := '';
  BakExeName := '';
  BakDatName := '';
  BakMsgName := '';
  BakManifestName := '';
  RegCnt := 0;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Lines[I];
    EqPos := Pos('=', Line);
    if EqPos <= 1 then Continue;
    Key := Copy(Line, 1, EqPos - 1);
    Val := Copy(Line, EqPos + 1, Length(Line) - EqPos);
    if Key = 'Format' then begin if Val <> 'qisland-recovery/1' then begin ErrDetail := 'unknown recovery journal format'; Exit; end; end
    else if Key = 'AppId' then AppIdRead := Val
    else if Key = 'AppDir' then PreRollbackAppDir := UnescapeLineField(Val)
    else if Key = 'Phase' then PhaseOut := UnescapeLineField(Val)
    else if Key = 'RegRoot' then RootName := Val
    else if Key = 'ExePath' then PreRollbackExe := UnescapeLineField(Val)
    else if Key = 'DatPath' then PreRollbackDat := UnescapeLineField(Val)
    else if Key = 'MsgPath' then PreRollbackMsg := UnescapeLineField(Val)
    else if Key = 'HadExe' then PreRollbackHadExe := (Val = '1')
    else if Key = 'ExeSha256' then PreRollbackExeSha256 := Val
    else if Key = 'BakExeName' then BakExeName := UnescapeLineField(Val)
    else if Key = 'HadDat' then PreRollbackHadDat := (Val = '1')
    else if Key = 'DatSha256' then PreRollbackDatSha256 := Val
    else if Key = 'BakDatName' then BakDatName := UnescapeLineField(Val)
    else if Key = 'HadMsg' then PreRollbackHadMsg := (Val = '1')
    else if Key = 'MsgSha256' then PreRollbackMsgSha256 := Val
    else if Key = 'BakMsgName' then BakMsgName := UnescapeLineField(Val)
    else if Key = 'HadManifest' then PreRollbackHadManifest := (Val = '1')
    else if Key = 'ManifestSha256' then PreRollbackManifestSha256 := Val
    else if Key = 'BakManifestName' then BakManifestName := UnescapeLineField(Val)
    else if Key = 'HadCleanOne' then PreRollbackHadCleanOne := (Val = '1')
    else if Key = 'RegItem' then
    begin
      Pipe1 := Pos('|', Val);
      if Pipe1 <= 1 then begin ErrDetail := 'invalid reg item in recovery journal'; Exit; end;
      KindStr := Copy(Val, 1, Pipe1 - 1);
      Rest := Copy(Val, Pipe1 + 1, Length(Val) - Pipe1);
      Pipe2 := Pos('|', Rest);
      if Pipe2 <= 1 then begin ErrDetail := 'invalid reg item name in recovery journal'; Exit; end;
      NameStr := UnescapeLineField(Copy(Rest, 1, Pipe2 - 1));
      ValStr := Copy(Rest, Pipe2 + 1, Length(Rest) - Pipe2);
      SetArrayLength(PreRollbackRegItems, RegCnt + 1);
      PreRollbackRegItems[RegCnt].Name := NameStr;
      if KindStr = 'DWORD' then
      begin
        DVal := StrToIntDef(ValStr, -1);
        if (DVal < 0) and (ValStr <> IntToStr(DVal)) then begin ErrDetail := 'invalid dword in recovery journal'; Exit; end;
        PreRollbackRegItems[RegCnt].IsDWord := True;
        PreRollbackRegItems[RegCnt].DWordVal := DWORD(DVal);
      end
      else
      begin
        PreRollbackRegItems[RegCnt].IsDWord := False;
        PreRollbackRegItems[RegCnt].StrVal := UnescapeLineField(ValStr);
      end;
      RegCnt := RegCnt + 1;
    end;
  end;

  if (CompareText(AppIdRead, '{#AppIdGuid}') <> 0)
    or (not IsSameExePath(AddBackslash(PreRollbackAppDir) + '{#AppExe}', AddBackslash(ExpectedAppNorm) + '{#AppExe}'))
    or (RegCnt = 0)
    or (PreRollbackExe = '')
    or (PreRollbackDat = '') then
  begin
    ErrDetail := 'recovery journal ownership mismatch';
    Exit;
  end;
  if RootName = 'HKLM' then PreRollbackRoot := HKLM else PreRollbackRoot := HKCU;

  if PreRollbackHadExe then
  begin
    if BakExeName = '' then begin ErrDetail := 'missing backed up exe name'; Exit; end;
    PreRollbackBakExe := AddBackslash(RecDir) + BakExeName;
    if (not TrySafeSha256(PreRollbackBakExe, ActualSha)) or (ActualSha <> PreRollbackExeSha256) then
    begin
      ErrDetail := 'backed up uninstaller exe failed verification';
      Exit;
    end;
  end;
  if PreRollbackHadDat then
  begin
    if BakDatName = '' then begin ErrDetail := 'missing backed up dat name'; Exit; end;
    PreRollbackBakDat := AddBackslash(RecDir) + BakDatName;
    if (not TrySafeSha256(PreRollbackBakDat, ActualSha)) or (ActualSha <> PreRollbackDatSha256)
      or (not ParseAndVerifyDatLog(PreRollbackBakDat, PreRollbackParsedRaw, PreRollbackParsedStream, PreRollbackNumRecs, PreRollbackCodeCnt, PreRollbackHasLegacy, PreRollbackFileCands)) then
    begin
      ErrDetail := 'backed up uninstall log failed verification';
      Exit;
    end;
  end;
  if PreRollbackHadMsg then
  begin
    if BakMsgName = '' then begin ErrDetail := 'missing backed up msg name'; Exit; end;
    PreRollbackBakMsg := AddBackslash(RecDir) + BakMsgName;
    if (not TrySafeSha256(PreRollbackBakMsg, ActualSha)) or (ActualSha <> PreRollbackMsgSha256) then
    begin
      ErrDetail := 'backed up msg file failed verification';
      Exit;
    end;
  end;
  if PreRollbackHadManifest then
  begin
    if BakManifestName = '' then begin ErrDetail := 'missing backed up manifest name'; Exit; end;
    PreRollbackBakManifest := AddBackslash(RecDir) + BakManifestName;
    if (not TrySafeSha256(PreRollbackBakManifest, ActualSha)) or (ActualSha <> PreRollbackManifestSha256) then
    begin
      ErrDetail := 'backed up manifest failed verification';
      Exit;
    end;
  end;

  { Unused locals check avoidance }
  VerifyRaw := PreRollbackParsedRaw;
  VerifyStream := PreRollbackParsedStream;
  VerifyNum := PreRollbackNumRecs;
  VerifyCode := PreRollbackCodeCnt;
  VerifyLegacy := PreRollbackHasLegacy;
  VerifyCands := PreRollbackFileCands;

  PreRollbackRecoveryDir := RecDir;
  PreRollbackPhase := PhaseOut;
  PreRollbackValid := True;
  Result := True;
end;

function CheckExistingTargetFilesReadable(const AppNorm, ExePath, DatPath: String; var ErrDetail: String): Boolean;
var
  DummySha, ManifestPath, RegExe, RegDat, UninsStr, QuietStr: String;
  RootToCheck: Integer;
begin
  Result := False;
  ErrDetail := '';
  if (ExePath <> '') and FileExists(ExePath) then
    if not TrySafeSha256(ExePath, DummySha) then
    begin
      ErrDetail := 'existing uninstaller exe is locked or unreadable: ' + ExtractFileName(ExePath);
      Exit;
    end;
  if (DatPath <> '') and FileExists(DatPath) then
    if not TrySafeSha256(DatPath, DummySha) then
    begin
      ErrDetail := 'existing uninstall log is locked or unreadable: ' + ExtractFileName(DatPath);
      Exit;
    end;
  ManifestPath := AddBackslash(AppNorm) + InstallManifestName;
  if FileExists(ManifestPath) then
    if not TrySafeSha256(ManifestPath, DummySha) then
    begin
      ErrDetail := 'existing manifest is locked or unreadable: ' + InstallManifestName;
      Exit;
    end;

  for RootToCheck := 0 to 1 do
  begin
    if RootToCheck = 0 then
    begin
      if RegQueryStringValue(HKCU, UninstallRegSubkey, 'UninstallString', UninsStr) then
      begin
        RegExe := NormalizeFullPath(ExtractExeFromCommand(UninsStr));
        if (RegExe <> '') and IsSameExePath(AddBackslash(ExtractFileDir(RegExe)) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}') then
        begin
          if FileExists(RegExe) and (not TrySafeSha256(RegExe, DummySha)) then begin ErrDetail := 'active uninstaller exe locked: ' + ExtractFileName(RegExe); Exit; end;
          RegDat := Copy(RegExe, 1, Length(RegExe) - 4) + '.dat';
          if FileExists(RegDat) and (not TrySafeSha256(RegDat, DummySha)) then begin ErrDetail := 'active uninstall log locked: ' + ExtractFileName(RegDat); Exit; end;
        end;
      end;
      if RegQueryStringValue(HKCU, UninstallRegSubkey, 'QuietUninstallString', QuietStr) then
      begin
        RegExe := NormalizeFullPath(ExtractExeFromCommand(QuietStr));
        if (RegExe <> '') and IsSameExePath(AddBackslash(ExtractFileDir(RegExe)) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}') then
          if FileExists(RegExe) and (not TrySafeSha256(RegExe, DummySha)) then begin ErrDetail := 'active quiet uninstaller exe locked: ' + ExtractFileName(RegExe); Exit; end;
      end;
    end
    else
    begin
      if RegQueryStringValue(HKLM, UninstallRegSubkey, 'UninstallString', UninsStr) then
      begin
        RegExe := NormalizeFullPath(ExtractExeFromCommand(UninsStr));
        if (RegExe <> '') and IsSameExePath(AddBackslash(ExtractFileDir(RegExe)) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}') then
        begin
          if FileExists(RegExe) and (not TrySafeSha256(RegExe, DummySha)) then begin ErrDetail := 'active HKLM uninstaller exe locked: ' + ExtractFileName(RegExe); Exit; end;
          RegDat := Copy(RegExe, 1, Length(RegExe) - 4) + '.dat';
          if FileExists(RegDat) and (not TrySafeSha256(RegDat, DummySha)) then begin ErrDetail := 'active HKLM uninstall log locked: ' + ExtractFileName(RegDat); Exit; end;
        end;
      end;
    end;
  end;
  Result := True;
end;

function SnapshotPreInstallState(const AppNorm: String; OldRoot: Integer; const OldExe, OldDat, OldMsg: String; var ErrDetail: String): Boolean;
var
  Names, VerifyCands: TArrayOfString;
  I, Count, VerifyNum, VerifyCode: Integer;
  S, RecDir, ManifestPath, OrigSha, VerifySha, UninsStrVal, QuietStrVal: String;
  D: Cardinal;
  SawUnins, HadQuietName, SawQuiet, VerifyLegacy, ExeExists, DatExists: Boolean;
  VerifyRaw, VerifyStream: AnsiString;
begin
  Result := False;
  ErrDetail := '';
  ResetPreRollbackSnapshot();
  if (AppNorm = '') or (OldExe = '') or (OldDat = '') then
  begin
    ErrDetail := 'invalid pre-install path arguments';
    Exit;
  end;

  ExeExists := FileExists(OldExe);
  DatExists := FileExists(OldDat);
  if DatExists then
  begin
    if not ParseAndVerifyDatLog(OldDat, PreRollbackParsedRaw, PreRollbackParsedStream, PreRollbackNumRecs, PreRollbackCodeCnt, PreRollbackHasLegacy, PreRollbackFileCands) then
    begin
      ErrDetail := 'cannot read or verify uninstall log: ' + ExtractFileName(OldDat);
      Exit;
    end;
  end;

  if not RegGetValueNames(OldRoot, UninstallRegSubkey, Names) then
  begin
    ErrDetail := 'cannot read uninstall registry values';
    Exit;
  end;

  Count := 0;
  SawUnins := False;
  HadQuietName := False;
  SawQuiet := False;
  UninsStrVal := '';
  QuietStrVal := '';
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    if CompareText(Names[I], 'QuietUninstallString') = 0 then HadQuietName := True;
    if RegQueryStringValue(OldRoot, UninstallRegSubkey, Names[I], S) then
    begin
      SetArrayLength(PreRollbackRegItems, Count + 1);
      PreRollbackRegItems[Count].Name := Names[I];
      PreRollbackRegItems[Count].IsDWord := False;
      PreRollbackRegItems[Count].StrVal := S;
      Count := Count + 1;
      if CompareText(Names[I], 'UninstallString') = 0 then
      begin
        SawUnins := True;
        UninsStrVal := S;
      end
      else if CompareText(Names[I], 'QuietUninstallString') = 0 then
      begin
        SawQuiet := True;
        QuietStrVal := S;
      end;
    end
    else if RegQueryDWordValue(OldRoot, UninstallRegSubkey, Names[I], D) then
    begin
      SetArrayLength(PreRollbackRegItems, Count + 1);
      PreRollbackRegItems[Count].Name := Names[I];
      PreRollbackRegItems[Count].IsDWord := True;
      PreRollbackRegItems[Count].DWordVal := D;
      Count := Count + 1;
    end;
  end;

  if Count = 0 then
  begin
    ErrDetail := 'cannot snapshot uninstall registry values';
    Exit;
  end;
  if ExeExists and DatExists then
  begin
    if (not SawUnins) or (not IsSameExePath(ExtractExeFromCommand(UninsStrVal), OldExe)) then
    begin
      ErrDetail := 'cannot snapshot UninstallString registry value';
      Exit;
    end;
    if HadQuietName and ((not SawQuiet) or (not IsSameExePath(ExtractExeFromCommand(QuietStrVal), OldExe))) then
    begin
      ErrDetail := 'cannot snapshot QuietUninstallString registry value';
      Exit;
    end;
  end;

  RecDir := GetPersistentRecoveryDir(AppNorm);
  if (RecDir = '') or (not ForceDirectories(RecDir)) then
  begin
    ErrDetail := 'cannot create persistent recovery directory';
    Exit;
  end;

  if ExeExists then
  begin
    PreRollbackHadExe := True;
    PreRollbackBakExe := AddBackslash(RecDir) + ExtractFileName(OldExe);
    if (not CopyFile(OldExe, PreRollbackBakExe, False))
      or (not TrySafeSha256(OldExe, OrigSha))
      or (not TrySafeSha256(PreRollbackBakExe, PreRollbackExeSha256))
      or (PreRollbackExeSha256 <> OrigSha) then
    begin
      ErrDetail := 'cannot back up or verify uninstaller exe: ' + ExtractFileName(OldExe);
      CleanupPersistentRecoveryDir(RecDir);
      Exit;
    end;
  end;

  if DatExists then
  begin
    PreRollbackHadDat := True;
    PreRollbackBakDat := AddBackslash(RecDir) + ExtractFileName(OldDat);
    if (not CopyFile(OldDat, PreRollbackBakDat, False))
      or (not TrySafeSha256(OldDat, OrigSha))
      or (not TrySafeSha256(PreRollbackBakDat, PreRollbackDatSha256))
      or (PreRollbackDatSha256 <> OrigSha) then
    begin
      ErrDetail := 'cannot back up or verify uninstall log: ' + ExtractFileName(OldDat);
      CleanupPersistentRecoveryDir(RecDir);
      Exit;
    end;
    if not ParseAndVerifyDatLog(PreRollbackBakDat, VerifyRaw, VerifyStream, VerifyNum, VerifyCode, VerifyLegacy, VerifyCands) then
    begin
      ErrDetail := 'backup verify failed for ' + ExtractFileName(OldDat);
      CleanupPersistentRecoveryDir(RecDir);
      Exit;
    end;
  end;

  if (OldMsg <> '') and FileExists(OldMsg) then
  begin
    PreRollbackHadMsg := True;
    PreRollbackBakMsg := AddBackslash(RecDir) + ExtractFileName(OldMsg);
    if (not CopyFile(OldMsg, PreRollbackBakMsg, False))
      or (not TrySafeSha256(OldMsg, OrigSha))
      or (not TrySafeSha256(PreRollbackBakMsg, VerifySha))
      or (VerifySha <> OrigSha) then
    begin
      ErrDetail := 'cannot back up or verify message file: ' + ExtractFileName(OldMsg);
      CleanupPersistentRecoveryDir(RecDir);
      Exit;
    end;
    PreRollbackMsgSha256 := VerifySha;
  end;

  ManifestPath := AddBackslash(AppNorm) + InstallManifestName;
  if FileExists(ManifestPath) then
  begin
    PreRollbackHadManifest := True;
    PreRollbackBakManifest := AddBackslash(RecDir) + InstallManifestName;
    if (not CopyFile(ManifestPath, PreRollbackBakManifest, False))
      or (not TrySafeSha256(ManifestPath, OrigSha))
      or (not TrySafeSha256(PreRollbackBakManifest, VerifySha))
      or (VerifySha <> OrigSha) then
    begin
      ErrDetail := 'cannot back up or verify manifest: ' + InstallManifestName;
      CleanupPersistentRecoveryDir(RecDir);
      Exit;
    end;
    PreRollbackManifestSha256 := VerifySha;
  end;

  PreRollbackRoot := OldRoot;
  PreRollbackAppDir := AppNorm;
  PreRollbackRecoveryDir := RecDir;
  PreRollbackExe := OldExe;
  PreRollbackDat := OldDat;
  PreRollbackMsg := OldMsg;
  PreRollbackHadCleanOne := RegHasCleanOneInBackup(PreRollbackRegItems);

  if not WritePersistentRecoveryJournal(RecDir, 'snapshot', '') then
  begin
    ErrDetail := 'cannot persist or verify recovery journal';
    CleanupPersistentRecoveryDir(RecDir);
    Exit;
  end;

  PreRollbackValid := True;
  Result := True;
end;

function JournalPhaseRank(const PhaseStr: String): Integer;
begin
  if PhaseStr = 'rolledback-incomplete' then Result := 4
  else if PhaseStr = 'postinstall' then Result := 3
  else if PhaseStr = 'installing' then Result := 2
  else if PhaseStr = 'snapshot' then Result := 1
  else Result := 0;
end;

function QuickParseJournalCandidate(const CandidatePath, ExpectedAppNorm: String; var RankOut: Integer): Boolean;
var
  Content, Line, Key, Val, AppIdRead, AppDirRead, PhaseRead: String;
  Lines: TArrayOfString;
  I, EqPos: Integer;
begin
  Result := False;
  RankOut := 0;
  if not ReadUtf8FileText(CandidatePath, Content) then Exit;
  SplitNonEmptyLines(Content, Lines);
  if GetArrayLength(Lines) < 22 then Exit;
  AppIdRead := '';
  AppDirRead := '';
  PhaseRead := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Lines[I];
    EqPos := Pos('=', Line);
    if EqPos <= 1 then Continue;
    Key := Copy(Line, 1, EqPos - 1);
    Val := Copy(Line, EqPos + 1, Length(Line) - EqPos);
    if (Key = 'Format') and (Val <> 'qisland-recovery/1') then Exit
    else if Key = 'AppId' then AppIdRead := Val
    else if Key = 'AppDir' then AppDirRead := UnescapeLineField(Val)
    else if Key = 'Phase' then PhaseRead := UnescapeLineField(Val);
  end;
  if CompareText(AppIdRead, '{#AppIdGuid}') <> 0 then Exit;
  if not IsSameExePath(AddBackslash(AppDirRead) + '{#AppExe}', AddBackslash(ExpectedAppNorm) + '{#AppExe}') then Exit;
  RankOut := JournalPhaseRank(PhaseRead);
  Result := RankOut > 0;
end;

{ Returns: 1 = JournalPath ready, 0 = no journal or backup found, -1 = found unrecoverable journal leftovers }
function ResolveRecoveryJournalInDir(const RecDir, ExpectedAppNorm, JournalPath: String; var ErrDetail: String): Integer;
var
  FindRec: TFindRec;
  BestPath, CandPath, LowerName, BestSha, RestoredSha: String;
  SawStateArtifact: Boolean;
  BestRank, CandRank: Integer;
begin
  Result := 0;
  ErrDetail := '';
  if (RecDir = '') or (not DirExists(RecDir)) then Exit;
  if FileExists(JournalPath) then
  begin
    Result := 1;
    Exit;
  end;

  BestPath := '';
  BestRank := 0;
  SawStateArtifact := False;
  if FindFirst(AddBackslash(RecDir) + '.qisland-state-*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        begin
          SawStateArtifact := True;
          CandPath := AddBackslash(RecDir) + FindRec.Name;
          LowerName := Lowercase(FindRec.Name);
          if (Pos('.qisland-state-bak-', LowerName) = 1) or (Pos('.qisland-state-tmp-', LowerName) = 1) then
          begin
            if QuickParseJournalCandidate(CandPath, ExpectedAppNorm, CandRank) then
            begin
              if CandRank > BestRank then
              begin
                BestRank := CandRank;
                BestPath := CandPath;
              end;
            end;
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;

  if BestPath <> '' then
  begin
    if TrySafeSha256(BestPath, BestSha)
      and CopyFile(BestPath, JournalPath, False)
      and TrySafeSha256(JournalPath, RestoredSha)
      and (RestoredSha = BestSha) then
    begin
      Log('Recovered interrupted journal file ' + ExtractFileName(BestPath) + ' -> recovery-state.txt');
      Result := 1;
      Exit;
    end;
    ErrDetail := 'cannot restore verified backup recovery journal: ' + ExtractFileName(BestPath);
    Result := -1;
    Exit;
  end;

  if SawStateArtifact then
  begin
    ErrDetail := 'interrupted recovery journal staging/backup files are unreadable';
    Result := -1;
  end;
end;

function PrepareRollbackSnapshotAndVerify(var ErrMsg: String): Boolean;
var
  AppNorm, OldExe, OldDat, OldMsg, ErrDetail, RecDir, JournalPath, PersistedPhase, RestoredSha: String;
  OldRoot, JournalResolve: Integer;
begin
  Result := True;
  ErrMsg := '';
  PreInstallOwnedUninstaller := False;
  ResetPreRollbackSnapshot();
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  if AppNorm = '' then Exit;

  RecDir := GetPersistentRecoveryDir(AppNorm);
  JournalPath := AddBackslash(RecDir) + 'recovery-state.txt';
  JournalResolve := ResolveRecoveryJournalInDir(RecDir, AppNorm, JournalPath, ErrDetail);
  if JournalResolve < 0 then
  begin
    ResetPreRollbackSnapshot();
    ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), [ErrDetail]);
    Log('Existing interrupted journal artifacts cannot be restored safely: ' + ErrDetail);
    Result := False;
    Exit;
  end;
  if JournalResolve > 0 then
  begin
    if LoadPersistentRecoverySnapshot(RecDir, AppNorm, PersistedPhase, ErrDetail) then
    begin
      if (PersistedPhase = 'installing') or (PersistedPhase = 'postinstall') or (PersistedPhase = 'rolledback-incomplete') then
      begin
        if not CheckExistingTargetFilesReadable(AppNorm, PreRollbackExe, PreRollbackDat, ErrDetail) then
        begin
          ResetPreRollbackSnapshot();
          ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), [ErrDetail]);
          Log('Pending recovery takeover blocked by locked/unreadable file: ' + ErrDetail);
          Result := False;
          Exit;
        end;
        if PreRollbackHadExe and FileExists(PreRollbackBakExe) then
          if (not FileExists(PreRollbackExe)) or (not (TrySafeSha256(PreRollbackExe, RestoredSha) and (RestoredSha = PreRollbackExeSha256))) then
          begin
            if (not CopyFile(PreRollbackBakExe, PreRollbackExe, False))
              or (not TrySafeSha256(PreRollbackExe, RestoredSha))
              or (RestoredSha <> PreRollbackExeSha256) then
            begin
              ResetPreRollbackSnapshot();
              ErrDetail := 'failed to restore/verify uninstaller exe from recovery snapshot';
              ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), [ErrDetail]);
              Log(ErrDetail);
              Result := False;
              Exit;
            end;
          end;
        if PreRollbackHadDat and FileExists(PreRollbackBakDat) then
          if (not FileExists(PreRollbackDat)) or (not ParseAndVerifyDatLog(PreRollbackDat, PreRollbackParsedRaw, PreRollbackParsedStream, PreRollbackNumRecs, PreRollbackCodeCnt, PreRollbackHasLegacy, PreRollbackFileCands)) then
          begin
            Log('Restoring corrupted or missing live uninstall log from persisted recovery snapshot before re-install: ' + PreRollbackDat);
            if (not CopyFile(PreRollbackBakDat, PreRollbackDat, False))
              or (not TrySafeSha256(PreRollbackDat, RestoredSha))
              or (RestoredSha <> PreRollbackDatSha256)
              or (not ParseAndVerifyDatLog(PreRollbackDat, PreRollbackParsedRaw, PreRollbackParsedStream, PreRollbackNumRecs, PreRollbackCodeCnt, PreRollbackHasLegacy, PreRollbackFileCands)) then
            begin
              ResetPreRollbackSnapshot();
              ErrDetail := 'failed to restore/verify uninstall log from recovery snapshot';
              ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), [ErrDetail]);
              Log(ErrDetail);
              Result := False;
              Exit;
            end;
          end;
        PreInstallOwnedUninstaller := True;
        Log('Adopted persisted recovery snapshot (phase=' + PersistedPhase + ', exe=' + PreRollbackExe + ', hadExe=' + IntToStr(Integer(PreRollbackHadExe)) + ', hadDat=' + IntToStr(Integer(PreRollbackHadDat)) + ')');
        Exit;
      end;
      { Stale snapshot-only journal from an aborted pre-install run: verify live installation fresh below }
      ResetPreRollbackSnapshot();
    end
    else
    begin
      { Persisted journal exists but cannot be read/verified: do NOT destroy it or proceed blindly }
      ResetPreRollbackSnapshot();
      ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), ['pending recovery state unreadable: ' + ErrDetail]);
      Log('Existing recovery journal unreadable/corrupt (stopping before file copy): ' + ErrDetail);
      Result := False;
      Exit;
    end;
  end;

  if not FindExistingQislandUninstallerCandidate(AppNorm, OldRoot, OldExe, OldDat, OldMsg) then
  begin
    if (RecDir <> '') and FileExists(JournalPath) then CleanupPersistentRecoveryDir(RecDir);
    Exit;
  end;
  PreInstallOwnedUninstaller := True;

  if not SnapshotPreInstallState(AppNorm, OldRoot, OldExe, OldDat, OldMsg, ErrDetail) then
  begin
    ResetPreRollbackSnapshot();
    ErrMsg := FmtMessage(CustomMessage('SnapshotFailed'), [ErrDetail]);
    Log('Pre-install snapshot verification failed (stopping before file copy): ' + ErrDetail);
    Result := False;
  end
  else
  begin
    Log('Pre-install snapshot verified: exe=' + PreRollbackExe + ', dat=' + PreRollbackDat + ', hadExe=' + IntToStr(Integer(PreRollbackHadExe)) + ', hadDat=' + IntToStr(Integer(PreRollbackHadDat)));
  end;
end;

{ 确认归属并已在 PrepareToInstall 保存完整回滚快照后，在此阶段仅补充迁移结构化文件记录 }
procedure MigrateLegacyUninstallLog();
var
  AppNorm, ManifestPath: String;
  VerifyEntries: TManifestEntryList;
begin
  LegacyLogResetOk := True;
  ManifestMigrationOk := True;
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  if AppNorm = '' then Exit;
  if not PreInstallOwnedUninstaller then Exit;
  if not PreRollbackValid then
  begin
    ManifestMigrationOk := False;
    LegacyLogResetOk := False;
    Exit;
  end;

  if PreRollbackHadDat then
  begin
    if PreRollbackHasLegacy or (not IsCurrentCleanUninstallerRecordedInRoot(AppNorm, PreRollbackRoot)) then
      ManifestMigrationOk := EnsureManifestFromCandidates(AppNorm, PreRollbackFileCands);
  end
  else
  begin
    { Permanent missing .dat: preserve existing manifest if present and valid; never invent unverified entries }
    ManifestPath := AddBackslash(AppNorm) + InstallManifestName;
    if FileExists(ManifestPath) then
      ManifestMigrationOk := LoadUninstallManifestFromFile(ManifestPath, AppNorm, VerifyEntries);
  end;
end;

procedure CleanupFailedStagedUninstaller(const TmpDatPath, NewExe, NewDat, NewMsg: String);
var
  KeepNewFiles: Boolean;
begin
  if (TmpDatPath <> '') and FileExists(TmpDatPath) then DeleteFile(TmpDatPath);
  KeepNewFiles := (NewExe <> '') and IsExeReferencedByAnyEntrypoint(NewExe);
  if KeepNewFiles then
  begin
    Log('Skipped deleting staged uninstaller files because an active registry entrypoint still references ' + NewExe);
    Exit;
  end;
  if (NewDat <> '') and FileExists(NewDat) then DeleteFile(NewDat);
  if (NewExe <> '') and FileExists(NewExe) then DeleteFile(NewExe);
  if (NewMsg <> '') and FileExists(NewMsg) then DeleteFile(NewMsg);
end;

function WriteAndVerifyRegString(RegRoot: Integer; const ValueName, ValueData: String): Boolean;
var
  ReadBack: String;
begin
  Result := RegWriteStringValue(RegRoot, UninstallRegSubkey, ValueName, ValueData)
    and RegQueryStringValue(RegRoot, UninstallRegSubkey, ValueName, ReadBack)
    and (ReadBack = ValueData);
end;

function WriteUninstallerRecord(): Boolean;
var
  AppNorm, ActExe, ActDat, ActMsg, NewExe, NewDat, NewMsg, TmpDatPath: String;
  OrigUninsStr, OrigQuietStr, VerifyUninsStr, VerifyQuietStr, VerifyDatPath, ReadVer, ReadDir, ReadClean: String;
  ActRoot, NumRecs, CodeCnt, VerifyNumRecs, VerifyCodeCnt: Integer;
  RawOut, StreamOut, VerifyRaw, VerifyStream: AnsiString;
  HasLegacy, VerifyHasLegacy, HadUnins, HadQuiet, QuietOk, NeedsSwitch, OrphanCleanOk, CleanRegOk: Boolean;
  Cands, VerifyCands: TArrayOfString;
begin
  Result := False;
  LegacyLogResetOk := False;
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  if AppNorm = '' then Exit;

  if not ResolveOwnedQislandUninstaller(AppNorm, ActRoot, ActExe, ActDat, ActMsg) then
  begin
    { Ownership could not be confirmed: do NOT blindly delete HKCU/HKLM clean flags }
    Log('WriteUninstallerRecord: could not resolve owned uninstaller for ' + AppNorm);
    Exit;
  end;

  if not ParseAndVerifyDatLog(ActDat, RawOut, StreamOut, NumRecs, CodeCnt, HasLegacy, Cands) then
  begin
    ClearUninstallerRecordInRoot(ActRoot);
    Exit;
  end;

  if (not ManifestMigrationOk) or HasLegacy or (not IsCurrentCleanUninstallerRecordedInRoot(AppNorm, ActRoot)) then
    ManifestMigrationOk := EnsureManifestFromCandidates(AppNorm, Cands);

  if not ManifestMigrationOk then
  begin
    ClearUninstallerRecordInRoot(ActRoot);
    Exit;
  end;

  NeedsSwitch := HasLegacy or ((CodeCnt > 1) and (not IsCurrentCleanUninstallerRecordedInRoot(AppNorm, ActRoot)));
  if NeedsSwitch then
  begin
    if not FindNextFreeUninstallerSlot(AppNorm, NewExe, NewDat, NewMsg) then
    begin
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    TmpDatPath := CreateUniqueStagingPath(AppNorm, '.qisland-unins-staged-', '.tmp');
    if TmpDatPath = '' then
    begin
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;
    if not BuildAndWriteSanitizedDat(RawOut, StreamOut, NumRecs, CodeCnt, TmpDatPath) then
    begin
      CleanupFailedStagedUninstaller(TmpDatPath, '', '', '');
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    if not CopyFile(ActExe, NewExe, True) then
    begin
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    if FileExists(ActMsg) and (not CopyFile(ActMsg, NewMsg, True)) then
    begin
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    if not RenameFile(TmpDatPath, NewDat) then
    begin
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    if (not FileExists(NewExe))
      or (not ParseAndVerifyDatLog(NewDat, VerifyRaw, VerifyStream, VerifyNumRecs, VerifyCodeCnt, VerifyHasLegacy, VerifyCands))
      or VerifyHasLegacy then
    begin
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    HadUnins := RegQueryStringValue(ActRoot, UninstallRegSubkey, 'UninstallString', OrigUninsStr);
    HadQuiet := RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString', OrigQuietStr);
    if (not WriteAndVerifyRegString(ActRoot, 'UninstallString', '"' + NewExe + '"'))
      or (not WriteAndVerifyRegString(ActRoot, 'QuietUninstallString', '"' + NewExe + '" /SILENT')) then
    begin
      if HadUnins then WriteAndVerifyRegString(ActRoot, 'UninstallString', OrigUninsStr);
      if HadQuiet then WriteAndVerifyRegString(ActRoot, 'QuietUninstallString', OrigQuietStr)
      else RegDeleteValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString');
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    QuietOk := RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString', VerifyQuietStr)
      and IsSilentCmdArgs(VerifyQuietStr, NewExe);
    if (not RegQueryStringValue(ActRoot, UninstallRegSubkey, 'UninstallString', VerifyUninsStr))
      or (not IsSameExePath(ExtractExeFromCommand(VerifyUninsStr), NewExe))
      or (not QuietOk) then
    begin
      if HadUnins then WriteAndVerifyRegString(ActRoot, 'UninstallString', OrigUninsStr);
      if HadQuiet then WriteAndVerifyRegString(ActRoot, 'QuietUninstallString', OrigQuietStr)
      else RegDeleteValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString');
      CleanupFailedStagedUninstaller(TmpDatPath, NewExe, NewDat, NewMsg);
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;

    if not IsExeReferencedByAnyEntrypoint(ActExe) then
    begin
      if FileExists(ActDat) then DeleteFile(ActDat);
      if FileExists(ActExe) then DeleteFile(ActExe);
      if FileExists(ActMsg) then DeleteFile(ActMsg);
    end;
    ActExe := NewExe;
    ActDat := NewDat;
    ActMsg := NewMsg;
  end
  else
  begin
    { Ensure QuietUninstallString exists, matches ActExe, and has silent flag }
    if (not RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString', VerifyQuietStr))
      or (not IsSilentCmdArgs(VerifyQuietStr, ActExe)) then
    begin
      if not WriteAndVerifyRegString(ActRoot, 'QuietUninstallString', '"' + ActExe + '" /SILENT') then
      begin
        ClearUninstallerRecordInRoot(ActRoot);
        Exit;
      end;
    end;
  end;

  OrphanCleanOk := CleanupOrphanedOwnedUninstallers(AppNorm, ActExe, ActDat, PreRollbackExe);
  QuietOk := RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QuietUninstallString', VerifyQuietStr)
    and IsSilentCmdArgs(VerifyQuietStr, ActExe);
  LegacyLogResetOk := ResolveOwnedQislandUninstallerInRoot(AppNorm, ActRoot, NewExe, VerifyDatPath, NewMsg)
    and IsSameExePath(NewExe, ActExe)
    and RegQueryStringValue(ActRoot, UninstallRegSubkey, 'UninstallString', VerifyUninsStr)
    and IsSameExePath(ExtractExeFromCommand(VerifyUninsStr), ActExe)
    and QuietOk
    and ParseAndVerifyDatLog(VerifyDatPath, VerifyRaw, VerifyStream, VerifyNumRecs, VerifyCodeCnt, VerifyHasLegacy, VerifyCands)
    and (not VerifyHasLegacy)
    and OrphanCleanOk
    and ManifestMigrationOk;

  if LegacyLogResetOk then
  begin
    CleanRegOk := WriteAndVerifyRegString(ActRoot, 'QislandUninstallerVersion', '{#AppVersion}')
      and WriteAndVerifyRegString(ActRoot, 'QislandUninstallerDir', AppNorm)
      and WriteAndVerifyRegString(ActRoot, 'QislandUninstallerClean', '1')
      and RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QislandUninstallerVersion', ReadVer)
      and (ReadVer = '{#AppVersion}')
      and RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QislandUninstallerDir', ReadDir)
      and IsSameExePath(AddBackslash(ReadDir) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}')
      and RegQueryStringValue(ActRoot, UninstallRegSubkey, 'QislandUninstallerClean', ReadClean)
      and (ReadClean = '1');
    if not CleanRegOk then
    begin
      LegacyLogResetOk := False;
      ClearUninstallerRecordInRoot(ActRoot);
      Exit;
    end;
    Result := True;
  end
  else
    ClearUninstallerRecordInRoot(ActRoot);
end;

procedure AppendRollbackFailure(var FailedList: String; const Item: String);
begin
  if FailedList = '' then
    FailedList := Item
  else
    FailedList := FailedList + '; ' + Item;
end;

function VerifyRestoredUninstallerPair(const ExePath, ExpectedExeSha, ExpectedDatSha: String): Boolean;
var
  ExeNorm, DatPath, ActualExeSha, ActualDatSha: String;
  VRaw, VStream: AnsiString;
  VNum, VCode: Integer;
  VLegacy: Boolean;
  VCands: TArrayOfString;
begin
  Result := False;
  ExeNorm := NormalizeFullPath(ExePath);
  if (ExeNorm = '') or (Length(ExeNorm) <= 4) then Exit;
  if not IsUninstallerExeName(ExtractFileName(ExeNorm)) then Exit;
  if (not TrySafeSha256(ExeNorm, ActualExeSha)) or (ActualExeSha <> ExpectedExeSha) then Exit;
  DatPath := Copy(ExeNorm, 1, Length(ExeNorm) - 4) + '.dat';
  if (not TrySafeSha256(DatPath, ActualDatSha)) or (ActualDatSha <> ExpectedDatSha) then Exit;
  if not ParseAndVerifyDatLog(DatPath, VRaw, VStream, VNum, VCode, VLegacy, VCands) then Exit;
  Result := True;
end;

function VerifyAndCopyRecoveryFile(const SrcPath, DstPath, ExpectedSha: String; CheckDat: Boolean): Boolean;
var
  ActualSha: String;
  VRaw, VStream: AnsiString;
  VNum, VCode: Integer;
  VLegacy: Boolean;
  VCands: TArrayOfString;
begin
  Result := False;
  if (SrcPath = '') or (DstPath = '') or (not FileExists(SrcPath)) then Exit;
  if not CopyFile(SrcPath, DstPath, False) then Exit;
  if (not TrySafeSha256(DstPath, ActualSha)) or (ActualSha <> ExpectedSha) then Exit;
  if CheckDat then
    if not ParseAndVerifyDatLog(DstPath, VRaw, VStream, VNum, VCode, VLegacy, VCands) then Exit;
  Result := True;
end;

procedure CleanupFailedPreserveDir(const CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath: String);
begin
  if (DstExe <> '') and FileExists(DstExe) then DeleteFile(DstExe);
  if (DstDat <> '') and FileExists(DstDat) then DeleteFile(DstDat);
  if (DstMsg <> '') and FileExists(DstMsg) then DeleteFile(DstMsg);
  if (DstManifest <> '') and FileExists(DstManifest) then DeleteFile(DstManifest);
  if (InfoPath <> '') and FileExists(InfoPath) then DeleteFile(InfoPath);
  if (CandDir <> '') and DirExists(CandDir) then RemoveDir(CandDir);
end;

function PreserveIncompleteRollbackMaterials(const FailedList: String): String;
var
  BaseDir, CandDir, InfoPath, RootName: String;
  DstExe, DstDat, DstMsg, DstManifest: String;
  Suffix, I, BaseIdx: Integer;
  Lines: TArrayOfString;
begin
  Result := '';
  BaseDir := AddBackslash(GetTempDir()) + 'Qisland-rollback-bak-' + GetDateTimeString('yyyymmddhhnnss', '-', '-');
  CandDir := BaseDir;
  Suffix := 1;
  while DirExists(CandDir) and (Suffix <= 99) do
  begin
    CandDir := BaseDir + '-' + IntToStr(Suffix);
    Suffix := Suffix + 1;
  end;
  if DirExists(CandDir) or (not ForceDirectories(CandDir)) then Exit;

  DstExe := '';
  DstDat := '';
  DstMsg := '';
  DstManifest := '';
  InfoPath := AddBackslash(CandDir) + 'recovery-info.txt';

  if PreRollbackHadExe then
  begin
    DstExe := AddBackslash(CandDir) + ExtractFileName(PreRollbackBakExe);
    if not VerifyAndCopyRecoveryFile(PreRollbackBakExe, DstExe, PreRollbackExeSha256, False) then
    begin
      CleanupFailedPreserveDir(CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath);
      Exit;
    end;
  end;

  if PreRollbackHadDat then
  begin
    DstDat := AddBackslash(CandDir) + ExtractFileName(PreRollbackBakDat);
    if not VerifyAndCopyRecoveryFile(PreRollbackBakDat, DstDat, PreRollbackDatSha256, True) then
    begin
      CleanupFailedPreserveDir(CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath);
      Exit;
    end;
  end;

  if PreRollbackHadMsg then
  begin
    DstMsg := AddBackslash(CandDir) + ExtractFileName(PreRollbackBakMsg);
    if not VerifyAndCopyRecoveryFile(PreRollbackBakMsg, DstMsg, PreRollbackMsgSha256, False) then
    begin
      CleanupFailedPreserveDir(CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath);
      Exit;
    end;
  end;

  if PreRollbackHadManifest then
  begin
    DstManifest := AddBackslash(CandDir) + ExtractFileName(PreRollbackBakManifest);
    if not VerifyAndCopyRecoveryFile(PreRollbackBakManifest, DstManifest, PreRollbackManifestSha256, False) then
    begin
      CleanupFailedPreserveDir(CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath);
      Exit;
    end;
  end;

  if PreRollbackRoot = HKLM then RootName := 'HKLM' else RootName := 'HKCU';
  BaseIdx := 8;
  SetArrayLength(Lines, BaseIdx + GetArrayLength(PreRollbackRegItems));
  Lines[0] := 'AppDir=' + EscapeLineField(PreRollbackAppDir);
  Lines[1] := 'RegRoot=' + RootName;
  Lines[2] := 'RegSubkey=' + UninstallRegSubkey;
  if PreRollbackHadExe then Lines[3] := 'HadExe=1' else Lines[3] := 'HadExe=0';
  if PreRollbackHadDat then Lines[4] := 'HadDat=1' else Lines[4] := 'HadDat=0';
  if PreRollbackHadMsg then Lines[5] := 'HadMsg=1' else Lines[5] := 'HadMsg=0';
  if PreRollbackHadManifest then Lines[6] := 'HadManifest=1' else Lines[6] := 'HadManifest=0';
  Lines[7] := 'FailedItems=' + EscapeLineField(FailedList);
  for I := 0 to GetArrayLength(PreRollbackRegItems) - 1 do
  begin
    if PreRollbackRegItems[I].IsDWord then
      Lines[BaseIdx + I] := 'DWORD|' + EscapeLineField(PreRollbackRegItems[I].Name) + '=' + IntToStr(PreRollbackRegItems[I].DWordVal)
    else
      Lines[BaseIdx + I] := 'SZ|' + EscapeLineField(PreRollbackRegItems[I].Name) + '=' + EscapeLineField(PreRollbackRegItems[I].StrVal);
  end;
  if not SaveAndVerifyUtf8Lines(InfoPath, Lines) then
  begin
    CleanupFailedPreserveDir(CandDir, DstExe, DstDat, DstMsg, DstManifest, InfoPath);
    Exit;
  end;
  Result := CandDir;
end;

procedure WriteSetupResultHint(const TextLine: String);
var
  ResultPath, ResultDir, AttemptId, AppNorm: String;
  Lines: TArrayOfString;
begin
  ResultPath := Trim(ExpandConstant('{param:QISLAND_SETUP_RESULT|}'));
  if ResultPath = '' then Exit;
  ResultDir := ExtractFileDir(ResultPath);
  if ResultDir <> '' then ForceDirectories(ResultDir);
  AttemptId := Trim(ExpandConstant('{param:QISLAND_ATTEMPT|}'));
  if AttemptId <> '' then
  begin
    AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
    if AppNorm = '' then AppNorm := NormalizeFullPath(ExpandConstant('{param:DIR|}'));
    SetArrayLength(Lines, 5);
    Lines[0] := 'Format=qisland-setup-result/2';
    Lines[1] := 'AttemptId=' + AttemptId;
    Lines[2] := 'AppDir=' + AppNorm;
    Lines[3] := 'Version=' + '{#AppVersion}';
    Lines[4] := 'Outcome=' + TextLine;
    if not SaveUtf8LinesAtomic(ResultDir, ResultPath, Lines) then
      SaveStringsToUTF8File(ResultPath, Lines, False);
  end
  else
  begin
    SaveStringToFile(ResultPath, TextLine, False);
  end;
end;

procedure RelaunchOnSetupFailure();
var
  AppExePath: String;
  DummyCode: Integer;
begin
  if (ExpandConstant('{param:QISLAND_RELAUNCH|0}') = '1') or AppClosedBySetup then
  begin
    if Trim(ExpandConstant('{param:QISLAND_SETUP_RESULT|}')) <> '' then
    begin
      AppExePath := ExpandConstant('{app}\{#AppExe}');
      if FileExists(AppExePath) and (not IsAppRunning()) then
        Exec(AppExePath, '--setup-failed', '', SW_SHOWNORMAL, ewNoWait, DummyCode);
    end;
  end;
end;

procedure DeinitializeSetup();
var
  I, VNum, VCode: Integer;
  Item: TRegBackupItem;
  ManifestPath, ExpectedUninsStr, ExpectedQuietStr, ReadS, ReadUnins, ReadQuiet, FailedItems, PreserveDir, CurSha, AppExePath, NowAppSha: String;
  ReadD: Cardinal;
  ExeOk, DatOk, RegItemOk, HadQuietBackup, UninsEntryOk, QuietEntryOk, AllRecoveredOk, VLegacy, CleanupOrphanOk, AppIntact: Boolean;
  VRaw, VStream: AnsiString;
  VCands: TArrayOfString;
begin
  if SetupSucceededAll and (not InstallStageAborted) then
  begin
    WriteSetupResultHint('ok');
    CleanupPersistentRecoveryDir(PreRollbackRecoveryDir);
    Exit;
  end;

  if not EnteredInstallStep then
  begin
    if PreRollbackValid and (PreRollbackPhase = 'snapshot') then
      CleanupPersistentRecoveryDir(PreRollbackRecoveryDir);
    if PreInstallFailureDetail <> '' then
    begin
      WriteSetupResultHint('failed|' + PreInstallFailureDetail);
      RelaunchOnSetupFailure();
    end;
    Exit;
  end;

  if (not PreInstallOwnedUninstaller) or (not PreRollbackValid) then
  begin
    if PreInstallFailureDetail <> '' then
      WriteSetupResultHint('failed|' + PreInstallFailureDetail)
    else
      WriteSetupResultHint('failed|install_did_not_complete');
    RelaunchOnSetupFailure();
    Exit;
  end;

  AllRecoveredOk := True;
  FailedItems := '';

  if PreRollbackHadExe then
  begin
    if (PreRollbackExe = '') or (PreRollbackBakExe = '') or (not FileExists(PreRollbackBakExe)) then
      ExeOk := False
    else
    begin
      if not (TrySafeSha256(PreRollbackExe, CurSha) and (CurSha = PreRollbackExeSha256)) then
        CopyFile(PreRollbackBakExe, PreRollbackExe, False);
      ExeOk := TrySafeSha256(PreRollbackExe, CurSha) and (CurSha = PreRollbackExeSha256);
    end;
    if not ExeOk then
    begin
      AllRecoveredOk := False;
      AppendRollbackFailure(FailedItems, 'file:' + PreRollbackExe);
    end;
  end
  else
  begin
    ExeOk := True;
    if (PreRollbackExe <> '') and FileExists(PreRollbackExe) and (not IsExeReferencedByAnyEntrypoint(PreRollbackExe)) then
      DeleteFile(PreRollbackExe);
  end;

  if PreRollbackHadDat then
  begin
    if (PreRollbackDat = '') or (PreRollbackBakDat = '') or (not FileExists(PreRollbackBakDat)) then
      DatOk := False
    else
    begin
      if not (TrySafeSha256(PreRollbackDat, CurSha) and (CurSha = PreRollbackDatSha256)) then
        CopyFile(PreRollbackBakDat, PreRollbackDat, False);
      DatOk := TrySafeSha256(PreRollbackDat, CurSha)
        and (CurSha = PreRollbackDatSha256)
        and ParseAndVerifyDatLog(PreRollbackDat, VRaw, VStream, VNum, VCode, VLegacy, VCands);
    end;
    if not DatOk then
    begin
      AllRecoveredOk := False;
      AppendRollbackFailure(FailedItems, 'file:' + PreRollbackDat);
    end;
  end
  else
  begin
    DatOk := True;
    if (PreRollbackDat <> '') and FileExists(PreRollbackDat) and (not IsExeReferencedByAnyEntrypoint(PreRollbackExe)) then
      DeleteFile(PreRollbackDat);
  end;

  if PreRollbackHadMsg then
  begin
    if (PreRollbackMsg <> '') and (PreRollbackBakMsg <> '') and FileExists(PreRollbackBakMsg) then
    begin
      if not (TrySafeSha256(PreRollbackMsg, CurSha) and (CurSha = PreRollbackMsgSha256)) then
        CopyFile(PreRollbackBakMsg, PreRollbackMsg, False);
    end;
    if not (TrySafeSha256(PreRollbackMsg, CurSha) and (CurSha = PreRollbackMsgSha256)) then
    begin
      AllRecoveredOk := False;
      AppendRollbackFailure(FailedItems, 'file:' + PreRollbackMsg);
    end;
  end
  else if (PreRollbackMsg <> '') and FileExists(PreRollbackMsg) and (not IsExeReferencedByAnyEntrypoint(PreRollbackExe)) then
    DeleteFile(PreRollbackMsg);

  ManifestPath := AddBackslash(PreRollbackAppDir) + InstallManifestName;
  if PreRollbackHadManifest then
  begin
    if (PreRollbackBakManifest <> '') and FileExists(PreRollbackBakManifest) then
    begin
      if not (TrySafeSha256(ManifestPath, CurSha) and (CurSha = PreRollbackManifestSha256)) then
        CopyFile(PreRollbackBakManifest, ManifestPath, False);
    end;
    if not (TrySafeSha256(ManifestPath, CurSha) and (CurSha = PreRollbackManifestSha256)) then
    begin
      AllRecoveredOk := False;
      AppendRollbackFailure(FailedItems, 'file:' + ManifestPath);
    end;
  end
  else if FileExists(ManifestPath) then
  begin
    if not DeleteFile(ManifestPath) then
    begin
      AllRecoveredOk := False;
      AppendRollbackFailure(FailedItems, 'delete:' + ManifestPath);
    end;
  end;

  ExpectedUninsStr := '';
  ExpectedQuietStr := '';
  HadQuietBackup := False;
  for I := 0 to GetArrayLength(PreRollbackRegItems) - 1 do
  begin
    Item := PreRollbackRegItems[I];
    if (not Item.IsDWord) and (CompareText(Item.Name, 'UninstallString') = 0) then
      ExpectedUninsStr := Item.StrVal
    else if (not Item.IsDWord) and (CompareText(Item.Name, 'QuietUninstallString') = 0) then
    begin
      HadQuietBackup := True;
      ExpectedQuietStr := Item.StrVal;
    end;
  end;

  if ExeOk and DatOk then
  begin
    for I := 0 to GetArrayLength(PreRollbackRegItems) - 1 do
    begin
      Item := PreRollbackRegItems[I];
      RegItemOk := False;
      if Item.IsDWord then
      begin
        if RegWriteDWordValue(PreRollbackRoot, UninstallRegSubkey, Item.Name, Item.DWordVal)
          and RegQueryDWordValue(PreRollbackRoot, UninstallRegSubkey, Item.Name, ReadD)
          and (ReadD = Item.DWordVal) then
          RegItemOk := True;
      end
      else
      begin
        if RegWriteStringValue(PreRollbackRoot, UninstallRegSubkey, Item.Name, Item.StrVal)
          and RegQueryStringValue(PreRollbackRoot, UninstallRegSubkey, Item.Name, ReadS)
          and (ReadS = Item.StrVal) then
          RegItemOk := True;
      end;
      if not RegItemOk then
      begin
        AllRecoveredOk := False;
        AppendRollbackFailure(FailedItems, 'reg:' + Item.Name);
      end;
    end;
    if not HadQuietBackup then
      RegDeleteValue(PreRollbackRoot, UninstallRegSubkey, 'QuietUninstallString');
    if not PreRollbackHadCleanOne then
    begin
      ClearUninstallerRecordInRoot(PreRollbackRoot);
      if RegValueExists(PreRollbackRoot, UninstallRegSubkey, 'QislandUninstallerClean')
        or RegValueExists(PreRollbackRoot, UninstallRegSubkey, 'QislandUninstallerVersion')
        or RegValueExists(PreRollbackRoot, UninstallRegSubkey, 'QislandUninstallerDir') then
      begin
        AllRecoveredOk := False;
        AppendRollbackFailure(FailedItems, 'reg_clear:QislandUninstallerClean');
      end;
    end;
  end
  else
  begin
    AllRecoveredOk := False;
    AppendRollbackFailure(FailedItems, 'reg:skipped_invalid_uninstaller_pair');
  end;

  if ExpectedUninsStr <> '' then
  begin
    UninsEntryOk := RegQueryStringValue(PreRollbackRoot, UninstallRegSubkey, 'UninstallString', ReadUnins)
      and (ReadUnins = ExpectedUninsStr);
    if UninsEntryOk and PreRollbackHadExe and PreRollbackHadDat then
      UninsEntryOk := IsSameExePath(ExtractExeFromCommand(ReadUnins), PreRollbackExe)
        and VerifyRestoredUninstallerPair(ExtractExeFromCommand(ReadUnins), PreRollbackExeSha256, PreRollbackDatSha256);
  end
  else
    UninsEntryOk := not RegQueryStringValue(PreRollbackRoot, UninstallRegSubkey, 'UninstallString', ReadUnins);
  if not UninsEntryOk then
  begin
    AllRecoveredOk := False;
    AppendRollbackFailure(FailedItems, 'entrypoint:UninstallString');
  end;

  if HadQuietBackup then
  begin
    QuietEntryOk := RegQueryStringValue(PreRollbackRoot, UninstallRegSubkey, 'QuietUninstallString', ReadQuiet)
      and (ReadQuiet = ExpectedQuietStr);
    if QuietEntryOk and PreRollbackHadExe and PreRollbackHadDat then
      QuietEntryOk := IsSameExePath(ExtractExeFromCommand(ReadQuiet), PreRollbackExe)
        and VerifyRestoredUninstallerPair(ExtractExeFromCommand(ReadQuiet), PreRollbackExeSha256, PreRollbackDatSha256);
  end
  else
    QuietEntryOk := (not RegQueryStringValue(PreRollbackRoot, UninstallRegSubkey, 'QuietUninstallString', ReadQuiet))
      or (PreRollbackHadExe and PreRollbackHadDat
          and IsSameExePath(ExtractExeFromCommand(ReadQuiet), PreRollbackExe)
          and VerifyRestoredUninstallerPair(ExtractExeFromCommand(ReadQuiet), PreRollbackExeSha256, PreRollbackDatSha256));
  if not QuietEntryOk then
  begin
    AllRecoveredOk := False;
    AppendRollbackFailure(FailedItems, 'entrypoint:QuietUninstallString');
  end;

  { Remove any extra uninsNNN.* created during failed install ONLY after confirming active entrypoints no longer reference them }
  if UninsEntryOk and QuietEntryOk and PreRollbackHadExe and PreRollbackHadDat then
  begin
    CleanupOrphanOk := CleanupOrphanedOwnedUninstallers(PreRollbackAppDir, PreRollbackExe, PreRollbackDat, '');
    if not CleanupOrphanOk then
      Log('DeinitializeSetup: leftover non-active uninstaller cleanup incomplete');
  end;

  if AllRecoveredOk then
  begin
    Log('Pre-install rollback verification succeeded: restored files, registry entries, and uninstall entrypoints.');
    CleanupPersistentRecoveryDir(PreRollbackRecoveryDir);
    AppExePath := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
    AppIntact := not FilesInstalledAny;
    if AppIntact then
    begin
      if PreInstallAppExeExisted then
        AppIntact := (PreInstallAppExeSha256 <> '') and TrySafeSha256(AppExePath, NowAppSha) and (NowAppSha = PreInstallAppExeSha256)
      else
        AppIntact := not FileExists(AppExePath);
    end;
    if AppIntact then
      WriteSetupResultHint('rolled-back')
    else
      WriteSetupResultHint('rolled-back-uninstaller-only');
  end
  else
  begin
    WritePersistentRecoveryJournal(PreRollbackRecoveryDir, 'rolledback-incomplete', FailedItems);
    PreserveDir := PreserveIncompleteRollbackMaterials(FailedItems);
    if PreserveDir <> '' then
    begin
      Log('Rollback recovery INCOMPLETE. Failed: ' + FailedItems + '; Verified recovery materials preserved at: ' + PreserveDir);
      WriteSetupResultHint('rollback-incomplete|' + FailedItems + '|' + PreserveDir);
      SuppressibleMsgBox(FmtMessage(CustomMessage('RollbackVerifyFailed'), [FailedItems, PreserveDir]), mbCriticalError, MB_OK, IDOK);
    end
    else
    begin
      Log('Rollback recovery INCOMPLETE AND recovery export failed. Failed: ' + FailedItems + '; Persisted journal: ' + PreRollbackRecoveryDir);
      WriteSetupResultHint('rollback-incomplete|' + FailedItems);
      SuppressibleMsgBox(FmtMessage(CustomMessage('RollbackPreserveFailed'), [FailedItems, 'recovery export/verify failed']), mbCriticalError, MB_OK, IDOK);
    end;
  end;

  RelaunchOnSetupFailure();
end;

function GetCustomSetupExitCode(): Integer;
begin
  if EnteredInstallStep and ((not SetupSucceededAll) or InstallStageAborted) then
    Result := 17
  else
    Result := 0;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  RecWriteOk, AutostartOk: Boolean;
begin
  if CurStep = ssInstall then
  begin
    EnteredInstallStep := True;
    SetupSucceededAll := False;
    if PreInstallOwnedUninstaller and PreRollbackValid then
    begin
      if not WritePersistentRecoveryJournal(PreRollbackRecoveryDir, 'installing', '') then
      begin
        InstallStageAborted := True;
        PreInstallFailureDetail := 'cannot_persist_installing_state';
        Log('CurStepChanged(ssInstall): failed to persist installing recovery journal; aborting before file copy');
        Exit;
      end;
    end;
    if not PreInstallEvaluated then
    begin
      PreInstallWasExisting := IsExistingInstallation();
      PreInstallEvaluated := True;
    end;
    MigrateLegacyUninstallLog();
  end;
  if CurStep = ssPostInstall then
  begin
    if InstallStageAborted then
    begin
      SetupSucceededAll := False;
      Exit;
    end;
    if PreInstallOwnedUninstaller and PreRollbackValid then
    begin
      if not WritePersistentRecoveryJournal(PreRollbackRecoveryDir, 'postinstall', '') then
      begin
        SetupSucceededAll := False;
        PreInstallFailureDetail := 'cannot_persist_postinstall_state';
        Log('CurStepChanged(ssPostInstall): failed to persist postinstall recovery journal; rolling back with non-zero exit');
        Exit;
      end;
    end;
    RecWriteOk := WriteUninstallerRecord();
    if RecWriteOk then
    begin
      AutostartOk := ApplyAutostartChoice();
      if AutostartOk then
      begin
        SetupSucceededAll := True;
        WriteSetupResultHint('ok');
        CleanupPersistentRecoveryDir(PreRollbackRecoveryDir);
      end
      else
      begin
        SetupSucceededAll := False;
        PreInstallFailureDetail := 'cannot_persist_autostart_state';
        Log('ApplyAutostartChoice failed in ssPostInstall; keeping SetupSucceededAll=False for rollback and non-zero exit code');
      end;
    end
    else
    begin
      SetupSucceededAll := False;
      PreInstallFailureDetail := 'cannot_write_uninstaller_record';
      Log('WriteUninstallerRecord failed in ssPostInstall; keeping SetupSucceededAll=False for rollback and non-zero exit code');
    end;
  end;
end;

procedure PruneEmptyParentDirs(const FilePath, AppDir: String);
var
  Dir, AppNorm: String;
begin
  AppNorm := NormalizeFullPath(AppDir);
  Dir := NormalizeFullPath(ExtractFileDir(FilePath));
  while (Length(Dir) > Length(AppNorm)) and (CompareText(Copy(Dir, 1, Length(AddBackslash(AppNorm))), AddBackslash(AppNorm)) = 0) do
  begin
    if IsReparsePointPath(Dir) then Break;
    if not RemoveDir(Dir) then Break;
    Dir := NormalizeFullPath(ExtractFileDir(Dir));
  end;
end;

procedure CleanManifestedUpdateFiles();
var
  I, RemCount: Integer;
  ManifestPath, ActualHash, EntryPath, BaseName: String;
  RemainingEntries: TManifestEntryList;
begin
  if not UninstallManifestValid then Exit;
  SetArrayLength(RemainingEntries, 0);
  RemCount := 0;
  for I := 0 to GetArrayLength(UninstallManifestEntries) - 1 do
  begin
    EntryPath := UninstallManifestEntries[I].FullPath;
    if not FileExists(EntryPath) then Continue;
    BaseName := Lowercase(ExtractFileName(EntryPath));
    if IsUninstallerSidecarFile(BaseName) or (BaseName = InstallManifestName) then Continue;
    if HasReparsePointInSubpath(UninstallAppDir, EntryPath) then
    begin
      Log('CleanManifestedUpdateFiles: skipped reparse-point path: ' + EntryPath);
      Continue;
    end;
    if not TrySafeSha256(EntryPath, ActualHash) then
    begin
      Log('CleanManifestedUpdateFiles: cannot read/hash file (kept ownership record): ' + EntryPath);
      SetArrayLength(RemainingEntries, RemCount + 1);
      RemainingEntries[RemCount] := UninstallManifestEntries[I];
      RemCount := RemCount + 1;
      Continue;
    end;
    if not VerifyFinalPathInsideAppDir(UninstallAppDir, EntryPath) then
    begin
      Log('CleanManifestedUpdateFiles: skipped unverified real path: ' + EntryPath);
      Continue;
    end;
    if ActualHash = UninstallManifestEntries[I].Sha256 then
    begin
      if DeleteFile(EntryPath) then
        PruneEmptyParentDirs(EntryPath, UninstallAppDir)
      else
      begin
        Log('CleanManifestedUpdateFiles: DeleteFile failed (kept ownership record): ' + EntryPath);
        SetArrayLength(RemainingEntries, RemCount + 1);
        RemainingEntries[RemCount] := UninstallManifestEntries[I];
        RemCount := RemCount + 1;
      end;
    end
    else
    begin
      Log('CleanManifestedUpdateFiles: SHA-256 mismatch (preserved modified file): ' + EntryPath);
    end;
  end;

  ManifestPath := AddBackslash(UninstallAppDir) + InstallManifestName;
  if RemCount = 0 then
  begin
    if FileExists(ManifestPath) then DeleteFile(ManifestPath);
    RemoveDir(UninstallAppDir);
  end
  else
  begin
    if not WriteManifestEntriesAtomic(UninstallAppDir, RemainingEntries, '5.2.1-pending-cleanup') then
      Log('CleanManifestedUpdateFiles: failed to rewrite manifest; preserved original manifest at ' + ManifestPath);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    AutostartStateRemoveOurExe();
    RemoveRunValueIfOurs();
    RemoveLogonTaskIfOurs();
    LoadUninstallManifest();
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    { 用户数据默认保留；静默卸载从不删 }
    if DirExists(DataDir()) and (not UninstallSilent()) then
      if MsgBox(FmtMessage(CustomMessage('AskDeleteData'), [DataDir()]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir(), True, True, True);
    { 仅清理安装器已登记文件 + 清单（qisland-files.json）按 SHA-256 证实归属的更新文件；未知文件、用户数据与混用目录一律保留 }
    CleanManifestedUpdateFiles();
  end;
end;
