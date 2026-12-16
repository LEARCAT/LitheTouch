param(
    [string]$IsccPath = "E:\LitheTouch\tools\inno\app\app\ISCC.exe",
    [string]$OutputDir = "E:\LitheTouch\artifacts\installer"
)

$ErrorActionPreference = 'Stop'
$root = 'E:\LitheTouch'
$publishDir = Join-Path $root 'artifacts\publish'
$iss = Join-Path $root 'installer\LitheTouch.iss'

# Single source of truth: src/HandwritingIme.Core/Services/AppVersion.cs.
$versionSource = Get-Content (Join-Path $root 'src\HandwritingIme.Core\Services\AppVersion.cs') -Raw
if ($versionSource -match 'Current\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') {
    $version = $Matches[1]
} else {
    throw 'Cannot read app version from AppVersion.cs'
}

$issText = Get-Content $iss -Raw
if ($issText -notmatch ('#define AppVersion "' + [regex]::Escape($version) + '"')) {
    throw "installer/LitheTouch.iss AppVersion does not match AppVersion.cs (expected $version)"
}

if (-not (Test-Path -LiteralPath $IsccPath)) {
    throw "Inno Setup compiler not found: $IsccPath"
}

Write-Host '==> Building official application'
& (Join-Path $root 'build.ps1') -OfficialBuild -OutputDir $publishDir
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed' }

Write-Host '==> Compiling Inno Setup installer'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
& $IsccPath $iss "/O$OutputDir" "/FLitheTouchSetup-$version"
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compile failed' }

$setup = Join-Path $OutputDir "LitheTouchSetup-$version.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw 'Installer was not generated' }

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash
$checksum = Join-Path $OutputDir "LitheTouchSetup-$version.exe.sha256"
[System.IO.File]::WriteAllText(
    $checksum,
    "$hash  LitheTouchSetup-$version.exe`n",
    (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Done: $setup"
Write-Host "Checksum: $checksum"
Write-Host "SHA256: $hash"
