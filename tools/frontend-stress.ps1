#Requires -Version 5.1
<#
.SYNOPSIS
    Frontend stress harness (M.ORCH-T3944): builds tools\frontend-stress and runs one of its verbs.

.DESCRIPTION
    The harness compares the Orchestrator's frontends (Electron, Tauri, MAUI) on the same load against the same hosts. Every
    count and threshold is a setting in tools\frontend-stress\stress.settings.json; an option after the verb overrides it for
    one invocation (frontend-stress --help lists them).

    -Plan prints the matrix a run would cover and starts nothing. Any other verb is passed through with its options.
    Results go under the workspace temp root, in frontend-stress\results\<utc>\<frontend>\, never the repo.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\frontend-stress.ps1 -Plan

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\frontend-stress.ps1 -Plan --cli-counts '4,8' --repeats 1
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [switch]$Plan,
    [string]$Configuration = 'Release',
    [Parameter(ValueFromRemainingArguments)]
    [string[]]$Rest
)

$project = Join-Path $PSScriptRoot 'frontend-stress\MindAttic.Orchestrator.FrontendStress.csproj'
$harnessArgs = @(if ($Plan) { 'plan' }) + @($Rest | Where-Object { $_ })

dotnet build $project --configuration $Configuration --nologo --verbosity quiet -clp:NoSummary | Out-Host
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# M.ORCH-T4810: the harness dll is in whichever folder under bin\<configuration> holds it, the newest first.
$harness = Get-ChildItem (Join-Path $PSScriptRoot "frontend-stress\bin\$Configuration") -Directory |
    Sort-Object LastWriteTimeUtc -Descending |
    ForEach-Object { Join-Path $_.FullName 'frontend-stress.dll' } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
if (-not $harness) { Write-Error "frontend-stress.dll was not found under frontend-stress\bin\$Configuration"; exit 1 }

dotnet $harness @harnessArgs
exit $LASTEXITCODE
