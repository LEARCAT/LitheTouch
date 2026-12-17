#define AppName "轻格手写 LitheTouch"
#define AppVersion "0.1.3"
#define AppPublisher "LiteSoft"
#define AppExeName "LitheTouch.exe"

[Setup]
AppId={{6B9E3A8E-4D4C-4B7A-9F31-D5A2E6F0C7B1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\LitheTouch
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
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

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："; Flags: unchecked

[Files]
Source: "..\artifacts\publish-final\{#AppExeName}"; DestDir: "{app}"; DestName: "{#AppExeName}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即运行 {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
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
