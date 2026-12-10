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

    -Rid linux-arm64 (M.ORCH-T4254) publishes every project self-contained for that runtime (linux-x64, the default, builds framework-dependent)
    and lists as NATIVE findings each NuGet package that carries native files for some runtime but none for the target. -Ssh then
    packs that output, copies it and linux-check.sh to a temp folder on an arm64 box with scp, runs --run there with the same isolation
    (the box needs no .NET SDK and nothing is installed), copies run.json back and removes the temp folder. ssh and scp use your own
    ssh config, keys and agent with BatchMode, so no password is ever asked, stored or put on a command line; no key is printed.

    -Test (M.ORCH-T4255) builds the three test projects without the WPF app (the Linux copy drops the WPF reference and the test files that need it,
    through tools/linux-check/tests.linux.props) and runs them with dotnet test in the same isolated HOME and XDG folders -Run uses. It writes passed,
    failed and skipped per project, the first failure lines and the dropped test files to docs\linux-check-test.md, and results per test class to
    docs\linux-check-test.json. It is for the owner to start: it is refused unless -OwnerRun is also given, and agents never give it.

.PARAMETER Distro
    The WSL distro to build in; defaults to Ubuntu.

.PARAMETER Out
    Where the table is written; defaults to docs\linux-check.md (docs\linux-check-<rid>.md for another runtime).

.PARAMETER Rid
    linux-x64 (default) or linux-arm64.

.PARAMETER Ssh
    The host to run the checks on over ssh: a name from your ssh config, a name or address, or user@host. Implies -Run; with -Ssh the
    build is for -Rid (linux-arm64 unless you say otherwise) and the result is written to docs\linux-check-run-<rid>.md.

.PARAMETER SshUser
    The user to log in as when -Ssh has no user@ and your ssh config names none.

.PARAMETER SshPort
    The ssh port, when your ssh config names none.

.EXAMPLE
    .\tools\linux-check.ps1 -Rid linux-arm64 -Plan
.EXAMPLE
    .\tools\linux-check.ps1 -Ssh pi@raspberrypi.local
#>
param(
    [string]$Distro = 'Ubuntu',
    [string]$Out,
    [ValidateSet('linux-x64', 'linux-arm64')][string]$Rid,
    [Alias('Remote')][string]$Ssh,
    [string]$SshUser,
    [int]$SshPort,
    [switch]$Run,
    [switch]$Plan,
    [switch]$Test,
    [switch]$OwnerRun
)

$repo = Split-Path -Parent $PSScriptRoot
if (-not $Rid) { $Rid = if ($Ssh) { 'linux-arm64' } else { 'linux-x64' } }
$suffix = if ($Rid -eq 'linux-x64') { '' } else { "-$Rid" }
if (-not $Out) { $Out = Join-Path $repo "docs\linux-check$suffix.md" }

function ConvertTo-WslPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    '/mnt/' + $full.Substring(0, 1).ToLower() + $full.Substring(2).Replace('\', '/')
}

$script = ConvertTo-WslPath (Join-Path $PSScriptRoot 'linux-check.sh')
$wslRepo = ConvertTo-WslPath $repo
$wslOut = "/tmp/linux-check$suffix"

function Write-RunTable([string[]]$lines, [string]$where, [string]$how) {
    $hosts = @($lines | Where-Object { $_ -match '^HOST ' } | ForEach-Object { $_.Split(' ') })
    $md = @('# Linux host run', '', "Hosts started $how in an isolated folder for $Rid, $(Get-Date -Format 'yyyy-MM-dd HH:mm'), by tools/linux-check.ps1 (M.ORCH-T4253, M.ORCH-T4254).", '', '| Host | Started | Up s | Exit | Listening | Check | Class |', '| --- | --- | --- | --- | --- | --- | --- |')
    foreach ($h in $hosts) { $md += "| $($h[1]) | $($h[2]) | $($h[3]) | $($h[4]) | $($h[5]) | $($h[6]) | $($h[7]) |" }
    $native = @($lines | Where-Object { $_ -match '^NATIVE ' })
    if ($native.Count) { $md += ''; $md += 'Native packages with no asset for this runtime:'; $md += ''; $native | ForEach-Object { $md += "- $($_.Substring(7))" } }
    Set-Content -LiteralPath $where -Value $md -Encoding UTF8
    Write-Host "Recorded in $where"
}

