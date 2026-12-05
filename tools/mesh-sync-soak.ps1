#Requires -Version 5.1
<#
.SYNOPSIS
    Shared UI sync soak (M.ORCH-T2998): hammers the shared UI state from this node and a peer and checks they converge, run
    after run, until -GreenRuns runs in a row are green (or -MaxRuns runs have gone).

.DESCRIPTION
    Each run is -Rounds rounds. A round picks a writer at random (this node, or the peer through orchestrator node exec), writes a
    fresh value to one of -Keys soak keys under banner/ with orchestrator ui set, then polls the other node with ui get until it
    shows the value (at most -TimeoutMs), and runs mesh compare <peer> and mesh doctor. Each round prints its apply latency (the
    writer's ui set) and the reader's convergence time; each run prints one summary line with every node's p50/p95/max against
    the targets in docs/research/MESH_UI_SYNC.md: local apply under -LocalTargetMs, seen on the other node at p95 under
    -DirectP95Ms on a direct tailnet path or -DerpTargetMs through DERP. The path comes from tailscale ping unless -Path names it.

    Every time is measured on this machine's clock (no skew between nodes) and has that node's CLI overhead taken off: the median
    time of a ui get of a key with no value, measured at the start of each run. A convergence time is when the poll that saw the
    value ended, after the write ended, less the reader's overhead.

    Before each run both nodes must be on -Commit (mesh handshake; this checkout's HEAD by default). -NoChecks skips the handshake,
    mesh compare and mesh doctor and judges convergence alone.

    The keys it wrote are deleted (orchestrator ui delete) when it ends, however it ends. A shared store whose schema is behind
    (ui exits 3, naming setup-node) stops it at once with exit 3.

    Exit 0: -GreenRuns green runs in a row. 1: not reached within -MaxRuns. 2: a node couldn't be reached or isn't in a mesh.
    3: the shared store is unreachable or its schema is behind (run setup-node.ps1).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-sync-soak.ps1 -Peer omni -Rounds 20
#>
param(
    [string]$Peer = 'omni',
    [int]$Rounds = 20,
    [int]$GreenRuns = 2,
    [int]$MaxRuns = 10,
    [int]$Keys = 4,
    [int]$TimeoutMs = 10000,
    [int]$PollMs = 50,
    [double]$LocalTargetMs = 100,
    [double]$DirectP95Ms = 500,
    [double]$DerpTargetMs = 1000,
    [ValidateSet('Auto', 'Direct', 'Derp')]
    [string]$Path = 'Auto',
    [string]$Commit,
    [string]$Orchestrator = 'orchestrator',
    [int]$Seed,
    [switch]$NoChecks
)

function Get-Percentile([double[]]$Values, [double]$P) {
    if (-not $Values -or $Values.Count -eq 0) { return $null }
    $sorted = @($Values | Sort-Object)
    $rank = [Math]::Ceiling($P / 100 * $sorted.Count)
    $sorted[[Math]::Max(0, [Math]::Min($sorted.Count, $rank) - 1)]
}

function Get-TailscalePath([string]$PingText) {
    if ($PingText -match 'via DERP\(') { return 'Derp' }
    if ($PingText -match 'pong from .* via ') { return 'Direct' }
    $null
}

function Join-PsCommand([string[]]$Words) {
    ($Words | ForEach-Object { if ($_ -match '^[\w./:-]+$') { $_ } else { "'" + ($_ -replace "'", "''") + "'" } }) -join ' '
}

function Test-Shows([string]$Output, [string]$Value) {
    @($Output -split '\r?\n' | ForEach-Object { $_.Trim() }) -contains $Value
}

function Get-SoakKeys([string]$RunId, [int]$Count) {
    @(0..($Count - 1) | ForEach-Object { "banner/soak-$RunId-$_" })
}

function Get-UiFailure([int]$Exit, [string]$Output, [string]$Node) {
    switch ($Exit) {
        1 { "$Node isn't in a mesh (no mesh config; setup-node.ps1 makes it): $Output" }
        2 { "$Node refused the soak key: $Output" }
        3 { "$Node`: the shared store didn't answer or its schema is behind; run setup-node.ps1 and try again. $Output" }
        default { $null }
    }
}

function Get-NodeStats($RoundList, [string]$Node) {
    $local = @($RoundList | Where-Object { $_.Writer -eq $Node } | ForEach-Object { [double]$_.ApplyMs })
    $reads = @($RoundList | Where-Object { $_.Reader -eq $Node })
    $remote = @($reads | Where-Object { $null -ne $_.ConvergeMs } | ForEach-Object { [double]$_.ConvergeMs })
    [pscustomobject]@{
        Node = $Node
        LocalP50 = Get-Percentile $local 50; LocalP95 = Get-Percentile $local 95; LocalMax = ($local | Measure-Object -Maximum).Maximum
        RemoteP50 = Get-Percentile $remote 50; RemoteP95 = Get-Percentile $remote 95; RemoteMax = ($remote | Measure-Object -Maximum).Maximum
        Writes = $local.Count; Reads = $reads.Count; Missed = $reads.Count - $remote.Count
    }
}

function Get-RunVerdict($RoundList, [string[]]$Nodes, [string]$PathKind, [double]$LocalTarget, [double]$DirectTarget, [double]$DerpTarget) {
    $remoteTarget = if ($PathKind -eq 'Derp') { $DerpTarget } else { $DirectTarget }
    $reasons = @()
    $stats = @($Nodes | ForEach-Object { Get-NodeStats $RoundList $_ })
    foreach ($s in $stats) {
        if ($s.Missed -gt 0) { $reasons += "$($s.Node) never saw $($s.Missed) write(s)" }
        if ($null -ne $s.LocalP95 -and $s.LocalP95 -ge $LocalTarget) { $reasons += "$($s.Node) local p95 $([int]$s.LocalP95) ms >= $LocalTarget" }
        if ($null -ne $s.RemoteP95 -and $s.RemoteP95 -ge $remoteTarget) { $reasons += "$($s.Node) convergence p95 $([int]$s.RemoteP95) ms >= $remoteTarget ($PathKind)" }
    }
    $differ = @($RoundList | Where-Object { $null -ne $_.Compare -and $_.Compare -ne 0 }).Count
    if ($differ) { $reasons += "mesh compare differed or failed in $differ round(s)" }
    $doctor = @($RoundList | Where-Object { $_.Doctor -eq 2 }).Count
    if ($doctor) { $reasons += "mesh doctor failed in $doctor round(s)" }
    [pscustomobject]@{ Green = $reasons.Count -eq 0; Reasons = $reasons; Stats = $stats; RemoteTarget = $remoteTarget }
}

function Format-Ms($Ms) { if ($null -eq $Ms) { '-' } else { "$([int][Math]::Round($Ms))" } }

function Format-RunSummary([int]$Run, $Verdict, [int]$RoundCount, [string]$PathKind, [double]$LocalTarget) {
    $nodes = ($Verdict.Stats | ForEach-Object {
            "$($_.Node) local p50/p95/max $(Format-Ms $_.LocalP50)/$(Format-Ms $_.LocalP95)/$(Format-Ms $_.LocalMax) ms (<$LocalTarget), " +
            "seen p50/p95/max $(Format-Ms $_.RemoteP50)/$(Format-Ms $_.RemoteP95)/$(Format-Ms $_.RemoteMax) ms (<$($Verdict.RemoteTarget))"
        }) -join '; '
    $state = if ($Verdict.Green) { 'GREEN' } else { 'RED: ' + ($Verdict.Reasons -join ', ') }
    "run $Run $state | $RoundCount rounds, path $($PathKind.ToLowerInvariant()) | $nodes"
}

if ($MyInvocation.InvocationName -eq '.') { return }
$here = $env:COMPUTERNAME.ToLowerInvariant()
$random = if ($PSBoundParameters.ContainsKey('Seed')) { New-Object System.Random $Seed } else { New-Object System.Random }
$runId = '{0:yyyyMMddHHmmss}{1:x4}' -f (Get-Date), $random.Next(65536)
$soakKeys = Get-SoakKeys $runId $Keys
$written = @{}
if (-not $Commit -and -not $NoChecks) { $Commit = (& git -C (Join-Path $PSScriptRoot '..') rev-parse HEAD).Trim() }

function Invoke-Orch([string]$Node, [string[]]$Words) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $out = if ($Node -eq $here) { & $Orchestrator @Words 2>&1 }
    else { & $Orchestrator node exec $Node -- (Join-PsCommand (@('orchestrator') + $Words)) 2>&1 }
    $watch.Stop()
    [pscustomobject]@{ Exit = $LASTEXITCODE; Output = (($out | ForEach-Object { "$_" }) -join "`n").Trim(); Ms = $watch.Elapsed.TotalMilliseconds }
}

function Stop-Soak([int]$Code, [string]$Why) { Write-Host $Why -ForegroundColor Red; exit $Code }

function Measure-Overhead([string]$Node) {
    $times = foreach ($i in 1..3) {
        $r = Invoke-Orch $Node @('ui', 'get', "banner/soak-$runId-baseline")
        if ($r.Exit -ne 4) {
            $why = Get-UiFailure $r.Exit $r.Output $Node
            if ($r.Exit -eq 3) { Stop-Soak 3 $why }
            Stop-Soak 2 $(if ($why) { $why } else { "$Node couldn't be read (exit $($r.Exit)): $($r.Output)" })
        }
        $r.Ms
    }
    Get-Percentile $times 50
}

$green = 0
try {
    for ($run = 1; $run -le $MaxRuns -and $green -lt $GreenRuns; $run++) {
        $overhead = @{ $here = Measure-Overhead $here; $Peer = Measure-Overhead $Peer }
        $pathKind = if ($Path -ne 'Auto') { $Path } else {
            $kind = Get-TailscalePath ((& tailscale ping -c 1 $Peer 2>&1 | ForEach-Object { "$_" }) -join "`n")
            if ($kind) { $kind } else { 'Derp' }
        }
        if (-not $NoChecks) {
            foreach ($target in @('--here', $Peer)) {
                $h = Invoke-Orch $here @('mesh', 'handshake', $target, '--app', 'MindAttic.Orchestrator', '--commit', $Commit)
                if ($h.Exit -ne 0) { Stop-Soak 2 "mesh handshake $target failed (exit $($h.Exit)): $($h.Output)" }
            }
        }
        $roundList = @()
        for ($round = 1; $round -le $Rounds; $round++) {
            $writer = if ($random.Next(2) -eq 0) { $here } else { $Peer }
            $reader = if ($writer -eq $here) { $Peer } else { $here }
            $key = $soakKeys[$random.Next($soakKeys.Count)]
            $value = "soak $runId run $run round $round by $writer"
            $set = Invoke-Orch $writer @('ui', 'set', $key, $value, '--string')
            $written[$key] = $true
            if ($set.Exit -ne 0) {
                $why = Get-UiFailure $set.Exit $set.Output $writer
                Stop-Soak $(if ($set.Exit -eq 3) { 3 } else { 2 }) $(if ($why) { $why } else { "ui set on $writer failed (exit $($set.Exit)): $($set.Output)" })
            }
            $applyMs = [Math]::Max(0, $set.Ms - $overhead[$writer])
            $since = [Diagnostics.Stopwatch]::StartNew()
            $convergeMs = $null
            while ($since.Elapsed.TotalMilliseconds -lt $TimeoutMs) {
                $get = Invoke-Orch $reader @('ui', 'get', $key)
                if ($get.Exit -eq 0 -and (Test-Shows $get.Output $value)) { $convergeMs = [Math]::Max(0, $since.Elapsed.TotalMilliseconds - $overhead[$reader]); break }
                if ($get.Exit -eq 3) { Stop-Soak 3 (Get-UiFailure 3 $get.Output $reader) }
                Start-Sleep -Milliseconds $PollMs
            }
            $compare = $null; $doctor = $null
            if (-not $NoChecks) {
                $compare = (Invoke-Orch $here @('mesh', 'compare', $Peer, '--json')).Exit
                $doctor = (Invoke-Orch $here @('mesh', 'doctor')).Exit
            }
            $roundList += [pscustomobject]@{ Writer = $writer; Reader = $reader; Key = $key; ApplyMs = $applyMs; ConvergeMs = $convergeMs; Compare = $compare; Doctor = $doctor }
            $checks = if ($NoChecks) { '' } else { ", compare $(if ($compare -eq 0) { 'match' } else { "exit $compare" }), doctor exit $doctor" }
            $seen = if ($null -eq $convergeMs) { "never saw it within $TimeoutMs ms" } else { "saw it in $(Format-Ms $convergeMs) ms" }
            Write-Host "run $run round $round`: $writer wrote $key, apply $(Format-Ms $applyMs) ms; $reader $seen$checks"
        }
        $verdict = Get-RunVerdict $roundList @($here, $Peer) $pathKind $LocalTargetMs $DirectP95Ms $DerpTargetMs
        Write-Host (Format-RunSummary $run $verdict $Rounds $pathKind $LocalTargetMs) -ForegroundColor $(if ($verdict.Green) { 'Green' } else { 'Yellow' })
        $green = if ($verdict.Green) { $green + 1 } else { 0 }
    }
}
finally {
    foreach ($key in $written.Keys) {
        $d = Invoke-Orch $here @('ui', 'delete', $key)
        if ($d.Exit -ne 0) { Write-Host "couldn't delete $key (exit $($d.Exit)): $($d.Output)" -ForegroundColor Red }
    }
}
if ($green -ge $GreenRuns) { Write-Host "$GreenRuns green runs in a row." -ForegroundColor Green; exit 0 }
Write-Host "No $GreenRuns green runs in a row within $MaxRuns runs." -ForegroundColor Red
exit 1
