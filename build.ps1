<#
.SYNOPSIS
    构建轻格手写 LitheTouch 社区版（.NET Framework 4.8，支持 Windows 7 SP1 及以上）。

.DESCRIPTION
    1. 校验 .NET SDK（仅用于编译，目标框架是 net48）
    2. dotnet restore
    3. dotnet test（纯逻辑单元测试）
    4. dotnet publish 生成主程序

    手写识别统一用系统 Tablet PC 识别器（Microsoft.Ink），不依赖 WinRT Windows Ink。
    社区版授权为未激活桩，不含私有验签链。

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

# 核心依赖 DLL 先删再发布：曾出现 publish 目录里 Core.dll 带异常“未来”时间戳，
# dotnet publish 增量判断误以为最新而跳过覆盖，导致发布包仍是旧策略。
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$staleCore = Join-Path $OutputDir 'HandwritingIme.Core.dll'
if (Test-Path -LiteralPath $staleCore) {
    Remove-Item -LiteralPath $staleCore -Force
}

# 强制重建整个方案，避免增量缓存把旧 DLL 带进发布包。
Write-Step "强制重建（$Configuration，避免增量缓存发布旧 DLL）"
# WPF 的 .g.resources（BAML + PNG 资源）在 obj 下生成；新增 Resource 项后增量构建
# 不会重新生成 .g.resources，导致新加的 PNG 没编进程序集（贴图皮肤显示不出来）。
# 只需删除 App 项目生成的 .g.resources（BAML + PNG 聚合资源），即可强制重新生成；
# 无需删除整个 obj 目录（那样会触发批量删除保护，且 --no-incremental 已重建代码）。
$appResourceFile = Join-Path $PSScriptRoot ('artifacts\win\obj\HandwritingIme.App\' + $Configuration + '\net48\HandwritingIme.g.resources')
if (Test-Path -LiteralPath $appResourceFile) {
    Remove-Item -LiteralPath $appResourceFile -Force
}
& $dotnet build $solution -c $Configuration --no-restore --no-incremental --nologo @buildProperties
if ($LASTEXITCODE -ne 0) { throw '强制重建失败' }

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

# 配置文件也要跟着改名，否则运行时读不到绑定重定向。
$exeConfig = Join-Path $OutputDir 'HandwritingIme.exe.config'
$brandedConfig = Join-Path $OutputDir 'LitheTouch.exe.config'
if (Test-Path $exeConfig) {
    Copy-Item -Path $exeConfig -Destination $brandedConfig -Force
}

# 发布目录瘦身：移除不会被交付/使用的文件，减小安装包体积、加快安装与首次打开。
# 1) HandwritingIme.exe 是编译产物原名，已完整复制为 LitheTouch.exe（MD5 相同），
#    自启动与在线更新均使用品牌名，删除重复副本约省 2.2MB。
# 2) HandwritingIme.exe.config 同理，已复制为 LitheTouch.exe.config。
# 3) ggml-metal.metal 是 Whisper 的 macOS Metal 专用文件，Windows 完全用不到。
foreach ($junkName in @('HandwritingIme.exe', 'HandwritingIme.exe.config', 'ggml-metal.metal')) {
    $junkPath = Join-Path $OutputDir $junkName
    if (Test-Path -LiteralPath $junkPath) {
        Remove-Item -LiteralPath $junkPath -Force
    }
}

$sizeMb = [math]::Round((Get-Item $brandedExe).Length / 1MB, 1)

# Microsoft.Ink.dll 是 GAC 取自 Windows 的 Tablet PC PIA，发布目录必须带上。
if (-not (Test-Path (Join-Path $OutputDir 'Microsoft.Ink.dll'))) {
    throw '发布目录缺少 Microsoft.Ink.dll，Tablet PC 手写识别将不可用'
}

Write-Step '完成'
Write-Host "输出：$brandedExe（$sizeMb MB）" -ForegroundColor Green
Write-Host '目标系统：Windows 7 SP1 及以上（需已安装 .NET Framework 4.8）。'
Write-Host '手写识别统一使用系统 Tablet PC 识别器，无需 Windows Ink / WinRT。'
Write-Host '首次运行若提示缺少手写识别组件，请按 README 安装中文手写识别器。'
