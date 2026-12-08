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
#ifdef HaveChinese
chinesesimplified.GroupExtras=附加选项：
chinesesimplified.TaskDesktop=创建桌面快捷方式(&D)
chinesesimplified.TaskAutostart=登录 Windows 时自动启动 Qisland
chinesesimplified.LaunchNow=立即启动 Qisland
chinesesimplified.AppRunning=Qisland 正在运行，需要先关闭它才能继续安装。%n%n点「确定」自动关闭（你的数据不会受影响）。
chinesesimplified.AppRunningUninstall=Qisland 正在运行。点「确定」关闭它并继续卸载。
chinesesimplified.AskDeleteData=要一并删除 Qisland 的设置和数据吗？%n%n%1%n%n选「否」会保留它们（以后重装还能接着用，推荐）。
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:GroupExtras}"; Flags: unchecked
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:GroupExtras}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; 和程序自己的约定一致：HKCU\...\Run 里的 Qisland = "<程序>" --autostart；静默覆盖升级保留现行自启状态，主动勾选安装时才按归属写入
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Qisland"; ValueData: """{app}\{#AppExe}"" --autostart"; Tasks: autostart; Check: ShouldWriteRunAutostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExe}"; Flags: nowait postinstall skipifnotsilent; Check: ShouldRelaunchAfterSilentUpdate

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  UninstallRegSubkey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + '{#AppIdGuid}' + '}_is1';
  TH32CS_SNAPPROCESS = $00000002;
  PROCESS_QUERY_LIMITED_INFORMATION = $1000;
  INVALID_HANDLE_VALUE_U32 = $FFFFFFFF;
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

var
  UninstallManifestValid: Boolean;
  UninstallManifestEntries: array of TManifestEntry;
  UninstallAppDir: String;
  PreInstallWasExisting: Boolean;
  PreInstallEvaluated: Boolean;
  LegacyLogResetOk: Boolean;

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

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if IsAppRunning() then
  begin
    if not WizardSilent() then
      if MsgBox(CustomMessage('AppRunning'), mbConfirmation, MB_OKCANCEL) <> IDOK then
      begin
        Result := CustomMessage('AppRunning');
        Exit;
      end;
    CloseRunningApp();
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

function ShouldRelaunchAfterSilentUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:QISLAND_RELAUNCH|0}') = '1';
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

procedure AutostartStateSetOurExe(Enable: Boolean);
var
  StatePath, Exe, Content, Prefix, LineExe: String;
  Lines, OutLines: TArrayOfString;
  I, OutCount: Integer;
  Already, LineOn, LineValid: Boolean;
begin
  StatePath := DataDir() + '\' + AutostartStateName;
  Exe := NormalizeFullPath(ExpandConstant('{app}\{#AppExe}'));
  if Exe = '' then Exit;
  if Enable then Prefix := 'on|' else Prefix := 'off|';
  ForceDirectories(DataDir());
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
  SaveStringsToUTF8File(StatePath, OutLines, False);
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

function IsExistingInstallation(): Boolean;
var
  Loc, UninsStr, UninsDir, OurExe: String;
begin
  if PreInstallEvaluated then
  begin
    Result := PreInstallWasExisting;
    Exit;
  end;
  Result := False;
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
  Result := FileExists(OurExe) and FileExists(ExpandConstant('{app}\unins000.exe'));
end;

function PreserveExistingAutostart(): Boolean;
begin
  Result := (ExpandConstant('{param:QISLAND_KEEP_AUTOSTART|0}') = '1')
    or (WizardSilent() and IsExistingInstallation() and (not HasExplicitTasksParam()) and HasKnownAutostartStateForOurExe());
end;

function ShouldWriteRunAutostart(): Boolean;
begin
  if PreserveExistingAutostart() then
  begin
    Result := False;
    Exit;
  end;
  Result := CanClaimRunAutostart();
end;

