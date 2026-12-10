#Requires -Version 5.1
<#
.SYNOPSIS
    Prints the Orchestrator's whole-number version (M.ORCH-T1888): "vN", the number the window title shows.
.DESCRIPTION
    N = 1 + the commits since the csproj's OrchestratorVersionBase that touch src\ - the same count the build stamps
    (MindAttic.Orchestrator.Wpf.csproj's OrchestratorVersionFromGit). Run it after a commit to say which version it was.
.PARAMETER Ref
    The commit to count to. Default: ORCHESTRATOR_VERSION_REF when set (release.ps1 sets it to the commit it ships while the
    Electron kit packages the app, M.ORCH-T3713), else HEAD.
#>
param([string]$Ref = $(if ($env:ORCHESTRATOR_VERSION_REF) { $env:ORCHESTRATOR_VERSION_REF } else { 'HEAD' }))
$ErrorActionPreference = 'Stop'
$csproj = Join-Path $PSScriptRoot (Join-Path 'src' (Join-Path 'MindAttic.Orchestrator.Wpf' 'MindAttic.Orchestrator.Wpf.csproj'))
$base = ([xml](Get-Content $csproj)).Project.PropertyGroup.OrchestratorVersionBase | Where-Object { $_ } | Select-Object -First 1
$count = git -C $PSScriptRoot rev-list --count "$base..$Ref" -- src
if ($LASTEXITCODE -ne 0) { throw 'git rev-list failed.' }
"v$([int]"$count".Trim() + 1)"
