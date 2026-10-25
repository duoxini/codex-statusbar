# Per-user stable installation/upgrade. Windows PowerShell 5.1 or newer; no elevation.
[CmdletBinding()]
param(
    [ValidateSet('Install', 'Repair', 'Status', 'Uninstall')][string]$Mode = 'Install',
    [string]$SourceExecutable
)
$ErrorActionPreference = 'Stop'
$installDirectory = Join-Path $env:LOCALAPPDATA 'Programs\CodexStatusbar'
$installedExecutable = Join-Path $installDirectory 'CodexStatusbar.exe'
$dataDirectory = Join-Path $env:LOCALAPPDATA 'CodexStatusbar'
$taskName = 'CodexStatusbar-' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$settingsFile = Join-Path $dataDirectory 'settings.json'

function Invoke-Statusbar([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Statusbar command failed ($LASTEXITCODE): $($Arguments -join ' ')" }
}
function Stop-Statusbar([string]$Controller) {
    & $Controller --stop | Out-Host
    if ($LASTEXITCODE -eq 0) { return }
    if ($LASTEXITCODE -ne 3) { throw "Shutdown failed: $LASTEXITCODE" }
    # Old release candidates have no stop event. Only these verified legacy processes may
    # be terminated during an explicit installation; stable upgrades use graceful shutdown.
    $session = (Get-Process -Id $PID).SessionId
    $legacy = @(Get-Process CodexStatusbar -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session })
    foreach ($process in $legacy) {
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($process.Path)
        if ($info.ProductName -ne 'CodexStatusbar' -or $info.ProductVersion -notlike '1.0.0-rc*') {
            throw "PID $($process.Id) did not stop normally; installation left it untouched."
        }
    }
    foreach ($process in $legacy) {
        Write-Host "Stopping legacy release candidate PID $($process.Id) for upgrade."
        Stop-Process -Id $process.Id -ErrorAction Stop
        if (-not $process.WaitForExit(5000)) { throw "Legacy PID $($process.Id) did not exit." }
    }
}
function Connect-Scheduler {
    $connection = New-Object -ComObject 'Schedule.Service'
    $connection.Connect()
    return $connection
}
function Test-InstalledRuntimeState([string]$State, [bool]$HostMinimized) {
    # An existing minimized Codex window cannot supply usable overlay geometry yet.
    # This accepts background readiness only; it never claims visible-overlay acceptance.
    return $State -in @('ACTIVE', 'WAITING_FOR_CODEX') -or ($State -eq 'ATTACHING' -and $HostMinimized)
}