{ 仅在主动勾选任务（或非静默覆盖）时写入自启选择；静默覆盖升级保留用户当前真实自启设置，并写入新版 autostart.state 绝不写旧版 autostart.off }
procedure ApplyAutostartChoice();
begin
  if PreserveExistingAutostart() then Exit;
  if WizardIsTaskSelected('autostart') then
  begin
    AutostartStateSetOurExe(True);
  end
  else
  begin
    AutostartStateSetOurExe(False);
    RemoveRunValueIfOurs();
    RemoveLogonTaskIfOurs();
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

procedure LoadUninstallManifest();
var
  ManifestPath, AppRootPrefix, JsonText, Key, Val, FormatVal: String;
  RawBytes: AnsiString;
  P, N, Count, WideLen: Integer;
  FileSize: Int64;
  Entry: TManifestEntry;
  HaveFiles: Boolean;
begin
  UninstallManifestValid := False;
  SetArrayLength(UninstallManifestEntries, 0);
  UninstallAppDir := NormalizeFullPath(ExpandConstant('{app}'));
  if UninstallAppDir = '' then Exit;
  ManifestPath := AddBackslash(UninstallAppDir) + InstallManifestName;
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

  AppRootPrefix := AddBackslash(UninstallAppDir);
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
    if not ParseJsonString(JsonText, P, Key) then Exit;
    SkipJsonWs(JsonText, P);
    if (P > N) or (JsonText[P] <> ':') then Exit;
    P := P + 1;
    if Key = 'format' then
    begin
      if not ParseJsonString(JsonText, P, Val) then Exit;
      FormatVal := Val;
    end
    else if Key = 'files' then
    begin
      SkipJsonWs(JsonText, P);
      if (P > N) or (JsonText[P] <> '[') then Exit;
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
            SetArrayLength(UninstallManifestEntries, 0);
            Exit;
          end;
          if CompareText(ExtractFileName(Entry.FullPath), InstallManifestName) <> 0 then
          begin
            SetArrayLength(UninstallManifestEntries, Count + 1);
            UninstallManifestEntries[Count] := Entry;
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
          SetArrayLength(UninstallManifestEntries, 0);
          Exit;
        end;
      end;
    end
    else
    begin
      if not SkipJsonValue(JsonText, P) then
      begin
        SetArrayLength(UninstallManifestEntries, 0);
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
    SetArrayLength(UninstallManifestEntries, 0);
    Exit;
  end;

  if (FormatVal = 'qisland-files/1') and HaveFiles then
    UninstallManifestValid := True
  else
    SetArrayLength(UninstallManifestEntries, 0);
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

function ReadUtf16Code(const Raw: AnsiString; BytePos: Integer): Integer;
begin
  Result := Ord(Raw[BytePos]) + (Ord(Raw[BytePos + 1]) shl 8);
end;

procedure MigrateLegacyFilesFromUninstallLog(const DatPath, AppNorm: String);
var
  RawBytes: AnsiString;
  AppRootPrefix, PrefixUpper, PrefixLower, Rel, ResolvedFull, Sha: String;
  RawLen, PrefixLen, BytePos, K, Code0, Code1, Code2, ChCode, MatchLen, AddedCount, I: Integer;
  Matched: Boolean;
  JsonLines: TArrayOfString;
  BaseName, RelOut: String;
