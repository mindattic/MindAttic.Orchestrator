<#
.SYNOPSIS
  Fails when anything but the daemon starts or stops a CLI (M.ORCH-T5047, docs/SERVICES.md section 1a).

.DESCRIPTION
  Only the daemon starts or stops a CLI's CliHost: UiHost and the Electron app ask it through the Engine API's
  engine.cli.start. This scans the C# and TypeScript under src\ for every way to start one (TermLauncher.Start or
  StartElevated, NewCli.StartHere or StartPane, a process start naming CliHost or claude) and fails when one sits outside
  the files below, each of which runs in the daemon (or is a claude auth sign-in, not a CLI session).
  UiHost, the Gateway and the Electron app may start none at all. TermLauncher itself also refuses to start a host inside
  UiHost or the Gateway (CliStarters.Check), so this is the build-time half of one rule. run.ps1 runs it before it builds.

.PARAMETER Repo
  The checkout to scan; this script's repo by default.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot))

$ErrorActionPreference = 'Stop'
$src = Join-Path $Repo 'src'

# Files whose CLI starts run in the daemon (or the orchestrator CLI, marked), relative to src\.
$allowed = @(
    'MindAttic.SideBar.Core\Sessions\TermLauncher.cs'          # the one launcher, guarded by CliStarters.Check
    'MindAttic.SideBar.Core\Sessions\CliStarters.cs'           # the guard
    'MindAttic.SideBar.Core\Engine\EngineCliOwner.cs'          # engine.cli.start and stop, in the daemon
    'MindAttic.SideBar.Core\Engine\EngineSignIns.cs'          # engine.logins.signIn, in the daemon
    'MindAttic.SideBar.Core\Sessions\CliHostKill.cs'          # the one stop, called by EngineCliOwner
    'MindAttic.SideBar.Core\Ui\Dashboard\NewCli.cs'            # StartHere and StartPane, called by EngineCliOwner only
    'MindAttic.SideBar.Core\Scheduling\Dispatcher.cs'          # /allocate dispatch, in the daemon
    'MindAttic.SideBar.Core\Foreman\ForemanParking.cs'         # a parked CLI's resume (M.ORCH-T5558), in the daemon
    'MindAttic.SideBar.Core\Chats\ChatRafts.cs'                # the life rafts after a UiHost crash, in the daemon
    'MindAttic.SideBar.Core\Sessions\TermRelaunch.cs'          # relaunches, in the daemon
    'MindAttic.SideBar.Core\Sessions\CliLaunchSpec.cs'         # builds a spec, starts nothing
    'MindAttic.SideBar.Core\Budget\AccountSwitch.cs'           # claude auth login: a sign-in, not a CLI session
    'MindAttic.SideBar.Core\Sessions\LoginTokens.cs'           # claude auth status and setup-token: a sign-in, not a CLI session
)
# Projects that must start none, whatever the file.
$forbidden = @('MindAttic.SideBar.UiHost', 'MindAttic.SideBar.Gateway', 'MindAttic.SideBar.Electron')

$patterns = @(
    'TermLauncher\.Start(Elevated)?\s*\(',
    'NewCli\.Start(Here|Pane)\s*\(',
    'CliHostKill\.Kill\s*\(',
    '(Process\.Start|ProcessStartInfo|spawn)\s*\([^)]*(CliHost|claude)'
)

$bad = @()
Get-ChildItem -LiteralPath $src -Recurse -File -Include *.cs, *.ts, *.tsx |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|node_modules|dist|out)\\' -and $_.FullName -notmatch '\\[^\\]*Tests?[^\\]*\\' } |
    ForEach-Object {
        $relative = $_.FullName.Substring($src.Length + 1)
        $project = $relative.Split('\')[0]
        $isForbidden = $forbidden -contains $project
        if (-not $isForbidden -and $allowed -contains $relative) { return }
        $hits = Select-String -LiteralPath $_.FullName -Pattern $patterns |
            Where-Object { $_.Line -notmatch '^\s*(///|//|\*|/\*)' }
        foreach ($hit in $hits) { $bad += "  $relative($($hit.LineNumber)): $($hit.Line.Trim())" }
    }

if ($bad.Count) {
    Write-Host 'Only the daemon starts a CLI (M.ORCH-T5047): ask it through engine.cli.start (EngineDirect.StartCli) instead of:' -ForegroundColor Red
    $bad | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    exit 1
}
Write-Host 'CLI starters: only the daemon starts CLIs.' -ForegroundColor Green
exit 0
