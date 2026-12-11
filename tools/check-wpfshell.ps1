#Requires -Version 5.1
<#
.SYNOPSIS
    Fails when the WPF shell reaches past UiHost's protocol into the Orchestrator's own projects (M.ORCH-T4534).

.DESCRIPTION
    The WPF shell is a thin frontend like Electron, Tauri and MAUI (AGENTS.md, M.ORCH-T4333): it references none of
    MindAttic.Orchestrator.Wpf, Term.Wpf, Core, Daemon, Gateway or Term. Fails with exit 1, naming each, when the shell's
    project closure (its ProjectReferences, followed through every project they reference) holds one of them, or when a .cs
    file of a project in that closure names one of their namespaces. run.ps1 calls it before it builds.

.PARAMETER Repo
    The checkout to check; defaults to the one this script sits in.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot),
    # M.ORCH-T4186: another thin frontend's project and name (tools\check-maui.ps1 passes the MAUI app's).
    [string]$Project = '',
    [string]$Label = 'The WPF shell')

$shell = if ($Project) { $Project } else { Join-Path $Repo 'src\MindAttic.Orchestrator.WpfShell\MindAttic.Orchestrator.WpfShell.csproj' }
$forbidden = 'Wpf', 'Term.Wpf', 'Core', 'Daemon', 'Gateway', 'Term' | ForEach-Object { "MindAttic.Orchestrator.$_" }
$namespace = 'MindAttic\.Orchestrator\.(Term\.Wpf|Wpf|Core|Daemon|Gateway|Term)\b'

if (-not (Test-Path -LiteralPath $shell)) { throw "$Label's project isn't at $shell." }

# The closure, breadth first; each project once.
$closure = [ordered]@{}
$queue = New-Object System.Collections.Queue
$queue.Enqueue([IO.Path]::GetFullPath($shell))
while ($queue.Count) {
    $proj = $queue.Dequeue()
    if ($closure.Contains($proj)) { continue }
    $closure[$proj] = $true
    if (-not (Test-Path -LiteralPath $proj)) { continue }
    $xml = [xml](Get-Content -LiteralPath $proj -Raw)
    foreach ($ref in @($xml.SelectNodes('//*[local-name()="ProjectReference"]/@Include'))) {
        $queue.Enqueue([IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $proj) $ref.Value)))
    }
}

$problems = @()
foreach ($proj in $closure.Keys) {
    $name = [IO.Path]::GetFileNameWithoutExtension($proj)
    if ($forbidden -contains $name) { $problems += "references $name ($proj)" }
}
foreach ($proj in $closure.Keys) {
    $dir = Split-Path -Parent $proj
    if (-not (Test-Path -LiteralPath $dir)) { continue }
    Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.cs' |
        Where-Object { $_.FullName.Substring($dir.Length) -notmatch '\\(obj|bin)\\' } |
        ForEach-Object {
            $file = $_
            # M.ORCH-T4814: code only, so a comment that names a project (the Daemon's exe in a doc comment) is no reach; namespaces
            # are case-sensitive, so a lower-case service id (mindattic.orchestrator.daemon) is none either.
            Select-String -LiteralPath $file.FullName -Pattern $namespace -AllMatches -CaseSensitive |
                Where-Object { $_.Line -notmatch '^\s*//' } | ForEach-Object {
                $problems += "$($file.FullName.Substring($Repo.Length).TrimStart('\')):$($_.LineNumber) names $($_.Matches[0].Value)"
            }
        }
}

if ($problems.Count) {
    Write-Host "$Label is a thin frontend (AGENTS.md, M.ORCH-T4333): $($problems.Count) reach(es) into the Orchestrator's own projects:" -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'Go through UiHost: a contract slice, a cmd.* call or /term.' -ForegroundColor Red
    exit 1
}
Write-Host "$Label holds: its $($closure.Count) project(s) reference none of Wpf, Term.Wpf, Core, Daemon, Gateway or Term, and no .cs file names their namespaces." -ForegroundColor Green
exit 0
