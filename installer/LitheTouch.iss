#define AppName "轻格手写 LitheTouch"
#define AppVersion "0.1.15"
#define AppPublisher "LiteSoft"
#define AppExeName "LitheTouch.exe"

[Setup]
AppId={{6B9E3A8E-4D4C-4B7A-9F31-D5A2E6F0C7B1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
; 默认装到 D:\LitheSoft\LitheTouch；已在旧目录 D:\LitheTouch 安装的升级时沿用旧路径，没有 D 盘时回退到 %LOCALAPPDATA%\Programs\LitheSoft\LitheTouch。
DefaultDirName={code:GetDefaultInstallDir}
; 让上面的默认值真正生效：不沿用旧安装目录（旧版曾装在 %LOCALAPPDATA%）。
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; 主程序 manifest 声明 requireAdministrator（向管理员进程上屏需要同完整性级别），
; 安装包同样默认请求管理员权限：覆盖升级时能顺利卸载 HKLM 旧版、结束旧进程并替换受保护文件，
; 启动主程序时也不会再弹第二次 UAC。Win7 不兼容提示已由 app.manifest 的 supportedOS 解决。
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
UsedUserAreasWarning=no
OutputDir=..\artifacts\installer
OutputBaseFilename=LitheTouchSetup-{#AppVersion}
; 用 fast 而非 max：max 压缩比虽高，但双击安装包时要先解压整个包，
; 慢一秒左右才出现向导；fast 解压明显更快，体积只多约 1-2MB，换取秒开体验。
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
; 安装程序图标与软件本身一致（普鲁士蓝默认 logo app.ico，#003153）。
SetupIconFile=..\src\HandwritingIme.App\Assets\app.ico
UninstallDisplayName={#AppName} {#AppVersion}
UninstallDisplayIcon={app}\{#AppExeName}
AllowNoIcons=yes
LicenseFile=

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Messages]
; 覆盖 Inno Setup 简体中文默认文案，将「一定要」统一改为「确定要」
DiskSpaceWarning=安装程序至少需要 %1 KB 的可用空间才能安装，但选定驱动器只有 %2 KB 的可用空间。%n%n您确定要继续吗？
DirExists=文件夹：%n%n%1%n%n已经存在。您确定要安装到这个文件夹中吗？
NoUninstallWarning=安装程序检测到下列组件已在您的电脑中安装：%n%n%1%n%n取消选定这些组件将不能卸载它们。%n%n您确定要继续吗？

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
; net48 不是单文件：主程序 DLL / 配置 / Microsoft.Ink.dll 必须一起安装。
Source: "..\artifacts\publish\*.*"; DestDir: "{app}"; Flags: ignoreversion
; Whisper.net 本地识别原生运行时：只打包 Windows RID，避免把 Linux/macOS 的 so/dylib 装进安装包。
Source: "..\artifacts\publish\runtimes\win-x86\*"; DestDir: "{app}\runtimes\win-x86"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-x64\*"; DestDir: "{app}\runtimes\win-x64"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-arm\*"; DestDir: "{app}\runtimes\win-arm"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-arm64\*"; DestDir: "{app}\runtimes\win-arm64"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 安装新文件前清空目标目录里的旧版残留（旧版有、新版已移除的文件/子目录）。
; 配合下方 PrepareToInstall 的静默卸载，保证每次覆盖安装/升级后目录都是纯净的。
; 用户数据（设置、词频、授权）在 %APPDATA%\LitheTouch，不在 {app}，不会被删除。
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
; 安装程序已请求管理员权限，runascurrentuser 继承同一提权令牌启动主程序，
; 既避免 CreateProcess 740 错误，也不会再弹第二次 UAC。
; 全新安装保留「立即运行」勾选；升级安装完成后自动启动（版本提示见 CurPageChanged）。
; 升级分支不加 skipifsilent：静默升级（在线更新）也由安装包按 {app} 兜底拉起新版，
; 助手检测到已运行便不会重复启动，避免更新完成后软件不自启或双开。
Filename: "{app}\{#AppExeName}"; Description: "立即运行 {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser; Check: FreshInstall
Filename: "{app}\{#AppExeName}"; Flags: nowait runascurrentuser; Check: IsUpgrade

[UninstallDelete]
; 连同安装目录一起删除：即使里面有安装时未登记的文件（运行期生成、旧版残留等）也不保留文件夹。
; {app} 是本软件专属目录（默认 D:\LitheSoft\LitheTouch），不会误删其它程序数据。
Type: filesandordirs; Name: "{app}"

[Code]
{ ===== 覆盖安装 / 升级策略：先静默卸载旧版，再安装新版 =====
  默认的覆盖式升级只替换同名文件，旧版有、新版没有的文件会残留在安装目录。
  这里在安装前调用旧版自带的卸载程序把它彻底卸载，再由 [InstallDelete] 清空
  目标目录，最后安装新文件，保证安装目录始终是纯净的。
  用户数据（设置 / 用户词频 / 授权）位于 %APPDATA%\LitheTouch，不在安装目录，
  卸载与清空都不会碰到。
  官方版（管理员安装，HKLM）与公开版（用户级安装，HKCU）共用同一个 AppId，
  因此三处注册表位置都要检查。 }
const
  LitheUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B9E3A8E-4D4C-4B7A-9F31-D5A2E6F0C7B1}_is1';
  LitheExeName = 'LitheTouch.exe';

{ 取得当前安装/卸载进程 PID，用于排除安装程序自身。 }
function GetCurrentProcessId: Integer;
external 'GetCurrentProcessId@kernel32.dll stdcall';

var
  UpgradeDetected: Boolean;

function FreshInstall: Boolean;
begin
  Result := not UpgradeDetected;
end;

function IsUpgrade: Boolean;
begin
  Result := UpgradeDetected;
end;

function StripQuotes(const S: String): String;
var
  P: Integer;
begin
  Result := Trim(S);
  if (Length(Result) > 0) and (Result[1] = '"') then
  begin
    Result := Copy(Result, 2, Length(Result) - 1);
    P := Pos('"', Result);
    if P > 0 then
      Result := Copy(Result, 1, P - 1);
  end;
end;

{ 在线更新助手会以 /OLDPID=<主程序PID> 调用安装包；只有纯数字才认为有效。 }
function OldPidParam: String;
var
  S: String;
  I: Integer;
begin
  Result := '';
  S := Trim(ExpandConstant('{param:OLDPID}'));
  for I := 1 to Length(S) do
    if (S[I] < '0') or (S[I] > '9') then
      Exit;
  Result := S;
end;

{ 列出所有名为 LitheTouch.exe 的进程 PID（空格分隔，已排除安装程序自身）。
  tasklist /FO CSV /NH 的第二列是 PID，例如 "LitheTouch.exe","1234","Console","1","12,345 K"。
  中文 Win7 上会话名与提示文案会本地化，因此只按 CSV 列位置解析，不依赖任何文字。 }
function ListOldMainPids(const SelfPid: String): String;
var
  ListFile, Line, Pid: String;
  Lines: TStringList;
  I, P1, P2, ErrorCode: Integer;
begin
  Result := '';
  ListFile := ExpandConstant('{tmp}\litetouch_tasklist.tmp');
  DeleteFile(ListFile);
  if not Exec(ExpandConstant('{sys}\cmd.exe'),
       '/C ' + ExpandConstant('{sys}\tasklist.exe') +
       ' /FI "IMAGENAME eq ' + LitheExeName + '" /FO CSV /NH > "' + ListFile + '"',
       '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
    Exit;
  if not FileExists(ListFile) then
    Exit;

  Lines := TStringList.Create;
  try
    Lines.LoadFromFile(ListFile);
    for I := 0 to Lines.Count - 1 do
    begin
      Line := Trim(Lines[I]);
      { 跳过空行与「信息: 没有运行的任务...」等非 CSV 行 }
      if (Line = '') or (Line[1] <> '"') then
        Continue;
      P1 := Pos('","', Line);
      if P1 = 0 then
        Continue;
      P2 := Pos('","', Copy(Line, P1 + 3, Length(Line)));
      if P2 = 0 then
        Continue;
      Pid := Copy(Line, P1 + 3, P2 - 1);
      if (Pid <> '') and (Pid <> SelfPid) then
        Result := Result + Pid + ' ';
    end;
  finally
    Lines.Free;
  end;
  DeleteFile(ListFile);
end;

{ 精确结束旧主程序，绝不使用 taskkill 的 /T（结束进程树）与 /IM 全量匹配：
  Win7 覆盖安装时，若安装程序或更新助手是在正在运行的手写板进程树内启动的，
  /T 会沿进程树把安装程序自己也一起终止，表现为「关闭手写板时安装程序也退出」。
  这里按 PID 逐个结束，并显式排除安装程序自身 PID，保证安装流程不被中断。 }
procedure TerminateOldMainProcess;
var
  OldPid, SelfPid, Pids, Pid: String;
  NextSpace, ErrorCode: Integer;
begin
  SelfPid := IntToStr(GetCurrentProcessId);
  OldPid := OldPidParam;
  if OldPid <> '' then
  begin
    if OldPid <> SelfPid then
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /PID ' + OldPid,
           '', SW_HIDE, ewWaitUntilTerminated, ErrorCode);
    Exit;
  end;

  Pids := ListOldMainPids(SelfPid);
  while Pids <> '' do
  begin
    NextSpace := Pos(' ', Pids);
    if NextSpace = 0 then
    begin
      Pid := Pids;
      Pids := '';
    end
    else
    begin
      Pid := Copy(Pids, 1, NextSpace - 1);
      Pids := Trim(Copy(Pids, NextSpace + 1, Length(Pids)));
    end;
    if Pid <> '' then
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /PID ' + Pid,
           '', SW_HIDE, ewWaitUntilTerminated, ErrorCode);
  end;
end;

function OldLitheInstallExists: Boolean;
begin
  Result := RegKeyExists(HKLM, LitheUninstallKey) or
            RegKeyExists(HKCU, LitheUninstallKey);
  if (not Result) and IsWin64 then
    Result := RegKeyExists(HKLM64, LitheUninstallKey);
end;

{ 旧安装目录里已有主程序时也视为覆盖安装：注册表键可能被手动清理，
  但目标目录仍存在受保护/被占用的旧文件，同样需要提权卸载并结束旧进程。 }
function OldInstallFilesExist: Boolean;
begin
  Result := FileExists('D:\LitheSoft\LitheTouch\' + LitheExeName) or
            FileExists('D:\LitheTouch\' + LitheExeName) or
            FileExists(ExpandConstant('{app}\' + LitheExeName));
end;

function ExistingLitheInstall: Boolean;
begin
  Result := OldLitheInstallExists or OldInstallFilesExist;
end;

function SilentUninstallAt(RootKey: Integer): Boolean;
var
  Cmd, Exe, UninstallArgs, OldPid: String;
  ErrorCode: Integer;
  WaitTick: Integer;
begin
  Result := False;
  if not RegKeyExists(RootKey, LitheUninstallKey) then
    Exit;
  if not RegQueryStringValue(RootKey, LitheUninstallKey, 'UninstallString', Cmd) then
    Exit;

  Exe := StripQuotes(Cmd);
  if (Exe = '') then
    Exit;

  { 卸载程序文件已不存在：说明安装目录被删除/清理后只剩注册表残留键
    （例如上次卸载不彻底或手动清理过目录）。旧版实际上已经不在，
    这里直接删除残留键视为卸载成功，避免误报「自动卸载失败」卡死安装。
    用户数据位于 %APPDATA%\LitheTouch，不受影响。 }
  if not FileExists(Exe) then
  begin
    RegDeleteKeyIncludingSubkeys(RootKey, LitheUninstallKey);
    Result := not RegKeyExists(RootKey, LitheUninstallKey);
    Exit;
  end;

  { 先结束可能正在运行的主程序：早期版本的卸载程序没有这段逻辑，
    否则 exe 被占用会导致旧版卸载不干净。按 OLDPID 精确结束，避免误杀更新助手。 }
  TerminateOldMainProcess;
  Sleep(600);

  OldPid := OldPidParam;
  UninstallArgs := '/SILENT /NORESTART /NOCANCEL';
  if OldPid <> '' then
    UninstallArgs := UninstallArgs + ' /OLDPID=' + OldPid;
  if Exec(Exe, UninstallArgs, '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
  begin
    { 轮询等待卸载注册表键消失，最多 2 秒；卸载程序通常立即删除该键并提前退出，
      慢机器 / 杀软扫描时留足余量，避免误判卸载失败。 }
    for WaitTick := 1 to 20 do
    begin
      if not RegKeyExists(RootKey, LitheUninstallKey) then
        Break;
      Sleep(100);
    end;
    { 卸载程序成功退出时会删掉自己的卸载注册表键。若进程已退出但键仍残留
      （例如杀软拦截删键），手动清除，保证覆盖升级不被旧版本残留键阻塞。 }
    if RegKeyExists(RootKey, LitheUninstallKey) then
      RegDeleteKeyIncludingSubkeys(RootKey, LitheUninstallKey);
    Result := not RegKeyExists(RootKey, LitheUninstallKey);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  UpgradeDetected := ExistingLitheInstall;
  if not UpgradeDetected then
    Exit;

  { 覆盖安装与之前一样静默卸载旧版，不额外弹确认框；
    用户数据（设置 / 词频 / 授权）位于 %APPDATA%\LitheTouch，不受影响。 }

  { 旧版以管理员安装时桌面快捷方式在「所有用户桌面」，用户级安装在「当前用户桌面」，
    两次安装会留下两个同名图标；管理员安装时顺手清掉公共桌面的重复快捷方式。 }
  if IsAdmin then
    DeleteFile(ExpandConstant('{commondesktop}\{#AppName}.lnk'));

  { 无论是否走卸载程序，都先结束旧主程序释放文件句柄，
    否则 [InstallDelete] 删除被占用的 DLL 会报「DeleteFile 失败；错误代码 5」。 }
  TerminateOldMainProcess;
  Sleep(800);

  SilentUninstallAt(HKLM);
  if IsWin64 then
    SilentUninstallAt(HKLM64);
  SilentUninstallAt(HKCU);

  if OldLitheInstallExists then
    Result := '检测到旧版本，但自动卸载失败。' + #13#10 +
              '为避免新旧文件混杂，请先在「设置 - 应用」中卸载「轻格手写 LitheTouch」后重新安装。';
end;

{ 「准备安装」页的摘要框默认带横竖滚动条且为浅灰底；关闭滚动条、允许换行、
  改为白底无边框，与「轻格壁纸」及前几页的白色背景保持一致。 }
procedure InitializeWizard;
begin
  WizardForm.ReadyMemo.ScrollBars := ssNone;
  WizardForm.ReadyMemo.WordWrap := True;
  WizardForm.ReadyMemo.Color := clWhite;
  WizardForm.ReadyMemo.BorderStyle := bsNone;
end;

{ 升级安装完成后，在完成页显示目标版本提示；[Run] 中已配置自动启动新版本。 }
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and UpgradeDetected then
    WizardForm.FinishedLabel.Caption :=
      '轻格手写 LitheTouch 已成功升级到版本 {#AppVersion}。' + #13#10 +
      '新版本已自动启动，原有设置与词频已保留。';
end;

{ 安装 / 卸载结束后通知 Shell 刷新图标缓存：同名 exe 被新版本覆盖时，
  Windows 会沿用旧图标缓存，表现为「图标没替换」。SHCNE_ASSOCCHANGED 让
  资源管理器重新读取 exe 内嵌图标，无需手动重启资源管理器或注销。 }
procedure SHChangeNotify(wEventId: Integer; uFlags: Integer; dwItem1: Integer; dwItem2: Integer);
external 'SHChangeNotify@shell32.dll stdcall';

const
  SHCNE_ASSOCCHANGED = $08000000;
  SHCNF_IDLIST = $0000;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
end;

{ 必须在用户点「是」确认卸载之后才退出主程序——不能放在 InitializeUninstall，
  否则确认框弹出前就杀进程，用户点「否」取消了也会被误关。
  usUninstall 步骤在确认之后、删除文件之前触发，正是要求的时机。
  主程序 manifest 声明 requireAdministrator，文件被占用时 Inno 无法删除 exe，
  会留下整个安装文件夹；这里以同权限按 PID 结束旧主程序并等待句柄释放，
  不使用 /T 进程树终止，避免误杀安装或卸载进程自身。 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    { 在线更新时只结束旧主程序 PID，不误杀更新助手；手动卸载时全量结束。 }
    TerminateOldMainProcess;
    { 给进程退出与文件句柄释放留出时间，避免紧接着删文件时仍被占用。 }
    Sleep(1200);
  end;
end;

{ 用户级安装时检测目标目录是否可写，避免 Win7 标准账户装到 D 盘根目录被拒。 }
function CanWriteToDir(const Dir: String): Boolean;
var
  TestFile: String;
begin
  Result := False;
  TestFile := AddBackslash(Dir) + 'litetouch_write_test.tmp';
  if not SaveStringToFile(TestFile, '', False) then
    Exit;
  DeleteFile(TestFile);
  Result := True;
end;

{ 默认安装目录：优先 D:\LitheSoft\LitheTouch；已在旧目录 D:\LitheTouch 安装的升级时沿用旧路径，
  避免出现两份安装；没有可用 D 盘时回退到用户目录，保证仍可直接安装。 }
function GetDefaultInstallDir(Param: String): String;
begin
  if DirExists('D:\LitheTouch') and CanWriteToDir('D:\LitheTouch') and
     FileExists('D:\LitheTouch\' + LitheExeName) then
    Result := 'D:\LitheTouch'
  else if DirExists('D:\LitheSoft\LitheTouch') then
  begin
    if CanWriteToDir('D:\LitheSoft\LitheTouch') then
      Result := 'D:\LitheSoft\LitheTouch'
    else
      Result := ExpandConstant('{localappdata}\Programs\LitheSoft\LitheTouch');
  end
  else if DirExists('D:\') and CanWriteToDir('D:\') then
    Result := 'D:\LitheSoft\LitheTouch'
  else
    Result := ExpandConstant('{localappdata}\Programs\LitheSoft\LitheTouch');
end;

{ Win7 兼容：目标框架是 .NET Framework 4.8（Release >= 528040）。
  32 位安装进程在 64 位系统上读 HKLM 会被重定向到 32 位视图，正好对应 Framework 注册表位置。 }
function IsDotNet48Installed: Boolean;
var
  Release: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM,
       'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full',
       'Release', Release) then
    Result := Release >= 528040;

  if (not Result) and IsWin64 then
  begin
    if RegQueryDWordValue(HKLM64,
         'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full',
         'Release', Release) then
      Result := Release >= 528040;
  end;
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  if IsDotNet48Installed then
  begin
    Result := True;
    Exit;
  end;

  if MsgBox('未检测到 .NET Framework 4.8。' + #13#10 +
            '请先安装 .NET Framework 4.8（Win7 SP1 及以上均支持），再运行本安装程序。' + #13#10 +
            '现在打开下载页面吗？',
            mbConfirmation, MB_YESNO) = IDYES then
  begin
    ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet-framework/net48', '', '',
      SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;

  Result := False;
end;
