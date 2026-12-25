#Requires -Version 5.1
# Starts the Orchestrator's dashboard and daemon where the signed-in user sees them (M.ORCH-T2817), dot-sourced by run.ps1.
# Over SSH (a mesh deploy) everything runs in session 0, the services' session: a dashboard started there is never seen, and a daemon
# (with the gateway it supervises) started there runs beside, not instead of, the user's own. From session 0 each process goes
# through a one-shot scheduled task for this same user with LogonType Interactive, which needs no password and runs in the user's
# desktop session; the task is removed once the process is up. With nobody signed in, the task waits for the next logon instead.

$InteractiveTaskPrefix = 'MindAttic.Orchestrator.Start.'

function Test-SessionZero { [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0 }

function Get-CurrentUserName { [Security.Principal.WindowsIdentity]::GetCurrent().Name }

# The desktop session this user is signed in to (their explorer.exe's), or $null when they aren't signed in anywhere.
function Get-InteractiveUserSession {
    $me = Get-CurrentUserName
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -gt 0 })) {
        $owner = Invoke-CimMethod -InputObject $p -MethodName GetOwner -ErrorAction SilentlyContinue
        if ($owner -and $owner.ReturnValue -eq 0 -and "$($owner.Domain)\$($owner.User)" -ieq $me) { return [int]$p.SessionId }
    }
    return $null
}

# The running processes named $Name (no .exe), as Win32_Process rows (they carry SessionId and ExecutablePath across sessions).
function Get-AppProcesses([string]$Name) {
    @(Get-CimInstance Win32_Process -Filter "Name='$Name.exe'" -ErrorAction SilentlyContinue)
}

# The dashboard's running processes under any of its names: MindAttic.Orchestrator.Wpf, MindAttic.Orchestrator.Desktop on a node
# not yet migrated (M.ORCH-T3635), or an old install's MindAttic.Orchestrator.
function Get-DashboardProcesses {
    @(@(Get-AppProcesses 'MindAttic.Orchestrator.Wpf') + @(Get-AppProcesses 'MindAttic.Orchestrator.Desktop') + @(Get-AppProcesses 'MindAttic.Orchestrator'))
}

# Whether a dashboard runs in a desktop session.
function Test-DashboardUp {
    @(Get-DashboardProcesses | Where-Object { $_.SessionId -gt 0 }).Count -gt 0
}

# Waits up to $Seconds for a dashboard to run in a desktop session (an installer that restarts it takes a moment).
function Wait-DashboardUp([int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while (-not (Test-DashboardUp)) {
        if ((Get-Date) -ge $deadline) { return $false }
        Start-Sleep -Milliseconds 500
    }
    return $true
}

# Starts $Path (with $Arguments) in this user's desktop session through a one-shot Interactive scheduled task, waits up to
# $WaitSeconds for it to appear there and removes the task. Signed in nowhere: the task stays, set to run at the next logon, and
# says so. Returns whether it started now.
function Start-Interactive([string]$Path, [string]$Arguments, [int]$WaitSeconds = 20) {
    $exeName = [IO.Path]::GetFileNameWithoutExtension($Path)
    $me = Get-CurrentUserName
    $spec = @{ Execute = $Path; WorkingDirectory = (Split-Path -Parent $Path) }
    if ($Arguments) { $spec.Argument = $Arguments }
    $action = New-ScheduledTaskAction @spec
    $principal = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
    $session = Get-InteractiveUserSession
    if ($null -eq $session) {
        $name = "$InteractiveTaskPrefix$exeName.AtLogon"
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $me
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Trigger $trigger -Force | Out-Null
        Write-Host "Nobody is signed in to $env:COMPUTERNAME as $me, so $exeName starts at the next logon (scheduled task \$name, removed by the next redeploy)." -ForegroundColor Yellow
        return $false
    }
    $name = "$InteractiveTaskPrefix$exeName.$PID"
    $since = Get-Date
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    try {
        Start-ScheduledTask -TaskName $name
        $deadline = (Get-Date).AddSeconds($WaitSeconds)
        do {
            Start-Sleep -Milliseconds 500
            $up = @(Get-AppProcesses $exeName | Where-Object { $_.SessionId -eq $session -and $_.CreationDate -ge $since.AddSeconds(-2) })
        } while ($up.Count -eq 0 -and (Get-Date) -lt $deadline)
    } finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue }
    if ($up.Count -eq 0) { Write-Host "Started $exeName in session $session through a scheduled task, but it didn't appear there within ${WaitSeconds}s." -ForegroundColor Yellow; return $false }
    Write-Host "Started $exeName in $me's desktop session ($session)." -ForegroundColor Green
    return $true
}

