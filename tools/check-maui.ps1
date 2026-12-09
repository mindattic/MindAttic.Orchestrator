#Requires -Version 5.1
<#
.SYNOPSIS
    Checks the MAUI app on its own (M.ORCH-T4186): it is a thin frontend, its renderer bundle is there, and it builds.

.DESCRIPTION
    1. The MAUI app references none of the Orchestrator's own projects (Wpf, Term.Wpf, Core, Daemon, Gateway, Term), checked
       by tools\check-wpfshell.ps1 with the MAUI project, as the WPF shell is checked.
    2. src\MindAttic.Orchestrator.WebView\dist\index.html exists: the shared renderer its window loads (tools\check-electron.ps1
       -Package builds it); without it the app would open an empty window.
    3. dotnet build of src\MindAttic.Orchestrator.Maui in Release.
    Fails with exit 1 naming the first step that failed. run.ps1 publishes and installs the app itself (Install-Maui); this is
    the same checks without the self-contained publish.

.PARAMETER Repo
    The checkout to check; defaults to the one this script sits in.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot))

$project = Join-Path $Repo 'src\MindAttic.Orchestrator.Maui\MindAttic.Orchestrator.Maui.csproj'
if (-not (Test-Path -LiteralPath $project)) { Write-Host "The MAUI app isn't at $project." -ForegroundColor Red; exit 1 }

& (Join-Path $PSScriptRoot 'check-wpfshell.ps1') -Repo $Repo -Project $project -Label 'The MAUI app'
if ($LASTEXITCODE -ne 0) { Write-Host 'The MAUI check failed: it reaches into the Orchestrator''s own projects.' -ForegroundColor Red; exit 1 }

$bundle = Join-Path $Repo 'src\MindAttic.Orchestrator.WebView\dist\index.html'
if (-not (Test-Path -LiteralPath $bundle)) {
    Write-Host "The MAUI check failed: no renderer bundle at $bundle (tools\check-electron.ps1 -Package builds it)." -ForegroundColor Red
    exit 1
}

Write-Host '  MAUI app : dotnet build -c Release' -ForegroundColor DarkGray
dotnet build $project --configuration Release -nologo -v q "-p:MindAtticRoot=$(Split-Path -Parent $Repo)" | Out-Host
if ($LASTEXITCODE -ne 0) { Write-Host 'The MAUI check failed: the build failed.' -ForegroundColor Red; exit 1 }

Write-Host 'The MAUI check passed.' -ForegroundColor Green
exit 0