if ($Mode -eq 'Status') {
    if (-not (Test-Path -LiteralPath $installedExecutable)) { throw 'Stable version is not installed.' }
    Invoke-Statusbar $installedExecutable @('--startup-status')
    & $installedExecutable --runtime-status | Out-Host
    exit $LASTEXITCODE
}
if ([string]::IsNullOrWhiteSpace($SourceExecutable)) {
    $SourceExecutable = Join-Path $PSScriptRoot 'CodexStatusbar.exe'
    if (-not (Test-Path -LiteralPath $SourceExecutable)) { $SourceExecutable = Join-Path $PSScriptRoot 'dist\CodexStatusbar.exe' }
}
if ($Mode -eq 'Uninstall') { $SourceExecutable = $installedExecutable }
$SourceExecutable = (Resolve-Path -LiteralPath $SourceExecutable -ErrorAction Stop).Path
$sourceInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($SourceExecutable)
if ($sourceInfo.ProductName -ne 'CodexStatusbar' -or $sourceInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+(?:$|\+)') {
    throw 'Use the stable self-contained executable shipped with this installer.'
}
$stableVersion = $sourceInfo.ProductVersion.Split('+')[0]
$installerLock = New-Object Threading.Mutex($false, 'Local\CodexStatusbar.Install')
$ownsLock = $false
try {
    try { $ownsLock = $installerLock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $ownsLock = $true }
    if (-not $ownsLock) { throw 'Another installation is running.' }
    if ($Mode -eq 'Uninstall') {
        Stop-Statusbar $SourceExecutable
        Invoke-Statusbar $SourceExecutable @('--uninstall-startup')
        # Delete only the fixed installed executable; settings, logs and rollback copies remain.
        if ([IO.Path]::GetFullPath($installedExecutable) -ne [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\CodexStatusbar\CodexStatusbar.exe'))) { throw 'Unexpected uninstall target.' }
        Remove-Item -LiteralPath $installedExecutable
        Write-Host 'Uninstalled. User settings, logs and backups were preserved.'
        exit 0
    }
    $backupDirectory = Join-Path $dataDirectory ('installation-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
    $scheduler = Connect-Scheduler
    $taskFolder = $scheduler.GetFolder('\')
    $previousTask = $null
    try { $previousTask = $taskFolder.GetTask($taskName).Xml } catch {
        if ($_.Exception.HResult -ne -2147024894 -and $_.Exception.InnerException.HResult -ne -2147024894) { throw }
    }
    $previousRun = (Get-ItemProperty -LiteralPath $runKey -Name CodexStatusbar -ErrorAction SilentlyContinue).CodexStatusbar
    $hadSettings = Test-Path -LiteralPath $settingsFile
    $hadBinary = Test-Path -LiteralPath $installedExecutable
    if ($hadSettings) { Copy-Item -LiteralPath $settingsFile -Destination (Join-Path $backupDirectory 'settings.json') }
    if ($hadBinary) { Copy-Item -LiteralPath $installedExecutable -Destination (Join-Path $backupDirectory 'CodexStatusbar.exe') }
    if ($previousTask) { Set-Content -LiteralPath (Join-Path $backupDirectory 'task.xml') -Value $previousTask -Encoding Unicode }
    @{ Run = $previousRun; Source = $SourceExecutable; Installed = $installedExecutable } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $backupDirectory 'installation.json') -Encoding UTF8
    $priorProcess = @(Get-Process CodexStatusbar -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } | Select-Object -ExpandProperty Path -Unique)
    try {
        # Suppress periodic launches while the executable is being replaced.
        if ($previousTask) { $taskFolder.GetTask($taskName).Enabled = $false }
        Stop-Statusbar $SourceExecutable
        New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null
        if ($SourceExecutable -ne $installedExecutable) {
            $staged = Join-Path $installDirectory ('CodexStatusbar-' + [Guid]::NewGuid().ToString('N') + '.tmp')
            Copy-Item -LiteralPath $SourceExecutable -Destination $staged
            if ((Get-FileHash -LiteralPath $staged).Hash -ne (Get-FileHash -LiteralPath $SourceExecutable).Hash) { throw 'Copy verification failed.' }
            Move-Item -LiteralPath $staged -Destination $installedExecutable -Force
        }
        $installedScript = Join-Path $installDirectory 'install.ps1'
        if ($PSCommandPath -ne $installedScript) { Copy-Item -LiteralPath $PSCommandPath -Destination $installedScript -Force }
        Invoke-Statusbar $installedExecutable @('--install-startup')
        $task = $taskFolder.GetTask($taskName)
        $null = $task.Run($null)
        $deadline = (Get-Date).AddSeconds(25)
        $healthy = $false
        do {
            Start-Sleep -Milliseconds 500
            $runtimeFile = Join-Path $dataDirectory 'runtime.json'
            try { $runtime = Get-Content -LiteralPath $runtimeFile -Raw | ConvertFrom-Json } catch { continue }
            if ($runtime.ExecutablePath -ne $installedExecutable) { continue }
            $hostMinimized = $false
            if ($runtime.State -eq 'ATTACHING' -and $runtime.CodexProcessId -gt 0 -and -not $runtime.Error) {
                $hostProcess = Get-Process -Id $runtime.CodexProcessId -ErrorAction SilentlyContinue
                if ($hostProcess -and $hostProcess.MainWindowHandle -ne [IntPtr]::Zero) {
                    if (-not ('StatusbarInstallerNative' -as [type])) {
                        Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class StatusbarInstallerNative { [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h); }'
                    }
                    $hostMinimized = [StatusbarInstallerNative]::IsIconic($hostProcess.MainWindowHandle)
                }
            }
            if (-not (Test-InstalledRuntimeState $runtime.State $hostMinimized)) { continue }
            $live = Get-Process -Id $runtime.ProcessId -ErrorAction SilentlyContinue
            $healthy = $null -ne $live -and $live.Path -eq $installedExecutable -and $live.StartTime.ToUniversalTime() -eq ([DateTime]$runtime.ProcessStartedUtc).ToUniversalTime()
        } until ($healthy -or (Get-Date) -ge $deadline)
        if (-not $healthy) { throw "Scheduled launch failed to reach a ready state. See $dataDirectory\lifecycle.log" }
        if ($runtime.State -eq 'ATTACHING') { Write-Host 'Background process verified; Codex is minimized. Visible overlay acceptance waits for restore.' }
        Invoke-Statusbar $installedExecutable @('--startup-status')
        foreach ($support in @('LICENSE', 'LICENSE-codex-token-overlay', 'THIRD-PARTY-NOTICES.md', 'VERSION')) {
            $supportSource = Join-Path $PSScriptRoot $support
            $supportTarget = Join-Path $installDirectory $support
            if ((Test-Path -LiteralPath $supportSource) -and $supportSource -ne $supportTarget) {
                Copy-Item -LiteralPath $supportSource -Destination $supportTarget -Force
            }
        }
        $readmeSource = Join-Path $PSScriptRoot 'release\README.md'
        if (-not (Test-Path -LiteralPath $readmeSource)) { $readmeSource = Join-Path $PSScriptRoot 'README.md' }
        if ((Test-Path -LiteralPath $readmeSource) -and $readmeSource -ne (Join-Path $installDirectory 'README.md')) {
            Copy-Item -LiteralPath $readmeSource -Destination (Join-Path $installDirectory 'README.md') -Force
        }
        Write-Host "Stable $stableVersion installed: $installedExecutable"
        Write-Host "Running PID $($runtime.ProcessId); rollback copies: $backupDirectory"
    }
    catch {
        $failure = $_
        if ($staged -and (Test-Path -LiteralPath $staged)) { Remove-Item -LiteralPath $staged }
        Write-Warning 'Installation failed; restoring the previous binary, settings and startup registration.'
        try { Stop-Statusbar $SourceExecutable } catch { Write-Warning $_ }
        if ($hadBinary) { Copy-Item -LiteralPath (Join-Path $backupDirectory 'CodexStatusbar.exe') -Destination $installedExecutable -Force }
        elseif (Test-Path -LiteralPath $installedExecutable) { Remove-Item -LiteralPath $installedExecutable }
        try { $taskFolder.DeleteTask($taskName, 0) } catch { }
        if ($previousTask) { $null = $taskFolder.RegisterTask($taskName, $previousTask, 6, [Security.Principal.WindowsIdentity]::GetCurrent().User.Value, $null, 3, $null) }
        if ($previousRun) { Set-ItemProperty -LiteralPath $runKey -Name CodexStatusbar -Value $previousRun }
        else { Remove-ItemProperty -LiteralPath $runKey -Name CodexStatusbar -ErrorAction SilentlyContinue }
        if ($hadSettings) { Copy-Item -LiteralPath (Join-Path $backupDirectory 'settings.json') -Destination $settingsFile -Force }
        elseif (Test-Path -LiteralPath $settingsFile) { Remove-Item -LiteralPath $settingsFile }
        foreach ($oldExecutable in $priorProcess) {
            if (Test-Path -LiteralPath $oldExecutable) { Start-Process -FilePath $oldExecutable -ArgumentList '--background' -WindowStyle Hidden | Out-Null; break }
        }
        throw $failure
    }
}
finally {
    if ($ownsLock) { $installerLock.ReleaseMutex() }
    $installerLock.Dispose()
}