# Starts the daemon through its owner, Scheduler's logon job (M.ORCH-T4999, docs/SERVICES.md section 1b), which runs it in this
# user's desktop session. $true when a daemon came up there, or when nobody is signed in and the job starts it at the next logon;
# $false when there is no such job, it is disabled, or it brought none up, and the caller starts the daemon itself.
function Start-DaemonByOwner([int]$WaitSeconds = 30) {
    $task = Get-ScheduledTask -TaskPath '\MindAttic\Scheduler\' -TaskName 'Orchestrator.Daemon' -ErrorAction SilentlyContinue
    if ($null -eq $task -or $task.State -eq 'Disabled') { return $false }
    if ($null -eq (Get-InteractiveUserSession)) { Write-Host 'Nobody is signed in: Scheduler''s Orchestrator.Daemon job starts the daemon at the next logon.' -ForegroundColor Yellow; return $true }
    try { $task | Start-ScheduledTask -ErrorAction Stop }
    catch { Write-Host "Scheduler's Orchestrator.Daemon job didn't start: $($_.Exception.Message)" -ForegroundColor Yellow; return $false }
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Get-AppProcesses 'MindAttic.Orchestrator.Daemon' | Where-Object { $_.SessionId -gt 0 }) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

# Removes the at-logon start tasks an earlier redeploy left while nobody was signed in, once someone is.
function Remove-AtLogonStarts {
    if ($null -eq (Get-InteractiveUserSession)) { return }
    Get-ScheduledTask -TaskName "$InteractiveTaskPrefix*.AtLogon" -ErrorAction SilentlyContinue |
        ForEach-Object { Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false -ErrorAction SilentlyContinue }
}

# Stops what an earlier remote run left in session 0: the dashboard, the daemon (first, so it doesn't restart its gateway), the
# gateway, TermViewers and test hosts. Never a CliHost: a CLI may be running in it.
function Stop-SessionZeroLeftovers {
    foreach ($name in 'MindAttic.Orchestrator.Daemon', 'MindAttic.Orchestrator.Wpf', 'MindAttic.Orchestrator.Desktop', 'MindAttic.Orchestrator',
            'MindAttic.Orchestrator.Gateway', 'MindAttic.Orchestrator.TermViewer', 'testhost') {
        foreach ($p in @(Get-AppProcesses $name | Where-Object { $_.SessionId -eq 0 -and $_.ProcessId -ne $PID })) {
            try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; Write-Host "Stopped $name ($($p.ProcessId)) left in session 0." -ForegroundColor Cyan }
            catch { Write-Host "Couldn't stop $name ($($p.ProcessId)) in session 0: $($_.Exception.Message)" -ForegroundColor Yellow }
        }
    }
}

