[CmdletBinding()]
param([string]$CompilerPath)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($CompilerPath)) {
    $CompilerPath = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
}
if ([string]::IsNullOrWhiteSpace($CompilerPath) -or -not (Test-Path -LiteralPath $CompilerPath -PathType Leaf)) {
    throw 'Inno Setup compiler not found. Use -CompilerPath to provide the path to ISCC.exe.'
}
$compiler = (Resolve-Path -LiteralPath $CompilerPath).Path
$version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid stable version: $version" }

$dist = Join-Path $root 'dist'
$program = Join-Path $dist 'CodexStatusbar.exe'
if (-not (Test-Path -LiteralPath $program -PathType Leaf)) {
    throw 'Build the self-contained win-x64 EXE with build.ps1 before building Setup.'
}
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($program)
if ($info.ProductName -ne 'CodexStatusbar' -or $info.ProductVersion -ne $version) {
    throw "The application EXE must be CodexStatusbar $version. Run build.ps1 again."
}

& $compiler "/DAppVersion=$version" (Join-Path $root 'installer\CodexStatusbar.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compiler exited $LASTEXITCODE." }
$setup = Join-Path $dist 'CodexStatusbar-Setup.exe'
if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw "Setup output missing: $setup" }
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
"$hash  CodexStatusbar-Setup.exe" | Set-Content -LiteralPath (Join-Path $dist 'SHA256.txt') -Encoding ASCII
Write-Host "Setup: $setup"
Write-Host "SHA-256: $hash"