begin
  if not FileExists(DatPath) then Exit;
  if not LoadStringFromFile(DatPath, RawBytes) then Exit;
  RawLen := Length(RawBytes);
  AppRootPrefix := AddBackslash(AppNorm);
  PrefixLen := Length(AppRootPrefix);
  if (PrefixLen < 4) or (RawLen < PrefixLen * 2 + 4) then Exit;

  PrefixUpper := Uppercase(AppRootPrefix);
  PrefixLower := Lowercase(AppRootPrefix);
  LoadUninstallManifest();
  AddedCount := 0;

  for BytePos := 1 to RawLen - (PrefixLen * 2) do
  begin
    Code0 := ReadUtf16Code(RawBytes, BytePos);
    if (Code0 <> Ord(PrefixUpper[1])) and (Code0 <> Ord(PrefixLower[1])) then Continue;
    Code1 := ReadUtf16Code(RawBytes, BytePos + 2);
    if Code1 <> Ord(PrefixUpper[2]) then Continue;
    Code2 := ReadUtf16Code(RawBytes, BytePos + 4);
    if Code2 <> Ord(PrefixUpper[3]) then Continue;

    Matched := True;
    for K := 4 to PrefixLen do
    begin
      ChCode := ReadUtf16Code(RawBytes, BytePos + (K - 1) * 2);
      if (ChCode <> Ord(PrefixUpper[K])) and (ChCode <> Ord(PrefixLower[K])) then
      begin
        Matched := False;
        Break;
      end;
    end;
    if not Matched then Continue;

    Rel := '';
    K := BytePos + PrefixLen * 2;
    while K + 1 <= RawLen do
    begin
      ChCode := ReadUtf16Code(RawBytes, K);
      if IsUninsDatStopChar(ChCode) then Break;
      Rel := Rel + Chr(ChCode);
      K := K + 2;
    end;
    Rel := Trim(Rel);
    if Rel = '' then Continue;
    BaseName := Lowercase(ExtractFileName(Rel));
    if (BaseName = 'unins000.exe') or (BaseName = 'unins000.dat') or (BaseName = 'unins000.msg') or (BaseName = InstallManifestName) then Continue;

    if IsSafeManifestRelPath(Rel, AppRootPrefix, ResolvedFull) and FileExists(ResolvedFull) then
    begin
      if not ContainsManifestEntry(ResolvedFull) then
      begin
        Sha := Lowercase(GetSHA256OfFile(ResolvedFull));
        if IsValidSha256Hex(Sha) then
        begin
          AppendManifestEntry(ResolvedFull, Sha);
          AddedCount := AddedCount + 1;
        end;
      end;
    end;
  end;

  if AddedCount > 0 then
  begin
    MatchLen := GetArrayLength(UninstallManifestEntries);
    SetArrayLength(JsonLines, MatchLen + 6);
    JsonLines[0] := '{';
    JsonLines[1] := '  "format": "qisland-files/1",';
    JsonLines[2] := '  "version": "5.2.0-migrated",';
    JsonLines[3] := '  "files": [';
    for I := 0 to MatchLen - 1 do
    begin
      RelOut := Copy(UninstallManifestEntries[I].FullPath, Length(AppRootPrefix) + 1, Length(UninstallManifestEntries[I].FullPath) - Length(AppRootPrefix));
      if I < MatchLen - 1 then
        JsonLines[4 + I] := '    {"path": "' + JsonEscapeStr(RelOut) + '", "sha256": "' + UninstallManifestEntries[I].Sha256 + '"},'
      else
        JsonLines[4 + I] := '    {"path": "' + JsonEscapeStr(RelOut) + '", "sha256": "' + UninstallManifestEntries[I].Sha256 + '"}';
    end;
    JsonLines[4 + MatchLen] := '  ]';
    JsonLines[5 + MatchLen] := '}';
    SaveStringsToUTF8File(AppRootPrefix + InstallManifestName, JsonLines, False);
  end;
  SetArrayLength(UninstallManifestEntries, 0);
  UninstallManifestValid := False;
end;

function IsCurrentCleanUninstallerRecorded(const AppNorm: String): Boolean;
var
  VClean, VDir, VVer: String;
begin
  Result := RegQueryStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerClean', VClean)
    and (Trim(VClean) = '1')
    and RegQueryStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerDir', VDir)
    and IsSameExePath(AddBackslash(VDir) + '{#AppExe}', AddBackslash(AppNorm) + '{#AppExe}')
    and RegQueryStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerVersion', VVer)
    and (Trim(VVer) <> '')
    and (Trim(VVer) <> '5.2.0');
