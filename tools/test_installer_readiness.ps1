$ErrorActionPreference='Stop'
# Parse only this pure policy function; never execute the installer from a unit check.
$script=Join-Path (Split-Path $PSScriptRoot) 'install.ps1'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($script,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Installer syntax errors.'}
foreach ($name in 'Test-InstalledRuntimeState','Get-StartupPreference') {
    $definition = $ast.Find({
        param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false)
    if (-not $definition) { throw "Installer policy missing: $name" }
    . ([scriptblock]::Create($definition.Extent.Text))
}
$cases=@(
 @('ACTIVE',$false,$true),@('WAITING_FOR_CODEX',$false,$true),
 @('ATTACHING',$true,$true),@('ATTACHING',$false,$false),
 @('FAILED',$true,$false),@('STOPPED',$true,$false),@('',$true,$false))
foreach($case in $cases){if((Test-InstalledRuntimeState $case[0] $case[1]) -ne $case[2]){throw "Readiness failed: $($case[0]) placement deferred=$($case[1])"}}
$preferences = @(
    @{ Settings = $null; Expected = $true }
    @{ Settings = @{ startupConfigured = $false; startWithWindows = $false }; Expected = $true }
    @{ Settings = @{ startupConfigured = $true; startWithWindows = $true }; Expected = $true }
    @{ Settings = @{ startupConfigured = $true; startWithWindows = $false }; Expected = $false }
)
foreach ($case in $preferences) {
    if ((Get-StartupPreference $case.Settings) -ne $case.Expected) {
        throw "Unexpected startup preference for $($case.Settings | ConvertTo-Json -Compress)"
    }
}
Write-Output 'Installer syntax, 7 readiness cases and 4 startup preference cases passed.'
