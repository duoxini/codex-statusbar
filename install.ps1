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
function Test-InstalledRuntimeState([string]$State, [bool]$HostPlacementDeferred) {
    # Codex must be foreground and restored before top-bar placement can finish.
    # This accepts background readiness only; it never claims visible-overlay acceptance.
    return $State -in @('ACTIVE', 'WAITING_FOR_CODEX') -or ($State -eq 'ATTACHING' -and $HostPlacementDeferred)
}

function Test-HostPlacementDeferred([int]$CodexProcessId) {
    if (-not ('StatusbarInstallerNative' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class StatusbarInstallerNative
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr handle);

    public static uint ForegroundProcessId()
    {
        uint processId;
        GetWindowThreadProcessId(GetForegroundWindow(), out processId);
        return processId;
    }
}
'@
    }
    $foreground = [StatusbarInstallerNative]::ForegroundProcessId()
    if ($foreground -ne 0 -and $foreground -ne $CodexProcessId) { return $true }
    $process = Get-Process -Id $CodexProcessId -ErrorAction SilentlyContinue
    return $process -and $process.MainWindowHandle -ne [IntPtr]::Zero -and
        [StatusbarInstallerNative]::IsIconic($process.MainWindowHandle)
}

function Get-StartupPreference($SavedSettings) {
    # Match the application's first-run default. A configured choice must survive upgrades.
    return $SavedSettings.startupConfigured -ne $true -or $SavedSettings.startWithWindows -eq $true
}

function Get-InstallationBackupRoot([string]$DataDirectory) {
    $root = Join-Path $DataDirectory 'installation-backups'
    $directory = Get-Item -LiteralPath $root -Force -ErrorAction SilentlyContinue
    if ($directory.LinkType -ne 'Junction') { return $root }

    # Inno's RedirectionGuard may deny opening files through a user-created junction.
    # Keep the user-selected backup location by opening its direct local directory.
    $targets = @($directory.Target)
    if ($targets.Count -ne 1 -or $targets[0] -notmatch '^[a-zA-Z]:[\\/]') {
        throw "The installation backup junction must point to one absolute local directory: $root"
    }
    $target = Get-Item -LiteralPath $targets[0] -Force
    if (-not $target.PSIsContainer -or
        ($target.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.DriveInfo]::new($target.PSDrive.Root).DriveType -eq [IO.DriveType]::Network) {
        throw "The installation backup junction must point to one normal local directory: $root"
    }
    return $target.FullName
}

function Get-InstallerSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try {
            return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '')
        }
        finally { $algorithm.Dispose() }
    }
    finally { $stream.Dispose() }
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
        # The command updates its settings file, so use a temporary copy of the defaults while
        # removing the real task. Preserve every byte of the user's settings for a future install.
        $uninstallSettings = [IO.Path]::GetTempFileName()
        try {
            Invoke-Statusbar $SourceExecutable @('--uninstall-startup', '--settings', $uninstallSettings)
        }
        finally {
            Remove-Item -LiteralPath $uninstallSettings -ErrorAction SilentlyContinue
        }
        # Delete only the fixed installed executable; settings, logs and rollback copies remain.
        if ([IO.Path]::GetFullPath($installedExecutable) -ne [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\CodexStatusbar\CodexStatusbar.exe'))) { throw 'Unexpected uninstall target.' }
        Remove-Item -LiteralPath $installedExecutable
        Write-Host 'Uninstalled. User settings, logs and backups were preserved.'
        exit 0
    }
    $backupRoot = Get-InstallationBackupRoot $dataDirectory
    $backupDirectory = Join-Path $backupRoot (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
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
    $savedSettings = $null
    if ($hadSettings) {
        try { $savedSettings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json }
        catch { Write-Warning 'The saved settings could not be read; using the first-run startup default.' }
    }
    $startWithWindows = Get-StartupPreference $savedSettings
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
            if ((Get-InstallerSha256 $staged) -ne (Get-InstallerSha256 $SourceExecutable)) { throw 'Copy verification failed.' }
            Move-Item -LiteralPath $staged -Destination $installedExecutable -Force
        }
        if ($startWithWindows) {
            Invoke-Statusbar $installedExecutable @('--install-startup')
            $task = $taskFolder.GetTask($taskName)
            $null = $task.Run($null)
        }
        else {
            Invoke-Statusbar $installedExecutable @('--uninstall-startup')
            # Start this session without creating a logon task. The unscheduled launch also
            # clears the temporary recovery pause left by the old instance's graceful stop.
            $null = Start-Process -FilePath $installedExecutable -ArgumentList '--background' -WindowStyle Hidden
        }
        $deadline = (Get-Date).AddSeconds(25)
        $healthy = $false
        do {
            Start-Sleep -Milliseconds 500
            $runtimeFile = Join-Path $dataDirectory 'runtime.json'
            try { $runtime = Get-Content -LiteralPath $runtimeFile -Raw | ConvertFrom-Json } catch { continue }
            if ($runtime.ExecutablePath -ne $installedExecutable) { continue }
            $placementDeferred = $runtime.State -eq 'ATTACHING' -and $runtime.CodexProcessId -gt 0 -and
                -not $runtime.Error -and (Test-HostPlacementDeferred $runtime.CodexProcessId)
            if (-not (Test-InstalledRuntimeState $runtime.State $placementDeferred)) { continue }
            # Use the statusbar's native process identity check, including when the installer
            # is running in 32-bit Windows PowerShell and the installed process is x64.
            try { $checked = & $installedExecutable --runtime-status | ConvertFrom-Json } catch { continue }
            $healthy = $checked.Running -and $checked.Status.ProcessId -eq $runtime.ProcessId -and
                $checked.Status.ExecutablePath -eq $installedExecutable -and
                $checked.Status.Version -eq "$stableVersion.0" -and
                ($checked.Healthy -or ($checked.Status.State -eq 'ATTACHING' -and $placementDeferred))
        } until ($healthy -or (Get-Date) -ge $deadline)
        if (-not $healthy) { throw "The installed program failed to reach a ready state. See $dataDirectory\lifecycle.log" }
        if ($runtime.State -eq 'ATTACHING') { Write-Host 'Background process verified. The statusbar will attach when Codex is in the foreground.' }
        Invoke-Statusbar $installedExecutable @('--startup-status')
        $installedScript = Join-Path $installDirectory 'install.ps1'
        if ($PSCommandPath -ne $installedScript) { Copy-Item -LiteralPath $PSCommandPath -Destination $installedScript -Force }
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
