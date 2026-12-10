#Requires -Version 5.1
<#
.SYNOPSIS
    Builds Core, Term, TermHost, Gateway, the Daemon, UiHost, the CLI and Rendezvous for linux-x64 in WSL and records what builds (M.ORCH-T4252).

.DESCRIPTION
    Runs tools/linux-check.sh inside a WSL distro (needs the .NET SDK there), which builds each project with
    -r linux-x64 into a folder under the distro's /tmp, and writes a table of project, result, errors and warnings
    to the output file. Exits 1 when any project fails, 2 when WSL or the distro or its SDK is missing.

    -Run (M.ORCH-T4253) then starts UiHost, the Gateway, the Daemon, a TermHost, Rendezvous and the CLI from those builds in an
    isolated folder (HOME and the XDG folders inside it, loopback ports, no mesh, login or database) and writes how far each got,
    with the class of each failure from tools/linux-check/seams.tsv, to docs\linux-check-run.md. -Plan lists the hosts and their checks.

.PARAMETER Distro
    The WSL distro to build in; defaults to Ubuntu.

.PARAMETER Out
    Where the table is written; defaults to docs\linux-check.md.
#>
param(
    [string]$Distro = 'Ubuntu',
    [string]$Out,
    [switch]$Run,
    [switch]$Plan
)

$repo = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $repo 'docs\linux-check.md' }

function ConvertTo-WslPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    '/mnt/' + $full.Substring(0, 1).ToLower() + $full.Substring(2).Replace('\', '/')
}

$script = ConvertTo-WslPath (Join-Path $PSScriptRoot 'linux-check.sh')
$wslRepo = ConvertTo-WslPath $repo

if ($Plan -or $Run) {
    $flag = if ($Plan) { '--plan' } else { '--run' }
    $raw = & wsl.exe -d $Distro -- bash $script $flag $wslRepo 2>&1
    $code = $LASTEXITCODE
    $lines = @($raw | ForEach-Object { ([string]$_).Replace([string][char]0, '') })
    $lines | ForEach-Object { Write-Host $_ }
    if ($Plan) { exit $code }
    $hosts = @($lines | Where-Object { $_ -match '^HOST ' } | ForEach-Object { $_.Split(' ') })
    if (-not $hosts.Count) { Write-Host 'No host was started: WSL distro or its .NET SDK is missing.'; exit 2 }
    $runOut = Join-Path $repo 'docs\linux-check-run.md'
    $md = @('# Linux host run', '', "Hosts started in WSL $Distro in an isolated folder, $(Get-Date -Format 'yyyy-MM-dd HH:mm'), by tools/linux-check.ps1 -Run (M.ORCH-T4253).", '', '| Host | Started | Up s | Exit | Listening | Check | Class |', '| --- | --- | --- | --- | --- | --- | --- |')
    foreach ($h in $hosts) { $md += "| $($h[1]) | $($h[2]) | $($h[3]) | $($h[4]) | $($h[5]) | $($h[6]) | $($h[7]) |" }
    Set-Content -LiteralPath $runOut -Value $md -Encoding UTF8
    Write-Host "Recorded in $runOut"
    exit $code
}

$raw = & wsl.exe -d $Distro -- bash -c "tr -d '\r' < '$script' | bash -s -- '$wslRepo'" 2>&1
$code = $LASTEXITCODE
$lines = @($raw | ForEach-Object { ([string]$_).Replace([string][char]0, '') })

$rows = @($lines | Where-Object { $_ -match '^RESULT ' } | ForEach-Object { $_.Split(' ') })
if (-not $rows.Count) {
    $lines | ForEach-Object { Write-Host $_ }
    Write-Host "Nothing was built: WSL distro '$Distro' is missing, or has no .NET SDK."
    exit 2
}

$md = @(
    '# Linux build check',
    '',
    "linux-x64 in WSL $Distro, $(Get-Date -Format 'yyyy-MM-dd HH:mm'), by tools/linux-check.ps1 (M.ORCH-T4252).",
    '',
    '| Project | Result | Errors | Warnings |',
    '| --- | --- | --- | --- |'
)
foreach ($r in $rows) { $md += "| $($r[1]) | $($r[2]) | $($r[3]) | $($r[4]) |" }
Set-Content -LiteralPath $Out -Value $md -Encoding UTF8

$rows | ForEach-Object { Write-Host ($_ -join ' ') }
Write-Host "Recorded in $Out"
if ($code -ne 0) { exit 1 }
