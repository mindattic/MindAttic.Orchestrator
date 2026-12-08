#Requires -Version 5.1
<#
.SYNOPSIS
    Fails when a commit after the WPF freeze adds a .cs or .xaml file to a frozen WPF project (M.ORCH-T3862).

.DESCRIPTION
    The WPF projects are frozen (AGENTS.md, M.ORCH-T3807): src\MindAttic.Orchestrator.Wpf, src\MindAttic.Orchestrator.Term.Wpf and
    src\MindAttic.Orchestrator.TermViewer take fixes, the delegations to Core models that the dashboard-model feature makes
    (M.ORCH-T3594) and removals; every new window, view model, panel or feature goes to Electron. Changes to files that already exist
    pass. A new .cs or .xaml file under the three projects, in the range <freeze commit>..HEAD, fails with exit 1 and names the files.
    run.ps1 calls it before it builds.

.PARAMETER Repo
    The checkout to check; defaults to the one this script sits in.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot))

$FreezeCommit = '5c284e4ec7fd491d307cbcd281cb524a749dd35e'
$frozen = 'src/MindAttic.Orchestrator.Wpf', 'src/MindAttic.Orchestrator.Term.Wpf', 'src/MindAttic.Orchestrator.TermViewer'

& git -C $Repo cat-file -e "$FreezeCommit^{commit}" 2>$null
if ($LASTEXITCODE -ne 0) { throw "The freeze commit $FreezeCommit isn't in $Repo; fetch it." }

$added = @(& git -C $Repo diff --no-renames --diff-filter=A --name-only "$FreezeCommit..HEAD" -- $frozen |
    Where-Object { $_ -match '\.(cs|xaml)$' -and $_ -notmatch '(^|/)(obj|bin)/' })

if ($added.Count) {
    Write-Host "WPF is frozen (AGENTS.md, M.ORCH-T3807): $($added.Count) new file(s) since $($FreezeCommit.Substring(0, 8)):" -ForegroundColor Red
    $added | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'Build it in Electron instead.' -ForegroundColor Red
    exit 1
}
Write-Host "WPF freeze holds: no .cs or .xaml file added to the three WPF projects since $($FreezeCommit.Substring(0, 8))." -ForegroundColor Green
exit 0