function Invoke-RemoteCheck {
    if ($Ssh -notmatch '^[A-Za-z0-9_][A-Za-z0-9._@:\[\]-]*$') { Write-Host "-Ssh '$Ssh' is not a host name, address or user@host."; exit 2 }
    $target = if ($Ssh -notmatch '@' -and $SshUser) { "$SshUser@$Ssh" } else { $Ssh }
    $sshArgs = @('-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15')
    $scpArgs = @('-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15')
    if ($SshPort) { $sshArgs += @('-p', "$SshPort"); $scpArgs += @('-P', "$SshPort") }
    foreach ($tool in 'ssh.exe', 'scp.exe') { if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { Write-Host "$tool is not on PATH (Windows OpenSSH client)."; exit 2 } }

    Write-Host "Building for $Rid in WSL $Distro ..."
    $build = @(& wsl.exe -d $Distro -- bash -c "tr -d '\r' < '$script' | bash -s -- --rid $Rid '$wslRepo' '$wslOut'" 2>&1 | ForEach-Object { ([string]$_).Replace([string][char]0, '') })
    $build | ForEach-Object { Write-Host $_ }
    if (-not @($build | Where-Object { $_ -match '^RESULT ' }).Count) { Write-Host "Nothing was built: WSL distro '$Distro' is missing, or has no .NET SDK."; exit 2 }
    if (@($build | Where-Object { $_ -match '^RESULT \S+ FAIL' }).Count) { Write-Host 'The build failed; nothing was copied.'; exit 1 }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("linux-check-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    $remote = $null
    try {
        $tgz = Join-Path $tmp 'build.tgz'
        & wsl.exe -d $Distro -- tar -C $wslOut --exclude='*.log' --exclude=run -czf (ConvertTo-WslPath $tgz) . | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host 'Packing the build failed.'; exit 1 }

        $remote = (& ssh.exe @sshArgs $target 'mktemp -d /tmp/linux-check.XXXXXX' | Select-Object -First 1)
        if ($LASTEXITCODE -ne 0 -or $remote -notmatch '^/tmp/linux-check\.[A-Za-z0-9]+$') { Write-Host "Could not log in to $target with your ssh keys (BatchMode, no password is asked)."; $remote = $null; exit 2 }
        Write-Host "Remote folder $remote on $target"

        & scp.exe @scpArgs -q $tgz (Join-Path $PSScriptRoot 'linux-check.sh') "${target}:$remote/"
        if ($LASTEXITCODE -ne 0) { Write-Host 'scp failed.'; exit 2 }
        & scp.exe @scpArgs -q (Join-Path $PSScriptRoot 'linux-check\seams.tsv') "${target}:$remote/seams.tsv"
        if ($LASTEXITCODE -ne 0) { Write-Host 'scp failed.'; exit 2 }

        $go = "cd $remote && mkdir -p b linux-check && mv seams.tsv linux-check/ && tr -d '\r' < linux-check.sh > run.sh && tar -xzf build.tgz -C b && " +
              "case `"`$(uname -m)`" in aarch64|arm64) ;; *) echo 'not an arm64 box:' `"`$(uname -m)`" >&2; exit 3 ;; esac; " +
              "bash run.sh --run --rid $Rid --no-build $remote $remote/b"
        $raw = @(& ssh.exe @sshArgs $target $go 2>&1 | ForEach-Object { ([string]$_).Replace([string][char]0, '') })
        $code = $LASTEXITCODE
        $raw | ForEach-Object { Write-Host $_ }
        if (-not @($raw | Where-Object { $_ -match '^HOST ' }).Count) { Write-Host 'No host was started on the remote box.'; exit 2 }

        $json = Join-Path $repo "docs\linux-check-run$suffix.json"
        & scp.exe @scpArgs -q "${target}:$remote/b/run/run.json" $json
        if ($LASTEXITCODE -eq 0) { Write-Host "Recorded in $json" }
        Write-RunTable (@($build) + $raw) (Join-Path $repo "docs\linux-check-run$suffix.md") "over ssh on $target"
        exit $code
    }
    finally {
        if ($remote) { & ssh.exe @sshArgs $target "rm -rf '$remote'" | Out-Null }
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($Test) {
    if (-not $OwnerRun) { Write-Host '-Test runs the tests: only the owner starts it, with -OwnerRun.'; exit 2 }
    $raw = & wsl.exe -d $Distro -- bash -c "tr -d '\r' < '$script' | bash -s -- --test --rid $Rid '$wslRepo' '$wslOut'" 2>&1
    $code = $LASTEXITCODE
    $lines = @($raw | ForEach-Object { ([string]$_).Replace([string][char]0, '') })
    $lines | ForEach-Object { Write-Host $_ }
    $projects = @($lines | Where-Object { $_ -match '^TESTPROJ ' } | ForEach-Object { $_.Split(' ') })
    if (-not $projects.Count) { Write-Host "No test project was built: WSL distro '$Distro' is missing, or has no .NET SDK."; exit 2 }
    $testOut = Join-Path $repo "docs\linux-check-test$suffix.md"
    $md = @('# Linux test run', '', "Core and mesh tests on $Rid in WSL $Distro, $(Get-Date -Format 'yyyy-MM-dd HH:mm'), by tools/linux-check.ps1 -Test (M.ORCH-T4255).", '', '| Project | Build | Passed | Failed | Skipped |', '| --- | --- | --- | --- | --- |')
    foreach ($p in $projects) { $md += "| $($p[1]) | $($p[2]) | $($p[3]) | $($p[4]) | $($p[5]) |" }
    $failures = @($lines | Where-Object { $_ -match '^FAILED ' })
    if ($failures.Count) { $md += ''; $md += 'First failures:'; $md += ''; $failures | ForEach-Object { $md += "- $($_.Substring(7))" } }
    $dropped = @($lines | Where-Object { $_ -match '^DROPPED ' })
    if ($dropped.Count) { $md += ''; $md += "$($dropped[0].Substring(8)). They need the WPF app, so they do not run on Linux." }
    Set-Content -LiteralPath $testOut -Value $md -Encoding UTF8
    & wsl.exe -d $Distro -- bash -c "cat '$wslOut/test/tests.json'" 2>$null | Set-Content -LiteralPath (Join-Path $repo "docs\linux-check-test$suffix.json") -Encoding UTF8
    Write-Host "Recorded in $testOut"
    exit $code
}

if ($Ssh) { Invoke-RemoteCheck }

if ($Plan -or $Run) {
    $flag = if ($Plan) { '--plan' } else { '--run' }
    $raw = & wsl.exe -d $Distro -- bash $script $flag --rid $Rid $wslRepo $wslOut 2>&1
    $code = $LASTEXITCODE
    $lines = @($raw | ForEach-Object { ([string]$_).Replace([string][char]0, '') })
    $lines | ForEach-Object { Write-Host $_ }
    if ($Plan) { exit $code }
    $hosts = @($lines | Where-Object { $_ -match '^HOST ' } | ForEach-Object { $_.Split(' ') })
    if (-not $hosts.Count) { Write-Host 'No host was started: WSL distro or its .NET SDK is missing.'; exit 2 }
    Write-RunTable $lines (Join-Path $repo "docs\linux-check-run$suffix.md") "in WSL $Distro"
    exit $code
}

$raw = & wsl.exe -d $Distro -- bash -c "tr -d '\r' < '$script' | bash -s -- --rid $Rid '$wslRepo' '$wslOut'" 2>&1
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
    "$Rid in WSL $Distro, $(Get-Date -Format 'yyyy-MM-dd HH:mm'), by tools/linux-check.ps1 (M.ORCH-T4252).",
    '',
    '| Project | Result | Errors | Warnings |',
    '| --- | --- | --- | --- |'
)
foreach ($r in $rows) { $md += "| $($r[1]) | $($r[2]) | $($r[3]) | $($r[4]) |" }
Set-Content -LiteralPath $Out -Value $md -Encoding UTF8

$native = @($lines | Where-Object { $_ -match '^NATIVE ' })
if ($native.Count) {
    $md += ''
    $md += 'Native packages with no asset for this runtime:'
    $md += ''
    $native | ForEach-Object { $md += "- $($_.Substring(7))" }
    Set-Content -LiteralPath $Out -Value $md -Encoding UTF8
}

$rows | ForEach-Object { Write-Host ($_ -join ' ') }
$native | ForEach-Object { Write-Host $_ }
Write-Host "Recorded in $Out"
if ($code -ne 0) { exit 1 }
