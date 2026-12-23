#Requires -Version 5.1
# Shared by mesh-backup-log.ps1, mesh-backup-pull.ps1 and mesh-restore-test.ps1 (M.ORCH-T2720): where the shared databases
# live, and the Windows host's backup folder. Dot-source it; it defines functions only.

$MeshTailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
$MeshSettingsFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Orchestrator\settings.json'

# This machine's mesh connection (%APPDATA%\MindAttic\Mesh\database.json: Machine, Server, ServerAddress), or $null.
function Get-MeshDatabaseJson {
    try { Get-Content (Join-Path $env:APPDATA 'MindAttic\Mesh\database.json') -Raw -EA Stop | ConvertFrom-Json } catch { $null }
}

# The Orchestrator's settings.json (the Vault settings as it writes them), or $null.
function Get-MeshSavedSettings {
    try { Get-Content $MeshSettingsFile -Raw -EA Stop | ConvertFrom-Json } catch { $null }
}

# Whether the shared databases are on this machine: its database.json names this computer, or the server's tailnet address is
# this machine's (as setup-node.ps1 -ServerKind Windows decides, Test-ServerIsHere).
function Test-MeshHostIsHere($Config = (Get-MeshDatabaseJson)) {
    if (-not $Config -or -not $Config.Server) { return $false }
    if ($Config.Server -ieq $env:COMPUTERNAME) { return $true }
    if (-not (Test-Path $MeshTailscale)) { return $false }
    $here = @(& $MeshTailscale ip -4 2>$null) | Select-Object -First 1
    $address = if ($Config.ServerAddress) { $Config.ServerAddress } else { @(& $MeshTailscale ip -4 $Config.Server 2>$null) | Select-Object -First 1 }
    [bool]($here -and $address -and $address -eq $here)
}

# Whether the shared databases are on a Windows node rather than the Linux server $LinuxServer: database.json names another
# server. A node with no database.json is taken to use the Linux server.
function Test-MeshWindowsSource([string]$LinuxServer, $Config = (Get-MeshDatabaseJson)) {
    [bool]($Config -and $Config.Server -and $Config.Server -ine $LinuxServer)
}

# The workspace's shared\paths.ps1: MindAttic.Agency's, else the older mindattic-agent-standard copy's (which may be missing too).
function Get-MeshPathsScript {
    $paths = Join-Path $PSScriptRoot '..\..\MindAttic.Agency\shared\paths.ps1'
    if (Test-Path $paths) { $paths } else { Join-Path $PSScriptRoot '..\..\mindattic-agent-standard\shared\paths.ps1' }
}

# The Windows host's backup folder: the Vault setting MeshHostBackupFolder, else Backup\MindAttic\mesh-host under the Temp folder.
function Get-MeshHostBackupFolder {
    $saved = Get-MeshSavedSettings
    if ($saved -and $saved.meshHostBackupFolder -is [string] -and $saved.meshHostBackupFolder.Trim()) { return $saved.meshHostBackupFolder.Trim() }
    $paths = Get-MeshPathsScript
    $temp = if (Test-Path $paths) { . $paths; Get-MindAtticTemp } elseif ($env:MINDATTIC_TEMP) { $env:MINDATTIC_TEMP } else { 'R:\' }
    Join-Path $temp 'Backup\MindAttic\mesh-host'
}
