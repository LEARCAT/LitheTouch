#define AppName "轻格手写 LitheTouch"
#define AppVersion "0.1.0"
#define AppPublisher "LiteSoft"
#define AppExeName "LitheTouch.exe"

[Setup]
AppId={{6B9E3A8E-4D4C-4B7A-9F31-D5A2E6F0C7B1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
; 默认装到 D:\LitheTouch；没有 D 盘时回退到原默认路径 %LOCALAPPDATA%\Programs\LitheTouch。
DefaultDirName={code:GetDefaultInstallDir}
; 让上面的默认值真正生效：不沿用旧安装目录（旧版曾装在 %LOCALAPPDATA%）。
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
UsedUserAreasWarning=no
OutputDir=..\artifacts\installer
OutputBaseFilename=LitheTouchSetup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; 安装程序图标与软件本身一致（石墨色手写笔 app.ico）。
SetupIconFile=..\src\HandwritingIme.App\Assets\app.ico
UninstallDisplayName={#AppName} {#AppVersion}
UninstallDisplayIcon={app}\{#AppExeName}
AllowNoIcons=yes
LicenseFile=

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："
Name: "tsf"; Description: "安装 TSF 输入兼容组件（推荐，微信/美团等自绘输入框更稳定）"; GroupDescription: "组件："

[Files]
; net48 不是单文件：主程序 DLL / 配置 / Microsoft.Ink.dll 必须一起安装。
Source: "..\artifacts\publish\*.*"; DestDir: "{app}"; Flags: ignoreversion
; Whisper.net 本地识别原生运行时：只打包 Windows RID，避免把 Linux/macOS 的 so/dylib 装进安装包。
Source: "..\artifacts\publish\runtimes\win-x86\*"; DestDir: "{app}\runtimes\win-x86"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-x64\*"; DestDir: "{app}\runtimes\win-x64"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-arm\*"; DestDir: "{app}\runtimes\win-arm"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\runtimes\win-arm64\*"; DestDir: "{app}\runtimes\win-arm64"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\tsf\*"; DestDir: "{app}\tsf"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: tsf

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\tsf\LitheTouchTsfRegister.exe"; Parameters: "register ""{app}\tsf\HandwritingIme.Tsf.dll"""; Flags: runhidden waituntilterminated; Tasks: tsf
; 主程序 manifest 声明 requireAdministrator（美团收银等管理员进程必须同权限上屏）；
; postinstall 默认用 runasoriginaluser（非提升）启动会导致 CreateProcess 错误 740，
; 必须显式 runascurrentuser 继承安装程序的管理员权限。
Filename: "{app}\{#AppExeName}"; Description: "立即运行 {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "{app}\tsf\LitheTouchTsfRegister.exe"; Parameters: "unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterLitheTouchTsf"; Tasks: tsf

[UninstallDelete]
; 连同安装目录一起删除：即使里面有安装时未登记的文件（运行期生成、旧版残留等）也不保留文件夹。
; {app} 是本软件专属目录（默认 D:\LitheTouch），不会误删其它程序数据。
Type: filesandordirs; Name: "{app}"

[Code]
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
  会留下整个安装文件夹；这里以同权限 taskkill 结束进程树并等待句柄释放。 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ErrorCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if Exec(ExpandConstant('{sys}\taskkill.exe'),
            '/F /T /IM {#AppExeName}',
            '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
    begin
      { 给进程退出与文件句柄释放留出时间，避免紧接着删文件时仍被占用。 }
      Sleep(1200);
    end;
  end;
end;

{ 默认安装目录：有 D 盘用 D:\LitheTouch，否则回退到原默认路径。
  脚本常量由 Inno Setup 在解析 DefaultDirName 时调用。 }
function GetDefaultInstallDir(Param: String): String;
begin
  if DirExists('D:\') then
    Result := 'D:\LitheTouch'
  else
    Result := ExpandConstant('{localappdata}\Programs\LitheTouch');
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
