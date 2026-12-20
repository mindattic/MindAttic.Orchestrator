#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the headless node bundle (M.ORCH-T5481, docs/plans/MESH-ELECTRON-LINK.md decision 5): one tarball a rented Linux box
    unpacks and starts with `orchestrator node run`.

.DESCRIPTION
    Built from an export of origin/main (git archive, as release.ps1 does), never this checkout's uncommitted work, into
    artifacts\node-bundle\. Deploys nothing. The tarball holds one folder, MindAttic.Orchestrator\, laid out as an install:

      MindAttic.Orchestrator.Daemon      the daemon, self-contained single file
      Cli\orchestrator                   the CLI (net10.0), self-contained; `orchestrator node run` supervises the rest
      TermHost\<version>-<stamp>\        CliHost, self-contained
      Gateway\<version>-<stamp>\         the gateway, self-contained
      ChatHost\node, chathost.cjs        Node (this machine's Node version, the official build for the runtime) and ChatHost's
                                         esbuild bundle, run as `node chathost.cjs`
      CliLite\clilite.cjs                the CliLite terminal client, run with the same node
      manifest.json                      commit, versions, and every file's size and SHA-256

    The same manifest is written beside the tarball. No UiHost, Electron, Scheduler or SQL tooling is in it.

.PARAMETER Runtime
    The .NET runtime identifier and Node platform. Only linux-x64 today.

.EXAMPLE
    .\run.ps1 -NodeBundle linux-x64
    .\scripts\build-node-bundle.ps1 -Runtime linux-x64
#>
param(
    [ValidateSet('linux-x64')][string]$Runtime = 'linux-x64'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$workspace = Split-Path -Parent $repo
$onWindows = [Environment]::OSVersion.Platform -eq 'Win32NT'
$tarExe = if ($onWindows) { Join-Path $env:SystemRoot 'System32\tar.exe' } else { 'tar' }
$nodePlatform = @{ 'linux-x64' = 'linux-x64' }[$Runtime]

$out = Join-Path (Join-Path $repo 'artifacts') 'node-bundle'
$source = Join-Path $out 'source'
$stage = Join-Path $out 'stage'
foreach ($d in $source, $stage) { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }
New-Item -ItemType Directory -Force $source, $stage | Out-Null

git -C $repo fetch --quiet origin main
if ($LASTEXITCODE -ne 0) { throw 'git fetch failed.' }
$commit = (git -C $repo rev-parse origin/main).Trim()
$sourceTar = Join-Path $out 'source.tar'
git -C $repo archive --format=tar --output $sourceTar origin/main
if ($LASTEXITCODE -ne 0) { throw 'git archive failed.' }
& $tarExe -xf $sourceTar -C $source
if ($LASTEXITCODE -ne 0) { throw 'Extracting the source failed.' }
Remove-Item -Force $sourceTar
$src = Join-Path $source 'src'
$version = (& (Join-Path $repo 'version.ps1') -Ref $commit).TrimStart('v')
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
Write-Host "Node bundle $Runtime of origin/main ($($commit.Substring(0, 8))), v$version" -ForegroundColor Cyan

$name = "mindattic-node-$Runtime-v$version"
$app = Join-Path $stage 'MindAttic.Orchestrator'
New-Item -ItemType Directory -Force $app | Out-Null
$selfContained = @('--runtime', $Runtime, '--self-contained', 'true', "-p:MindAtticRoot=$workspace$([IO.Path]::DirectorySeparatorChar)",
    "-p:OrchestratorVersion=$version.0.0", '/p:DebugType=None')

function Invoke-Publish([string]$Project, [string]$Output, [string[]]$Extra = @()) {
    Write-Host "Publishing $Project ($Runtime) -> $Output" -ForegroundColor Cyan
    dotnet publish (Join-Path $src "$Project\$Project.csproj") --configuration Release --output $Output @selfContained @Extra | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Publishing $Project for $Runtime failed." }
}

function Get-ProjectVersion([string]$Project) {
    $v = ([xml](Get-Content (Join-Path $src "$Project\$Project.csproj"))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if ($v) { $v } else { '1.0.0' }
}

$daemonStage = Join-Path $out 'daemon'
if (Test-Path $daemonStage) { Remove-Item -Recurse -Force $daemonStage }
Invoke-Publish 'MindAttic.SideBar.Daemon' $daemonStage @('/p:PublishSingleFile=true', '/p:IncludeNativeLibrariesForSelfExtract=true')
Copy-Item (Join-Path $daemonStage 'MindAttic.Orchestrator.Daemon') $app -Force
Remove-Item -Recurse -Force $daemonStage
Invoke-Publish 'MindAttic.SideBar.Cli' (Join-Path $app 'Cli') @('--framework', 'net10.0')
$components = [ordered]@{ Daemon = $version; Cli = $version }
foreach ($part in @(@{ Folder = 'TermHost'; Project = 'MindAttic.SideBar.CliHost' }, @{ Folder = 'Gateway'; Project = 'MindAttic.SideBar.Gateway' })) {
    $partVersion = Get-ProjectVersion $part.Project
    Invoke-Publish $part.Project (Join-Path $app "$($part.Folder)\$partVersion-$stamp")
    $components[$part.Folder] = $partVersion
}

# ChatHost and CliLite: their esbuild bundles, run by the official Node build for the runtime (the same Node version as here,
# whose SHA-256 is checked against nodejs.org's SHASUMS256.txt). Packages come from the npm cache, as check-electron.ps1's do.
function Invoke-Npm([string]$Dir, [string[]]$NpmArgs) {
    Push-Location $Dir
    try { if ($onWindows) { & cmd.exe /d /c "npm $($NpmArgs -join ' ') 2>&1" | Out-Host } else { & npm @NpmArgs 2>&1 | Out-Host }; $code = $LASTEXITCODE } finally { Pop-Location }
    if ($code -ne 0) { throw "npm $($NpmArgs -join ' ') in $Dir exited $code." }
}
$scripts = [ordered]@{}
foreach ($part in @(@{ Folder = 'ChatHost'; Dir = 'MindAttic.SideBar.ChatHost'; File = 'chathost.cjs' }, @{ Folder = 'CliLite'; Dir = 'MindAttic.CliLite'; File = 'clilite.cjs' })) {
    $dir = Join-Path $src $part.Dir
    Write-Host "Building $($part.Dir)" -ForegroundColor Cyan
    Invoke-Npm $dir @('ci', '--offline', '--no-audit', '--no-fund')
    Invoke-Npm $dir @('run', 'build')
    New-Item -ItemType Directory -Force (Join-Path $app $part.Folder) | Out-Null
    Copy-Item (Join-Path $dir "dist\$($part.File)") (Join-Path $app $part.Folder) -Force
    $packageVersion = (Get-Content -Raw (Join-Path $dir 'package.json') | ConvertFrom-Json).version
    $components[$part.Folder] = if ($packageVersion) { $packageVersion } else { $version }
}

$nodeVersion = (& node --version).Trim()
$nodeCache = Join-Path (Join-Path $repo 'artifacts') 'node-cache'
New-Item -ItemType Directory -Force $nodeCache | Out-Null
$nodeArchive = "node-$nodeVersion-$nodePlatform.tar.xz"
$nodeArchivePath = Join-Path $nodeCache $nodeArchive
$sums = (Invoke-WebRequest -UseBasicParsing "https://nodejs.org/dist/$nodeVersion/SHASUMS256.txt").Content
$expected = ($sums -split "`n" | Where-Object { $_ -match "\s$([regex]::Escape($nodeArchive))$" } | Select-Object -First 1) -replace '\s.*$', ''
if (-not $expected) { throw "nodejs.org lists no $nodeArchive for $nodeVersion." }
if (-not (Test-Path $nodeArchivePath) -or (Get-FileHash -Algorithm SHA256 $nodeArchivePath).Hash -ne $expected.ToUpperInvariant()) {
    Write-Host "Downloading $nodeArchive" -ForegroundColor Cyan
    Invoke-WebRequest -UseBasicParsing "https://nodejs.org/dist/$nodeVersion/$nodeArchive" -OutFile $nodeArchivePath
    if ((Get-FileHash -Algorithm SHA256 $nodeArchivePath).Hash -ne $expected.ToUpperInvariant()) { throw "$nodeArchive does not match nodejs.org's SHA-256." }
}
$nodeExtract = Join-Path $out 'node'
if (Test-Path $nodeExtract) { Remove-Item -Recurse -Force $nodeExtract }
New-Item -ItemType Directory -Force $nodeExtract | Out-Null
& $tarExe -xf $nodeArchivePath -C $nodeExtract "node-$nodeVersion-$nodePlatform/bin/node"
if ($LASTEXITCODE -ne 0) { throw "Extracting node from $nodeArchive failed." }
Copy-Item (Join-Path $nodeExtract "node-$nodeVersion-$nodePlatform\bin\node") (Join-Path $app 'ChatHost') -Force
Remove-Item -Recurse -Force $nodeExtract
$components['Node'] = $nodeVersion.TrimStart('v')

# The manifest: what is in the tarball and how to check it arrived whole.
$files = Get-ChildItem $app -Recurse -File | Sort-Object FullName | ForEach-Object {
    [ordered]@{
        path   = $_.FullName.Substring($app.Length + 1).Replace('\', '/')
        size   = $_.Length
        sha256 = (Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLowerInvariant()
    }
}
$manifest = [ordered]@{
    bundle     = $name
    runtime    = $Runtime
    commit     = $commit
    version    = $version
    builtUtc   = (Get-Date).ToUniversalTime().ToString('o')
    components = $components
    start      = 'MindAttic.Orchestrator/Cli/orchestrator node run'
    files      = @($files)
}
$manifestJson = $manifest | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText((Join-Path $app 'manifest.json'), $manifestJson, [Text.UTF8Encoding]::new($false))

# Written through an mtree list so each ELF file is 0755 and the rest 0644: a tar made on Windows has no execute bits of its own.
function Test-Elf([string]$Path) {
    $head = [byte[]]::new(4)
    $stream = [IO.File]::OpenRead($Path)
    try { $read = $stream.Read($head, 0, 4) } finally { $stream.Dispose() }
    $read -eq 4 -and $head[0] -eq 0x7F -and $head[1] -eq 0x45 -and $head[2] -eq 0x4C -and $head[3] -eq 0x46
}
function ConvertTo-MtreePath([string]$Path) {
    -join ($Path.ToCharArray() | ForEach-Object { if ($_ -match '[A-Za-z0-9._/+-]') { $_ } else { '\{0}' -f [Convert]::ToString([int][char]$_, 8).PadLeft(3, '0') } })
}
$mtree = [Text.StringBuilder]::new("#mtree`n")
foreach ($dir in @(Get-Item $app) + @(Get-ChildItem $app -Recurse -Directory | Sort-Object FullName)) {
    $rel = ConvertTo-MtreePath ('MindAttic.Orchestrator' + $dir.FullName.Substring($app.Length).Replace('\', '/'))
    [void]$mtree.Append("$rel type=dir mode=0755`n")
}
foreach ($file in Get-ChildItem $app -Recurse -File | Sort-Object FullName) {
    $rel = ConvertTo-MtreePath ('MindAttic.Orchestrator' + $file.FullName.Substring($app.Length).Replace('\', '/'))
    $mode = if (Test-Elf $file.FullName) { '0755' } else { '0644' }
    [void]$mtree.Append("$rel type=file mode=$mode`n")
}
$mtreeFile = Join-Path $out 'bundle.mtree'
[IO.File]::WriteAllText($mtreeFile, $mtree.ToString(), [Text.UTF8Encoding]::new($false))
$tarball = Join-Path $out "$name.tar.gz"
if (Test-Path $tarball) { Remove-Item -Force $tarball }
if ($onWindows) { & $tarExe -czf $tarball -C $stage "@$mtreeFile" }
else {
    Get-ChildItem $app -Recurse -File | Where-Object { Test-Elf $_.FullName } | ForEach-Object { & chmod 0755 $_.FullName }
    & $tarExe -czf $tarball -C $stage 'MindAttic.Orchestrator'
}
Remove-Item -Force $mtreeFile
if ($LASTEXITCODE -ne 0) { throw 'Writing the tarball failed.' }
[IO.File]::WriteAllText((Join-Path $out "$name.manifest.json"), $manifestJson, [Text.UTF8Encoding]::new($false))
Remove-Item -Recurse -Force $source, $stage
$size = (Get-Item $tarball).Length
Write-Host ("Built {0} ({1:N1} MB, {2} files)" -f $tarball, ($size / 1MB), @($files).Count) -ForegroundColor Green
