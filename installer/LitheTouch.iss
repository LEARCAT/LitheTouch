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
; 默认装到 D:\LitheSoft\LitheTouch；旧目录 D:\LitheTouch 已安装时沿用，无可用 D 盘回退用户目录。
DefaultDirName={code:GetDefaultInstallDir}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; 主程序 manifest 声明 requireAdministrator，安装包同样默认请求管理员权限，
; 避免覆盖升级时旧版卸载与文件替换失败（DeleteFile 错误 5），并避免启动时二次 UAC。
PrivilegesRequired=admin
UsedUserAreasWarning=no
OutputDir=..\artifacts\installer
OutputBaseFilename=LitheTouchSetup-{#AppVersion}
; 用 fast 而非 max：max 压缩比虽高，但双击安装包时要先解压整个包，
; 慢一秒左右才出现向导；fast 解压明显更快，体积只多约 1-2MB，换取秒开体验。
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName} {#AppVersion}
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
Source: "..\artifacts\publish-final\*.*"; DestDir: "{app}"; Flags: ignoreversion
; Whisper.net 本地识别原生运行时：只打包 Windows RID。
Source: "..\artifacts\publish-final\runtimes\win-x86\*"; DestDir: "{app}\runtimes\win-x86"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish-final\runtimes\win-x64\*"; DestDir: "{app}\runtimes\win-x64"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish-final\runtimes\win-arm\*"; DestDir: "{app}\runtimes\win-arm"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish-final\runtimes\win-arm64\*"; DestDir: "{app}\runtimes\win-arm64"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 安装新文件前清空目标目录里的旧版残留（旧版有、新版已移除的文件/子目录）。
; 配合下方 PrepareToInstall 的静默卸载，保证每次覆盖安装/升级后目录都是纯净的。
; 用户数据（设置 / 用户词频 / 授权）在 %APPDATA%\LitheTouch，不在 {app}，不会被删除。
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
; 安装程序已请求管理员权限，runascurrentuser 继承同一提权令牌启动主程序，避免 CreateProcess 740。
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

{ 精确结束旧主程序，不能用 taskkill /F /T /IM LitheTouch.exe：
  更新助手与旧主程序同名，全量结束会把助手及它启动的安装进程一起杀掉，
  导致安装完成后无人拉起新版。用户手动卸载（无 OLDPID）时才回退全量结束。 }
procedure TerminateOldMainProcess;
var
  OldPid: String;
  ErrorCode: Integer;
begin
  OldPid := OldPidParam;
  if OldPid <> '' then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /PID ' + OldPid,
         '', SW_HIDE, ewWaitUntilTerminated, ErrorCode)
  else
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM ' + LitheExeName,
         '', SW_HIDE, ewWaitUntilTerminated, ErrorCode);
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
  Result := FileExists(ExpandConstant('{app}\' + LitheExeName));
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

function HasDotNet8DesktopAt(RootKey: Integer; const Path: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if not RegGetSubkeyNames(RootKey, Path, Names) then
    Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    if Pos('8.', Names[I]) = 1 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function IsDotNet8DesktopInstalled: Boolean;
begin
  Result :=
    HasDotNet8DesktopAt(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\shared\Microsoft.WindowsDesktop.App') or
    HasDotNet8DesktopAt(HKLM, 'SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\shared\Microsoft.WindowsDesktop.App') or
    HasDotNet8DesktopAt(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x86\shared\Microsoft.WindowsDesktop.App');
end;

{ 检测目标目录是否可写，避免无写权限时装到 D 盘被拒。 }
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

{ 默认安装目录：优先 D:\LitheSoft\LitheTouch；旧目录已安装时沿用，无可用 D 盘回退用户目录。 }
function GetDefaultInstallDir(Param: String): String;
begin
  if DirExists('D:\LitheTouch') and CanWriteToDir('D:\LitheTouch') and
     FileExists('D:\LitheTouch\{#AppExeName}') then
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

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  if IsDotNet8DesktopInstalled then
  begin
    Result := True;
    Exit;
  end;

  if MsgBox('未检测到 .NET 8 桌面运行时。' + #13#10 +
            '请先安装 .NET 8 Desktop Runtime（x64），再运行本安装程序。' + #13#10 +
            '现在打开下载页面吗？',
            mbConfirmation, MB_YESNO) = IDYES then
  begin
    ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/8.0', '', '',
      SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;

  Result := False;
end;
