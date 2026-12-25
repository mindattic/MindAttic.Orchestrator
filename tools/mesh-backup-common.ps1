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

# How this node reaches its peers, the setting mesh.transport (gateway.meshTransport): tailscale (also when unset), mindattic or
# both. A node that forbids Tailscale (gateway.meshForbidTailscale) is on mindattic whatever it says.
function Get-MeshTransport($Saved = (Get-MeshSavedSettings)) {
    if ($Saved -and $Saved.gateway -and $Saved.gateway.meshForbidTailscale -eq $true) { return 'mindattic' }
    $value = if ($Saved -and $Saved.gateway) { "$($Saved.gateway.meshTransport)".Trim() } else { '' }
    if ($value -in 'mindattic', 'mindattic-transport', 'transport') { 'mindattic' } elseif ($value -eq 'both') { 'both' } else { 'tailscale' }
}

# The orchestrator CLI: the one on PATH, else the installed one.
function Get-MeshOrchestrator {
    $found = (Get-Command orchestrator -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if ($found) { return $found }
    $paths = Get-MeshPathsScript
    $release = if (Test-Path $paths) { . $paths; Get-MindAtticRelease } elseif ($env:MINDATTIC_RELEASE) { $env:MINDATTIC_RELEASE } else { 'R:\Apps' }
    Join-Path $release 'MindAttic.Orchestrator\Cli\orchestrator.exe'
}

# Runs the orchestrator CLI hidden with $Arguments (one command line, quoted by the caller), killed with its children after
# $TimeoutSeconds: its exit code (-1 when killed or not started) and its output on one line.
function Invoke-MeshOrchestrator([string]$Arguments, [int]$TimeoutSeconds) {
    $start = New-Object System.Diagnostics.ProcessStartInfo (Get-MeshOrchestrator), $Arguments
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.EnvironmentVariables['NO_COLOR'] = '1'
    try { $p = [System.Diagnostics.Process]::Start($start) }
    catch { return [pscustomobject]@{ Exit = -1; Output = "the orchestrator CLI didn't start: $($_.Exception.Message)" } }
    $out = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
        & "$env:SystemRoot\System32\taskkill.exe" /PID $p.Id /T /F 2>$null | Out-Null
        return [pscustomobject]@{ Exit = -1; Output = "no answer in $TimeoutSeconds s" }
    }
    [pscustomobject]@{ Exit = $p.ExitCode; Output = (($out.Result + ' ' + $err.Result) -replace '\s+', ' ').Trim() }
}

# Whether the shared databases are on this machine: its database.json names this computer, or the server's address is this
# machine's (as setup-node.ps1 -ServerKind Windows decides, Test-ServerIsHere). On mesh.transport mindattic Tailscale isn't asked:
# the address is looked for on this machine's network adapters. Never a loopback address, which is a tunnel to the server.
function Test-MeshHostIsHere($Config = (Get-MeshDatabaseJson)) {
    if (-not $Config) { return $false }
    if (-not $Config.Server) { return Test-MeshSqlIsLocal $Config }
    if ($Config.Server -ieq $env:COMPUTERNAME) { return $true }
    if ((Get-MeshTransport) -eq 'mindattic') {
        $local = [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
            ForEach-Object { $_.GetIPProperties().UnicastAddresses } | ForEach-Object { $_.Address } |
            Where-Object { -not [System.Net.IPAddress]::IsLoopback($_) } | ForEach-Object { $_.ToString() }
        return [bool]($Config.ServerAddress -and @($local) -contains $Config.ServerAddress)
    }
    if (-not (Test-Path $MeshTailscale)) { return $false }
    $here = @(& $MeshTailscale ip -4 2>$null) | Select-Object -First 1
    $address = if ($Config.ServerAddress) { $Config.ServerAddress } else { @(& $MeshTailscale ip -4 $Config.Server 2>$null) | Select-Object -First 1 }
    [bool]($here -and $address -and $address -eq $here)
}

# Whether database.json's connection is this machine's own SQL Server on its own port; setup-node.ps1 then drops the Server
# and ServerAddress labels. Another port on 127.0.0.1 is a tunnel to another machine.
function Test-MeshSqlIsLocal($Config) {
    if (-not $Config.SqlServer) { return $false }
    try { $source = (New-Object System.Data.SqlClient.SqlConnectionStringBuilder $Config.SqlServer).DataSource } catch { return $false }
    $name, $port = ($source -replace '^tcp:', '') -split ','
    if ($port -and $port.Trim() -ne '1433') { return $false }
    @('localhost', '127.0.0.1', '::1', '.', '(local)', $env:COMPUTERNAME) -contains ($name -replace '\\.*$', '')
}

# Whether the shared databases are on a Windows node rather than the Linux server $LinuxServer: database.json names another
# server. A node with no database.json is taken to use the Linux server.
function Test-MeshWindowsSource([string]$LinuxServer, $Config = (Get-MeshDatabaseJson)) {
    if (-not $Config) { return $false }
    if (-not $Config.Server) { return Test-MeshSqlIsLocal $Config }
    $Config.Server -ine $LinuxServer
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
