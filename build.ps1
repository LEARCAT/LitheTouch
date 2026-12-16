<#
.SYNOPSIS
    构建轻格手写 LitheTouch（.NET Framework 4.8，支持 Windows 7 SP1 及以上）。

.DESCRIPTION
    1. 校验 .NET SDK（仅用于编译，目标框架是 net48）
    2. dotnet restore
    3. dotnet test（纯逻辑单元测试）
    4. dotnet publish 生成主程序与 TSF 组件

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$SkipTests,

    # 官方版：启用私有授权验签链；不传时构建可公开的社区版（授权功能桩）。
    [switch]$OfficialBuild,

    # 注意：不要指到 artifacts\ 根目录，那里还有 artifacts\win 的 obj/bin（见 Directory.Build.props）。
    [string]$OutputDir = (Join-Path $PSScriptRoot 'artifacts\publish')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$solution = Join-Path $PSScriptRoot 'HandwritingIme.sln'
$appProject = Join-Path $PSScriptRoot 'src\HandwritingIme.App\HandwritingIme.App.csproj'
$testProject = Join-Path $PSScriptRoot 'src\HandwritingIme.Tests\HandwritingIme.Tests.csproj'
$tsfProject = Join-Path $PSScriptRoot 'src\HandwritingIme.Tsf\HandwritingIme.Tsf.csproj'
$tsfRegisterProject = Join-Path $PSScriptRoot 'src\HandwritingIme.Tsf.Register\HandwritingIme.Tsf.Register.csproj'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

Write-Step '检查 .NET SDK'

$dotnet = 'dotnet'
$sysDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $sysDotnet) {
    $localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path $localDotnet) {
        $dotnet = $localDotnet
    }
    else {
        throw '找不到 dotnet 命令。请安装 .NET SDK 8.0 或更高版本（仅用于编译 net48 目标）。'
    }
}

$version = (& $dotnet --version).Trim()
Write-Host "dotnet SDK: $version"

$buildProperties = @()
if ($OfficialBuild) {
    $buildProperties += '-p:OfficialBuild=true'
    Write-Host '模式：官方版（启用私有授权验签链）' -ForegroundColor Yellow
}
else {
    Write-Host '模式：社区版（授权功能为未激活桩，可安全公开）' -ForegroundColor Yellow
}

Write-Step "还原依赖（$Configuration）"
& $dotnet restore $solution @buildProperties
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore 失败' }

if (-not $SkipTests) {
    Write-Step '运行单元测试（Core 纯逻辑）'
    & $dotnet test $testProject -c $Configuration --no-restore --nologo @buildProperties
    if ($LASTEXITCODE -ne 0) { throw '单元测试失败，已停止发布' }
}

Write-Step "发布主程序（net48 / $Configuration）"

# 不清空整个发布目录：publish 会覆盖同名文件，逐文件覆盖既能保持干净构建结果，
# 又避免一次删除几十个文件触发环境的批量删除保护。旧版遗留在目录里的文件请手工清理。
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$publishArgs = @(
    'publish', $appProject,
    '-c', $Configuration,
    '-o', $OutputDir,
    '-p:DebugType=None',
    '-p:SatelliteResourceLanguages=en'
)
if ($OfficialBuild) {
    $publishArgs += '-p:OfficialBuild=true'
}

& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败' }

$exe = Join-Path $OutputDir 'HandwritingIme.exe'
if (-not (Test-Path $exe)) { throw "发布成功但未找到 $exe" }

# 产品名：英文 LitheTouch / 中文 轻格手写。程序集内部名保留 HandwritingIme（兼容 pack URI 与命名空间），
# 交付给用户的可执行文件改名为 LitheTouch.exe。
$brandedExe = Join-Path $OutputDir 'LitheTouch.exe'
Copy-Item -Path $exe -Destination $brandedExe -Force

# 官方交付名与内部程序集名不同时，配置文件也要跟着改名，否则运行时读不到绑定重定向。
$exeConfig = Join-Path $OutputDir 'HandwritingIme.exe.config'
$brandedConfig = Join-Path $OutputDir 'LitheTouch.exe.config'
if (Test-Path $exeConfig) {
    Copy-Item -Path $exeConfig -Destination $brandedConfig -Force
}

$sizeMb = [math]::Round((Get-Item $brandedExe).Length / 1MB, 1)

# Microsoft.Ink.dll 是 GAC 取自 Windows 的 Tablet PC PIA，发布目录必须带上。
if (-not (Test-Path (Join-Path $OutputDir 'Microsoft.Ink.dll'))) {
    throw '发布目录缺少 Microsoft.Ink.dll，Tablet PC 手写识别将不可用'
}

Write-Step "发布 TSF 组件（net48 / $Configuration）"
$tsfDir = Join-Path $OutputDir 'tsf'
if (Test-Path $tsfDir) {
    Remove-Item $tsfDir -Recurse -Force
}
New-Item -ItemType Directory -Path $tsfDir | Out-Null

& $dotnet publish $tsfProject -c $Configuration -o $tsfDir -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'TSF 组件发布失败' }

& $dotnet publish $tsfRegisterProject -c $Configuration -o $tsfDir -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'TSF 注册工具发布失败' }

$tsfAssembly = Join-Path $tsfDir 'HandwritingIme.Tsf.dll'
if (-not (Test-Path $tsfAssembly)) { throw "TSF 发布成功但未找到 $tsfAssembly" }

Write-Step '完成'
Write-Host "输出：$brandedExe（$sizeMb MB）" -ForegroundColor Green
Write-Host "TSF 组件：$tsfDir" -ForegroundColor Green
Write-Host '目标系统：Windows 7 SP1 及以上（需已安装 .NET Framework 4.8）。'
Write-Host '手写识别统一使用系统 Tablet PC 识别器，无需 Windows Ink / WinRT。'
Write-Host '安装 TSF 组件：以管理员身份运行 tsf\LitheTouchTsfRegister.exe register。'