# After a deploy from session 0: clears session 0, starts the daemon and the dashboard in the user's session when they aren't
# running there, then checks one daemon and one gateway are left. $InstallDir holds the dashboard and daemon exes.
function Repair-InteractiveApps([string]$InstallDir, [int]$GatewayWaitSeconds = 30) {
    Write-Host 'Running in session 0 (over SSH): starting the Orchestrator in the signed-in user''s desktop session (M.ORCH-T2817)...' -ForegroundColor Cyan
    Stop-SessionZeroLeftovers
    Remove-AtLogonStarts
    $dashboardExe = Join-Path $InstallDir 'MindAttic.Orchestrator.Wpf.exe'
    $daemonExe = Join-Path $InstallDir 'MindAttic.Orchestrator.Daemon.exe'
    if (-not (Test-Path -LiteralPath $daemonExe)) { $daemonExe = $dashboardExe }
    if (-not (Get-AppProcesses 'MindAttic.Orchestrator.Daemon' | Where-Object { $_.SessionId -gt 0 }) -and (Test-Path -LiteralPath $daemonExe)) {
        if (-not (Start-DaemonByOwner)) { $null = Start-Interactive $daemonExe '--daemon' }
    }
    # M.ORCH-T4830: the frontend a remote deploy opens is Electron, the reference UI; the old WPF dashboard only when Electron
    # isn't installed. Before this the old WPF always opened, so a node showed the OLD icon with the new frontends installed.
    # M.ORCH-T4972: the Electron app is SideBar's, in <Release folder>\MindAttic.SideBar\Electron beside the engine's install (M.ORCH-T4950).
    $electronExe = Join-Path (Split-Path -Parent $InstallDir) 'MindAttic.SideBar\Electron\MindAttic.SideBar.Electron.exe'
    if (Test-Path -LiteralPath $electronExe) {
        if (-not (Get-AppProcesses 'MindAttic.SideBar.Electron' | Where-Object { $_.SessionId -gt 0 })) { $null = Start-Interactive $electronExe }
    } elseif (-not (Test-DashboardUp) -and (Test-Path -LiteralPath $dashboardExe)) {
        $null = Start-Interactive $dashboardExe
    }
    if ($null -eq (Get-InteractiveUserSession)) { return }
    $daemons = @(Get-AppProcesses 'MindAttic.Orchestrator.Daemon')
    if ($daemons.Count -gt 1) {
        $keep = $daemons | Sort-Object CreationDate | Select-Object -First 1
        foreach ($d in $daemons | Where-Object { $_.ProcessId -ne $keep.ProcessId }) {
            try { Stop-Process -Id $d.ProcessId -Force -ErrorAction Stop; Write-Host "Stopped a second daemon ($($d.ProcessId), session $($d.SessionId))." -ForegroundColor Cyan } catch { }
        }
    }
    $deadline = (Get-Date).AddSeconds($GatewayWaitSeconds)
    while (@(Get-AppProcesses 'MindAttic.Orchestrator.Gateway').Count -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
    $gateways = @(Get-AppProcesses 'MindAttic.Orchestrator.Gateway' | Sort-Object CreationDate -Descending)
    foreach ($g in $gateways | Select-Object -Skip 1) {
        try { Stop-Process -Id $g.ProcessId -Force -ErrorAction Stop; Write-Host "Stopped a second gateway ($($g.ProcessId), session $($g.SessionId))." -ForegroundColor Cyan } catch { }
    }
    $daemons = @(Get-AppProcesses 'MindAttic.Orchestrator.Daemon')
    $gateways = @(Get-AppProcesses 'MindAttic.Orchestrator.Gateway')
    $dashboards = @(@(Get-DashboardProcesses) + @(Get-AppProcesses 'MindAttic.SideBar.Electron' | Select-Object -First 1) | Where-Object { $_.SessionId -gt 0 })
    $color = if ($daemons.Count -eq 1 -and $gateways.Count -eq 1 -and $dashboards.Count -ge 1) { 'Green' } else { 'Yellow' }
    Write-Host ("Now running: {0} daemon(s), {1} gateway(s), {2} dashboard(s) in a desktop session (sessions {3})." -f $daemons.Count, $gateways.Count, $dashboards.Count,
        ((@($daemons) + @($gateways) + @($dashboards) | ForEach-Object { $_.SessionId } | Sort-Object -Unique) -join ', ')) -ForegroundColor $color
}