end;

{ 消除旧版 Setup（v5.2.0）在 unins000.dat 遗留的 Run\Qisland uninsdeletevalue：迁移已登记应用文件至 qisland-files.json 后重置卸载器日志 }
procedure MigrateLegacyUninstallLog();
var
  AppNorm, DatPath, ExePath, MsgPath: String;
begin
  LegacyLogResetOk := True;
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  if AppNorm = '' then Exit;
  DatPath := AddBackslash(AppNorm) + 'unins000.dat';
  ExePath := AddBackslash(AppNorm) + 'unins000.exe';
  MsgPath := AddBackslash(AppNorm) + 'unins000.msg';
  if not FileExists(DatPath) then Exit;
  if IsCurrentCleanUninstallerRecorded(AppNorm) then Exit;

  MigrateLegacyFilesFromUninstallLog(DatPath, AppNorm);
  DeleteFile(DatPath);
  if FileExists(ExePath) then DeleteFile(ExePath);
  if FileExists(MsgPath) then DeleteFile(MsgPath);
  LegacyLogResetOk := (not FileExists(DatPath)) and (not FileExists(ExePath));
end;

procedure WriteUninstallerRecord();
var
  AppNorm, UninsStr, ExeFromReg, ExpectedUnins, DatPath: String;
begin
  AppNorm := NormalizeFullPath(ExpandConstant('{app}'));
  if AppNorm = '' then Exit;
  ExpectedUnins := AddBackslash(AppNorm) + 'unins000.exe';
  DatPath := AddBackslash(AppNorm) + 'unins000.dat';
  ExeFromReg := '';
  if RegQueryStringValue(HKCU, UninstallRegSubkey, 'UninstallString', UninsStr) then
    ExeFromReg := ExtractExeFromCommand(UninsStr);

  if LegacyLogResetOk and FileExists(ExpectedUnins) and FileExists(DatPath) and IsSameExePath(ExeFromReg, ExpectedUnins) then
  begin
    RegWriteStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerVersion', '{#AppVersion}');
    RegWriteStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerDir', AppNorm);
    RegWriteStringValue(HKCU, UninstallRegSubkey, 'QislandUninstallerClean', '1');
  end
  else
  begin
    RegDeleteValue(HKCU, UninstallRegSubkey, 'QislandUninstallerVersion');
    RegDeleteValue(HKCU, UninstallRegSubkey, 'QislandUninstallerDir');
    RegDeleteValue(HKCU, UninstallRegSubkey, 'QislandUninstallerClean');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    PreInstallWasExisting := IsExistingInstallation();
    PreInstallEvaluated := True;
    MigrateLegacyUninstallLog();
  end;
  if CurStep = ssPostInstall then
  begin
    ApplyAutostartChoice();
    WriteUninstallerRecord();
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
    if not RemoveDir(Dir) then Break;
    Dir := NormalizeFullPath(ExtractFileDir(Dir));
  end;
end;

procedure CleanManifestedUpdateFiles();
var
  I: Integer;
  ManifestPath, ActualHash: String;
begin
  if not UninstallManifestValid then Exit;
  for I := 0 to GetArrayLength(UninstallManifestEntries) - 1 do
  begin
    if FileExists(UninstallManifestEntries[I].FullPath) then
    begin
      ActualHash := Lowercase(GetSHA256OfFile(UninstallManifestEntries[I].FullPath));
      if ActualHash = UninstallManifestEntries[I].Sha256 then
      begin
        if DeleteFile(UninstallManifestEntries[I].FullPath) then
          PruneEmptyParentDirs(UninstallManifestEntries[I].FullPath, UninstallAppDir);
      end;
    end;
  end;
  ManifestPath := AddBackslash(UninstallAppDir) + InstallManifestName;
  if FileExists(ManifestPath) then DeleteFile(ManifestPath);
  RemoveDir(UninstallAppDir);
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
