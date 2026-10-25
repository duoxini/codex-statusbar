[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = (Get-Content (Join-Path $root 'VERSION') -Raw).Trim()
$acceptance = "docs\STABLE_${version}_ACCEPTANCE.md"
& (Join-Path $root 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Build verification failed.' }
$releaseDirectory = Join-Path $root 'release'
foreach ($file in @('install.ps1', 'install.bat', 'VERSION', 'LICENSE', 'LICENSE-codex-token-overlay', 'THIRD-PARTY-NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $releaseDirectory $file) -Force
}
Copy-Item -LiteralPath (Join-Path $root 'dist\CodexStatusbar.exe') -Destination (Join-Path $releaseDirectory 'CodexStatusbar.exe') -Force
Copy-Item -LiteralPath (Join-Path $root $acceptance) -Destination (Join-Path $releaseDirectory 'ACCEPTANCE.md') -Force
$binary = Get-Item (Join-Path $releaseDirectory 'CodexStatusbar.exe')
$hash = (Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash
@(
    "CodexStatusbar $version - SHA-256"
    "$hash  CodexStatusbar.exe"
    "Bytes: $($binary.Length)"
    'Runtime: self-contained win-x64 single file'
    "Verification: see $acceptance in the source project"
) | Set-Content -LiteralPath (Join-Path $releaseDirectory 'SHA256.txt') -Encoding UTF8
$archive = Join-Path $root "dist\CodexStatusbar-$version-win-x64.zip"
$files = @('CodexStatusbar.exe', 'README.md', 'ACCEPTANCE.md', 'start-monitor.bat', 'install.ps1', 'install.bat', 'VERSION',
    'SHA256.txt', 'LICENSE', 'LICENSE-codex-token-overlay', 'THIRD-PARTY-NOTICES.md') |
    ForEach-Object { Join-Path $releaseDirectory $_ }
Compress-Archive -LiteralPath $files -DestinationPath $archive -Force
$archiveHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
"$archiveHash  $([IO.Path]::GetFileName($archive))" | Set-Content -LiteralPath ($archive + '.sha256') -Encoding ASCII
Write-Host "Stable package: $archive"
Write-Host "Executable SHA256: $hash"
