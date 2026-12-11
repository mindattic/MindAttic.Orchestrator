#Requires -Version 5.1
<#
.SYNOPSIS
    Installs and checks the Electron app and ChatHost with the kit's @mindattic/electron-build scripts, stopping on the first
    failure (M.ORCH-T3712); -Package also packages them.

.DESCRIPTION
    In order, each failing step exits 1 naming itself, and nothing after it runs:
      the Contract     npm ci (the Electron app links it and builds its generated code from it)
      the Electron app npm ci, typecheck, lint; with -Package `npm run release` (the kit's flat Release folder,
                       <Repo>\artifacts\Release\MindAttic.Orchestrator.Electron, versioned by version.ps1)
      ChatHost         npm ci, typecheck, lint; with -Package `npm run package` (dist\MindAttic.Orchestrator.ChatHost.exe)
      the WebView2     npm ci, typecheck; with -Package `npm run build` (src\MindAttic.Orchestrator.WebView\dist, the Electron
      renderer bundle  renderer built once for the WPF shell, which copies it to renderer\ beside its exe, and the MAUI app;
                       M.ORCH-T4602), which must hold index.html
    Every npm ci is --offline: packages come from the npm cache and the kit's tgz files, never the network.
    No test suite runs (vitest, node --test, Playwright): the owner rules out tests until the frontends' Epic milestones.
    run.ps1 calls it with -Package before a Release build installs anything.

    The Contract's lock names the kit's sources by a path relative to the checkout (..\..\..\MindAttic.Components). A checkout
    that doesn't sit in the workspace (run.ps1's deploy worktree) has nothing there, so its package.json and lock are pointed at
    -Workspace's MindAttic.Components for the npm ci and put back after it.

.PARAMETER Repo
    The checkout to check; defaults to the one this script sits in.

.PARAMETER Workspace
    The folder holding MindAttic.Components; defaults to the checkout's parent.

.PARAMETER Package
    Also package the Electron app and ChatHost and build the WebView2 renderer bundle.
#>
param(
    [string]$Repo = (Split-Path -Parent $PSScriptRoot),
    [string]$Workspace = (Split-Path -Parent $Repo),
    [switch]$Package
)

$src = Join-Path $Repo 'src'
$contract = Join-Path $src 'MindAttic.Orchestrator.Contract'
$kitRelative = '../../../MindAttic.Components/'

function Invoke-Npm([string]$Dir, [string]$What, [string[]]$NpmArgs) {
    Write-Host "  $What : npm $($NpmArgs -join ' ')" -ForegroundColor DarkGray
    Push-Location -LiteralPath $Dir
    # npm's warnings go to stderr; cmd joins them to stdout, so a caller's ErrorActionPreference of Stop doesn't make one fatal.
    try { & cmd.exe /d /c "npm $($NpmArgs -join ' ') 2>&1" | Out-Host; $code = $LASTEXITCODE } finally { Pop-Location }
    if ($code -ne 0) {
        Write-Host "The Electron stack check failed: $What, npm $($NpmArgs -join ' ') exited $code." -ForegroundColor Red
        exit 1
    }
}

# M.ORCH-T4827: the kit's packages export dist/, which is gitignored, so a fresh MindAttic.Components clone holds no build and
# the Contract's import of @mindattic/electron-bridge/contract has no types. Build the kit workspace when a package lacks its dist.
function Build-Kit([string]$Electron) {
    $unbuilt = @(Get-ChildItem -LiteralPath $Electron -Directory -Filter 'MindAttic.Components.Electron.*' | Where-Object {
        $manifest = Join-Path $_.FullName 'package.json'
        (Test-Path -LiteralPath $manifest) -and ([IO.File]::ReadAllText($manifest) -match '"\./dist/') -and
            -not (Test-Path -LiteralPath (Join-Path $_.FullName 'dist'))
    })
    if (-not $unbuilt.Count) { return }
    Write-Host "  The kit in $Electron has no build for $($unbuilt.Count) package(s): building it" -ForegroundColor DarkGray
    Invoke-Npm $Electron 'MindAttic.Components kit' @('ci', '--prefer-offline', '--no-audit', '--no-fund')
    Invoke-Npm $Electron 'MindAttic.Components kit' @('run', 'build')
}

function Install-Contract {
    if (Test-Path -LiteralPath (Join-Path $contract ($kitRelative + 'electron'))) {
        Build-Kit (Join-Path $contract ($kitRelative + 'electron'))
        Invoke-Npm $contract 'Contract' @('ci', '--offline', '--no-audit', '--no-fund')
        return
    }
    $kit = Join-Path $Workspace 'MindAttic.Components'
    if (-not (Test-Path -LiteralPath (Join-Path $kit 'electron'))) {
        Write-Host "The Electron stack check failed: the Contract needs MindAttic.Components, and neither $contract\..\..\..\MindAttic.Components nor $kit holds its electron folder." -ForegroundColor Red
        exit 1
    }
    Build-Kit (Join-Path $kit 'electron')
    $from = New-Object Uri ((Get-Item -LiteralPath $contract).FullName.TrimEnd('\') + '\')
    $to = [Uri]::UnescapeDataString($from.MakeRelativeUri((New-Object Uri ((Get-Item -LiteralPath $kit).FullName.TrimEnd('\') + '\'))).ToString())
    $files = 'package.json', 'package-lock.json' | ForEach-Object { Join-Path $contract $_ }
    $saved = @{}
    try {
        foreach ($f in $files) {
            $saved[$f] = [IO.File]::ReadAllBytes($f)
            [IO.File]::WriteAllText($f, [IO.File]::ReadAllText($f).Replace($kitRelative, $to), (New-Object Text.UTF8Encoding($false)))
        }
        Invoke-Npm $contract "Contract (MindAttic.Components from $kit)" @('ci', '--offline', '--no-audit', '--no-fund')
    } finally {
        foreach ($f in $saved.Keys) { [IO.File]::WriteAllBytes($f, $saved[$f]) }
    }
}

# M.ORCH-T4825: every lockfile's file: kit tarball must hash to the integrity it pins. A warm npm cache serves the old tarball
# under a stale pin, so the build ships an old kit package here and npm ci fails EINTEGRITY on a fresh machine.
$stale = @()
foreach ($lock in @(Get-ChildItem -LiteralPath $src -Filter 'package-lock.json' -Recurse -Depth 1 -ErrorAction SilentlyContinue)) {
    $text = [IO.File]::ReadAllText($lock.FullName)
    $pattern = '"(node_modules/@mindattic/[^"/]+)":\s*\{[^{}]*?"resolved":\s*"file:([^"]+\.tgz)"[^{}]*?"integrity":\s*"(sha512-[^"]+)"'
    foreach ($m in [regex]::Matches($text, $pattern)) {
        $tgz = Join-Path $lock.DirectoryName $m.Groups[2].Value
        if (-not (Test-Path -LiteralPath $tgz)) { $stale += "$($lock.Directory.Name): $($m.Groups[1].Value) names $tgz, which is missing"; continue }
        $sha = New-Object Security.Cryptography.SHA512Managed
        $got = 'sha512-' + [Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes($tgz)))
        if ($got -ne $m.Groups[3].Value) { $stale += "$($lock.Directory.Name): $($m.Groups[1].Value) pins another build of $(Split-Path $tgz -Leaf)" }
    }
}
if ($stale.Count) {
    Write-Host 'The Electron stack check failed: a lockfile pins a kit tarball the repo no longer holds:' -ForegroundColor Red
    $stale | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'Set its integrity in that package-lock.json to the tarball''s sha512.' -ForegroundColor Red
    exit 1
}

Write-Host "Checking the Electron stack in $src$(if ($Package) { ' and packaging it' })" -ForegroundColor Cyan
Install-Contract

$parts = @(
    @{ Name = 'Electron app'; Dir = Join-Path $src 'MindAttic.Orchestrator.Electron'; Package = 'release'; Lint = $true },
    @{ Name = 'ChatHost'; Dir = Join-Path $src 'MindAttic.Orchestrator.ChatHost'; Package = 'package'; Lint = $true },
    @{ Name = 'WebView2 renderer bundle'; Dir = Join-Path $src 'MindAttic.Orchestrator.WebView'; Package = 'build'; Lint = $false }
)
foreach ($part in $parts) {
    Invoke-Npm $part.Dir $part.Name @('ci', '--offline', '--no-audit', '--no-fund')
    Invoke-Npm $part.Dir $part.Name @('run', 'typecheck')
    if ($part.Lint) { Invoke-Npm $part.Dir $part.Name @('run', 'lint') }
    if ($Package) { Invoke-Npm $part.Dir $part.Name @('run', $part.Package) }
}
if ($Package -and -not (Test-Path -LiteralPath (Join-Path $src 'MindAttic.Orchestrator.WebView\dist\index.html'))) {
    Write-Host 'The Electron stack check failed: the WebView2 renderer bundle built no dist\index.html.' -ForegroundColor Red
    exit 1
}
Write-Host "The Electron stack check passed$(if ($Package) { ', packaged the Electron app and ChatHost and built the WebView2 renderer bundle' })." -ForegroundColor Green
exit 0
