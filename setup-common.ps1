#Requires -Version 5.1
# Functions shared by setup-host.ps1 (a host VM) and setup-node.ps1 (a mesh node), dot-sourced by both (M.ORCH-T2559). They use
# the caller's script variables: $Log, $LogDir, $DFolder, $RFolder and $Workspace.
function Say([string]$text, [string]$color = 'Gray') {
    $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $text
    Write-Host $line -ForegroundColor $color
    Add-Content -Path $Log -Value $line -Encoding UTF8
}
function Step([string]$text) { Say ''; Say "== $text" 'Cyan' }
function Fail([string]$text) { Say "FAILED: $text" 'Red'; throw $text }

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Update-PathFromRegistry {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = (@($machine, $user) | Where-Object { $_ }) -join ';'
}

function Has([string]$command) { [bool](Get-Command $command -ErrorAction SilentlyContinue) }

# PowerShell 5.1 turns a redirected native command's stderr into error records, which $ErrorActionPreference = 'Stop' throws
# on (git, dotnet and tailscale all write progress there). These run the native with 'Continue', in their own scope only.
# Invoke-Logged sends stdout and stderr to the log as text; Get-NativeOutput returns stdout and drops stderr, or with
# -ShowStderr shows it on screen (tailscale ssh writes its browser-check URL there).
function Invoke-Logged([scriptblock]$block) {
    $ErrorActionPreference = 'Continue'
    & $block 2>&1 | ForEach-Object { "$_" } | Add-Content -Path $Log -Encoding UTF8
}
function Get-NativeOutput([scriptblock]$block, [switch]$ShowStderr) {
    $ErrorActionPreference = 'Continue'
    if (-not $ShowStderr) { & $block 2>$null; return }
    & $block 2>&1 | ForEach-Object { if ($_ -is [Management.Automation.ErrorRecord]) { Say "  $_" 'Yellow' } else { $_ } }
}

function Ensure-Winget {
    if (Has 'winget') { return }
    Say 'winget missing: registering App Installer for this user.'
    try { Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe } catch { }
    Update-PathFromRegistry
    $local = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps'
    if (-not (Has 'winget') -and (Test-Path (Join-Path $local 'winget.exe'))) { $env:Path += ";$local" }
    if (-not (Has 'winget')) {
        # No Store on this image (a sandbox, a stripped VM or HVD): App Installer and its dependencies from winget's own release.
        Say 'Installing winget from github.com/microsoft/winget-cli (no Microsoft Store here)...'
        $dl = Join-Path $LogDir 'winget'
        $null = New-Item -ItemType Directory -Force -Path $dl
        $base = 'https://github.com/microsoft/winget-cli/releases/latest/download'
        Invoke-WebRequest "$base/DesktopAppInstaller_Dependencies.zip" -OutFile "$dl\deps.zip" -UseBasicParsing
        Expand-Archive "$dl\deps.zip" -DestinationPath "$dl\deps" -Force
        $arch = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
        foreach ($dep in Get-ChildItem "$dl\deps" -Recurse -Include *.appx, *.msix | Where-Object { $_.FullName -match "\\$arch\\" -or $_.Name -match "_$arch" }) {
            try { Add-AppxPackage -Path $dep.FullName -ErrorAction Stop } catch { Say "  dependency $($dep.Name): $($_.Exception.Message)" 'Yellow' }
        }
        Invoke-WebRequest "$base/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle" -OutFile "$dl\winget.msixbundle" -UseBasicParsing
        Add-AppxPackage -Path "$dl\winget.msixbundle"
        if (Test-Path (Join-Path $local 'winget.exe')) { $env:Path += ";$local" }
    }
    if (-not (Has 'winget')) { Fail 'winget (App Installer) is not available. Install "App Installer" from the Microsoft Store, then run this again.' }
}

# Whether a tool works on this machine, by what it does rather than which winget package put it there (M.ORCH-T2608): a
# machine whose .NET SDK, Python or Node came from somewhere else needs nothing installed, and its own is never replaced.
function Test-Tool([string]$tool) {
    switch ($tool) {
        'dotnet' { if (-not (Has 'dotnet')) { return $false }; return [bool](@(Get-NativeOutput { dotnet --list-sdks }) -match '^10\.') }
        'python' {
            # The Windows Store's python.exe alias (under WindowsApps) only opens the Store, so it doesn't count.
            foreach ($py in @(Get-Command python -All -CommandType Application -ErrorAction SilentlyContinue | Where-Object { $_.Source -notlike '*\WindowsApps\*' })) {
                $exe = $py.Source
                if ("$(Get-NativeOutput { & $exe --version })" -match '^Python 3\.') { return $true }
            }
            return $false
        }
        default {
            if (-not (Has $tool)) { return $false }
            Get-NativeOutput { & $tool --version } | Out-Null
            return $LASTEXITCODE -eq 0
        }
    }
}

function Install-Package([string]$id, [string]$name, [string]$override, [string]$tool) {
    if ($tool -and (Test-Tool $tool)) { Say "$name works already."; return }
    $listed = Get-NativeOutput { winget list --id $id -e --accept-source-agreements } | Out-String
    if ($LASTEXITCODE -eq 0 -and $listed -match [regex]::Escape($id)) { Say "$name is installed."; return }
    Say "Installing $name ($id)..."
    $wargs = @('install', '--id', $id, '-e', '--silent', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity')
    if ($override) { $wargs += @('--override', $override) }
    & winget @wargs | Out-Null
    # 0 ok; -1978335189 already installed / no newer; -1978335135 already installed.
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189 -and $LASTEXITCODE -ne -1978335135) { Say "winget couldn't install $name (exit $LASTEXITCODE); see above." 'Yellow' }
}

# A blank (RAW) disk is formatted only when the owner passes -FormatBlankDisk: RAW is also what Windows reports for a disk
# holding a filesystem it can't read (Linux, a NAS member), and formatting that would destroy it. Without the switch D: and
# R: are folders mapped at every boot.
function Get-BlankDisk([switch]$FormatBlankDisk) {
    $raw = Get-Disk | Where-Object { $_.PartitionStyle -eq 'RAW' -and -not $_.IsBoot -and -not $_.IsSystem } | Select-Object -First 1
    if ($raw -and -not $FormatBlankDisk) {
        Say "Disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) has no partitions Windows can read; left untouched (pass -FormatBlankDisk to format it). Using a folder instead." 'Yellow'
        return $null
    }
    $raw
}

# Where the workspace (every repo is a folder inside it) and Temp and Cache live: two full folder paths, asked in the user
# part before the UAC prompt (M.ORCH-T2620; they replace the two drive letters of M.ORCH-T2608). Each is kept with its
# trailing \ in $SetupFile as Workspace and TempFolder, and set as the user environment variables MINDATTIC_WORKSPACE and
# MINDATTIC_TEMP, which the other repos read (M.ORCH-T2619). A rerun doesn't ask; -ChooseFolders asks again, -Workspace /
# -TempFolder answer without asking. A folder that isn't there is created. While other repos still expect D:\Projects\MindAttic
# and R:\, a machine without D: (or R:) gets one mapped at every boot: see Ensure-DDrive and Ensure-RDrive.
$DrivesFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Setup\drives.json'

function Get-FixedDrives {
    @(Get-CimInstance Win32_Volume -Filter 'DriveType=3' -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Sort-Object DriveLetter | ForEach-Object {
        [pscustomobject]@{ Letter = $_.DriveLetter.Substring(0, 1).ToUpperInvariant(); Free = $_.FreeSpace; Size = $_.Capacity; Label = $_.Label }
    })
}

# A folder answer as a full local path ending in \ (quotes and spaces trimmed, environment variables expanded), or $null
# when it isn't an absolute path on a fixed drive of this machine or names a file.
function ConvertTo-SetupFolder([string]$path) {
    $p = [Environment]::ExpandEnvironmentVariables("$path".Trim().Trim('"', "'").Trim()).Replace('/', '\')
    if ($p -notmatch '^[A-Za-z]:(\\|$)') { return $null }
    if ($p.Length -eq 2) { $p += '\' }
    try { $p = [IO.Path]::GetFullPath($p) } catch { return $null }
    $p = $p.Substring(0, 1).ToUpperInvariant() + $p.Substring(1)
    $drive = New-Object IO.DriveInfo $p.Substring(0, 1)
    if (-not $drive.IsReady -or $drive.DriveType -ne [IO.DriveType]::Fixed) { return $null }
    if (-not $p.EndsWith('\')) { $p += '\' }
    if ([IO.File]::Exists($p.TrimEnd('\'))) { return $null }
    $p
}

# A folder path for a drive mapping or subst: no trailing \, except a drive root's (E: alone would mean E:'s current folder).
# On a command line pass the path with every trailing \ trimmed instead (a quoted "C:\x\" escapes its closing quote).
function Get-BareFolder([string]$folder) { if ($folder.Length -gt 3) { $folder.TrimEnd('\') } else { $folder } }

# The workspace and Temp and Cache folders as full paths ending in \ (a bad one stops setup), and the folders D: and R:
# are mapped to when the machine has no D: or R: of its own: a hidden <workspace drive>:\MindAttic-D holding a
# Projects\MindAttic junction to the workspace (never the whole drive), and the Temp and Cache folder itself.
function Set-DriveFolders {
    foreach ($name in 'Workspace', 'TempFolder') {
        $value = (Get-Variable -Name $name -Scope Script -ValueOnly -ErrorAction SilentlyContinue)
        if (-not $value) { continue }
        $folder = ConvertTo-SetupFolder $value
        if (-not $folder) { Fail "'$value' isn't a full folder path on one of this machine's fixed drives (like C:\Projects\MindAttic\)." }
        Set-Variable -Name $name -Scope Script -Value $folder
    }
    if ($script:Workspace) { $script:DFolder = "$($script:Workspace.Substring(0, 1)):\MindAttic-D" }
    if ($script:TempFolder) { $script:RFolder = Get-BareFolder $script:TempFolder }
}

function Read-FolderChoice([string]$question, [string]$default) {
    if ($NonInteractive) { Fail "-NonInteractive: '$question' has no answer; pass it (-Workspace / -TempFolder / -ReleaseFolder / -CacheFolder, or --workspace / --temp to orchestrator node install)." }
    Say ''
    Say $question 'Cyan'
    while ($true) {
        $answer = try { Read-Host "  Full folder path (Enter for $default)" } catch { Say "  No console to ask on; using $default." 'Yellow'; '' }
        if (-not "$answer".Trim().Trim('"', "'").Trim()) { return $default }
        $folder = ConvertTo-SetupFolder $answer
        if ($folder) { return $folder }
        Say "  '$answer' isn't a full folder path on one of this machine's fixed drives (like E:\Projects\MindAttic\); try again." 'Yellow'
    }
}

function Ensure-SetupFolder([string]$folder) {
    if (Test-Path -LiteralPath $folder -PathType Container) { return }
    $null = New-Item -ItemType Directory -Force -Path $folder
    Say "  Created $folder"
}

function Set-UserVariable([string]$name, [string]$value) {
    if ([Environment]::GetEnvironmentVariable($name, 'User') -ne $value) {
        [Environment]::SetEnvironmentVariable($name, $value, 'User')
        Say "  User environment variable $name set to $value"
    }
    Set-Item -Path "env:$name" -Value $value
}

# Sets $script:Workspace and $script:TempFolder (full paths ending in \), creates them, keeps them in $SetupFile and sets
# MINDATTIC_WORKSPACE and MINDATTIC_TEMP. Takes each from the options (-InstallDrive / -TempDrive, the older drive-letter
# form, too), else the saved answers (drives.json's drive letters are carried over), else asks; a machine that already
# has saved answers takes those without asking; with none, the proposals are C:\MindAttic\Projects\ and C:\MindAttic\
# (M.ORCH-T2729), and the Release and Cache folders default to <Temp>\Apps and <Temp>\Cache.
function Resolve-SetupFolders([switch]$ChooseFolders) {
    Step 'Folders'
    $savedSetup = try { if (Test-Path $SetupFile) { Get-Content $SetupFile -Raw | ConvertFrom-Json } } catch { $null }
    $savedDrives = try { if (Test-Path $DrivesFile) { Get-Content $DrivesFile -Raw | ConvertFrom-Json } } catch { $null }
    # The folders the drive-letter answers stood for: the drive itself when it was D: (R:), else its MindAttic-D (-R) folder.
    $fromLetter = { param($letter, $own, $ownFolder, $mapFolder)
        if ("$letter" -notmatch '^[A-Za-z]') { return $null }
        $l = "$letter".Substring(0, 1).ToUpperInvariant()
        if ($l -eq $own) { $ownFolder } else { "${l}:\$mapFolder" }
    }
    $sources = [ordered]@{
        Workspace  = @($script:Workspace, (& $fromLetter $script:InstallDrive 'D' 'D:\Projects\MindAttic\' 'MindAttic-D\Projects\MindAttic\'))
        TempFolder = @($script:TempFolder, (& $fromLetter $script:TempDrive 'R' 'R:\' 'MindAttic-R\'))
    }
    $saved = [ordered]@{
        Workspace  = @("$($savedSetup.Workspace)", (& $fromLetter $savedDrives.InstallDrive 'D' 'D:\Projects\MindAttic\' 'MindAttic-D\Projects\MindAttic\'))
        TempFolder = @("$($savedSetup.TempFolder)", (& $fromLetter $savedDrives.TempDrive 'R' 'R:\' 'MindAttic-R\'))
    }
    $fixedDrives = Get-FixedDrives
    # The defaults are C:-only (M.ORCH-T2729): C:\MindAttic\Projects\ and C:\MindAttic\, still offered at the prompt. A machine
    # is "known" (not asked) when setup.json or drives.json already holds both answers, not because D: and R: exist.
    $known = [bool](@($saved['Workspace'] | Where-Object { $_ }) -and @($saved['TempFolder'] | Where-Object { $_ }))
    $asked = $false

    foreach ($name in 'Workspace', 'TempFolder') {
        $value = $null
        $given = @($sources[$name] | Where-Object { $_ }) | Select-Object -First 1
        if ($given) {
            $value = ConvertTo-SetupFolder $given
            if (-not $value) { Fail "'$given' isn't a full folder path on one of this machine's fixed drives (like C:\Projects\MindAttic\)." }
        } else {
            $before = @($saved[$name] | Where-Object { $_ }) | Select-Object -First 1
            if ($before) {
                $value = ConvertTo-SetupFolder $before
                if (-not $value) { Say "The $name chosen before ($before) isn't on this machine's fixed drives any more; asking again." 'Yellow' }
            }
            $default = if ($value) { $value }
                elseif ($name -eq 'Workspace') { 'C:\MindAttic\Projects\' }
                else { 'C:\MindAttic\' }
            if ($ChooseFolders -or (-not $value -and -not $known)) {
                $question = if ($name -eq 'Workspace') { 'Workspace folder (every repo is a folder inside it)' } else { 'Temp and Cache folder' }
                $value = Read-FolderChoice $question $default
                $asked = $true
            } elseif (-not $value) { $value = $default }
        }
        Set-Variable -Name $name -Scope Script -Value $value
    }

    # The Release folder (MAT-T550): every deployed app's one flat Release build, <Release folder>\<repo>. Default <Temp>\Apps.
    $release = $null
    if ($script:ReleaseFolder) {
        $release = ConvertTo-SetupFolder $script:ReleaseFolder
        if (-not $release) { Fail "'$($script:ReleaseFolder)' isn't a full folder path on one of this machine's fixed drives (like R:\Apps\)." }
    } else {
        if ("$($savedSetup.ReleaseFolder)") {
            $release = ConvertTo-SetupFolder "$($savedSetup.ReleaseFolder)"
            if (-not $release) { Say "The Release folder chosen before ($($savedSetup.ReleaseFolder)) isn't on this machine's fixed drives any more; asking again." 'Yellow' }
        }
        $default = if ($release) { $release } else { "$($script:TempFolder)Apps\" }
        if ($ChooseFolders -or ($asked -and -not $release)) {
            $release = Read-FolderChoice 'Release folder (every app''s deployed Release build)' $default
        } elseif (-not $release) { $release = $default }
    }
    $script:ReleaseFolder = $release

    # The Cache folder (M.ORCH-T2729): where the persistent caches live (NuGet packages), default <Temp folder>\Cache.
    $cache = $null
    if ($script:CacheFolder) {
        $cache = ConvertTo-SetupFolder $script:CacheFolder
        if (-not $cache) { Fail "'$($script:CacheFolder)' isn't a full folder path on one of this machine's fixed drives (like C:\MindAttic\Cache\)." }
    } else {
        if ("$($savedSetup.CacheFolder)") {
            $cache = ConvertTo-SetupFolder "$($savedSetup.CacheFolder)"
            if (-not $cache) { Say "The Cache folder chosen before ($($savedSetup.CacheFolder)) isn't on this machine's fixed drives any more; asking again." 'Yellow' }
        }
        $default = if ($cache) { $cache } else { "$($script:TempFolder)Cache\" }
        if ($ChooseFolders -or ($asked -and -not $cache)) {
            $cache = Read-FolderChoice 'Cache folder (NuGet packages and other persistent caches)' $default
        } elseif (-not $cache) { $cache = $default }
    }
    $script:CacheFolder = $cache

    Ensure-SetupFolder $script:Workspace
    Ensure-SetupFolder $script:TempFolder
    Ensure-SetupFolder $script:ReleaseFolder
    Ensure-SetupFolder $script:CacheFolder
    Set-DriveFolders
    $merged = [ordered]@{}
    if ($savedSetup) { $savedSetup.PSObject.Properties | ForEach-Object { $merged[$_.Name] = $_.Value } }
    $merged['Workspace'] = $script:Workspace
    $merged['TempFolder'] = $script:TempFolder
    $merged['ReleaseFolder'] = $script:ReleaseFolder
    $merged['CacheFolder'] = $script:CacheFolder
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $SetupFile -Parent)
    [IO.File]::WriteAllText($SetupFile, ($merged | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
    Set-UserVariable 'MINDATTIC_WORKSPACE' $script:Workspace
    Set-UserVariable 'MINDATTIC_TEMP' $script:TempFolder
    Set-UserVariable 'MINDATTIC_RELEASE' $script:ReleaseFolder
    Set-UserVariable 'MINDATTIC_CACHE' $script:CacheFolder
    Set-UserVariable 'NUGET_PACKAGES' (Join-Path $script:CacheFolder 'NuGet')
    $how = if ($asked) { 'kept' } else { 'from the options, saved answers or defaults; kept' }
    Say "Workspace $($script:Workspace), Temp and Cache $($script:TempFolder), Release $($script:ReleaseFolder), Cache $($script:CacheFolder) ($how in $SetupFile; -ChooseFolders to change)." 'Green'
}

# Which GitHub account the workspace comes from and which topic marks its roster (M.ORCH-T2612), asked in the user part
# before the UAC prompt, like the folders. The answers are kept in $SetupFile as {GitHubOwner, Topic, Workspace}: the
# Launcher reads that file to clone a repo the first time a CLI is opened for it (M.LNCH-T235). -GitHubOwner / -Topic
# answer without asking; a machine that already has the workspace and no saved answers takes the defaults silently.
$SetupFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Setup\setup.json'
$DefaultGitHubOwner = 'mindattic'
$DefaultTopic = 'wip'

function Test-GitHubOwner([string]$name) { $name -match '^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$' }
function Test-GitHubTopic([string]$name) { $name -cmatch '^[a-z0-9][a-z0-9-]{0,49}$' }

function Read-SetupAnswer([string]$question, [string]$default, [scriptblock]$valid) {
    if ($NonInteractive) { Fail "-NonInteractive: '$question' has no answer; pass it (-GitHubOwner / -Topic, or --github-owner / --topic to orchestrator node install)." }
    while ($true) {
        $answer = try { Read-Host "  $question (Enter for $default)" } catch { Say "  No console to ask on; using $default." 'Yellow'; '' }
        $answer = "$answer".Trim()
        if (-not $answer) { return $default }
        if (& $valid $answer) { return $answer }
        Say "  '$answer' isn't valid there; try again." 'Yellow'
    }
}

# Sets $script:GitHubOwner and $script:Topic and writes $SetupFile (other keys in it are kept).
function Resolve-SetupSource {
    Step 'GitHub account and roster topic'
    $savedSetup = try { if (Test-Path $SetupFile) { Get-Content $SetupFile -Raw | ConvertFrom-Json } } catch { $null }
    $savedOwner = if ($savedSetup -and (Test-GitHubOwner "$($savedSetup.GitHubOwner)")) { "$($savedSetup.GitHubOwner)" }
    $savedTopic = if ($savedSetup -and (Test-GitHubTopic "$($savedSetup.Topic)")) { "$($savedSetup.Topic)" }
    $hasWorkspace = Test-Path (Join-Path $Workspace '.git')
    $asked = $false
    if (-not $script:GitHubOwner) {
        if ($savedOwner) { $script:GitHubOwner = $savedOwner }
        elseif ($hasWorkspace) { $script:GitHubOwner = $DefaultGitHubOwner }
        else {
            Say ''
            Say 'Which GitHub account holds the workspace and its repos?' 'Cyan'
            $script:GitHubOwner = Read-SetupAnswer 'GitHub account' $DefaultGitHubOwner ${function:Test-GitHubOwner}
            $asked = $true
        }
    }
    if (-not $script:Topic) {
        if ($savedTopic) { $script:Topic = $savedTopic }
        elseif ($hasWorkspace) { $script:Topic = $DefaultTopic }
        else {
            Say ''
            Say 'Which GitHub topic marks the repos to work on?' 'Cyan'
            $script:Topic = (Read-SetupAnswer 'Topic' $DefaultTopic { param($t) Test-GitHubTopic $t.ToLowerInvariant() }).ToLowerInvariant()
            $asked = $true
        }
    }
    $merged = [ordered]@{}
    if ($savedSetup) { $savedSetup.PSObject.Properties | ForEach-Object { $merged[$_.Name] = $_.Value } }
    $merged['GitHubOwner'] = $script:GitHubOwner
    $merged['Topic'] = $script:Topic
    $merged['Workspace'] = $Workspace
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $SetupFile -Parent)
    [IO.File]::WriteAllText($SetupFile, ($merged | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
    $how = if ($asked) { 'kept' } else { 'from the options, saved answers or defaults; kept' }
    Say "GitHub: $($script:GitHubOwner), roster topic '$($script:Topic)' ($how in $SetupFile; -GitHubOwner / -Topic to change)." 'Green'
}

# <root>\Projects\MindAttic as a directory junction to the workspace, so D:\Projects\MindAttic (still built into other
# repos) reaches it when D: is mapped to <root>. Nothing when the workspace is that folder itself.
function Ensure-WorkspaceLink([string]$root) {
    $link = Join-Path $root 'Projects\MindAttic'
    if ("$link\" -eq $Workspace) { return }
    $item = Get-Item -LiteralPath $link -Force -ErrorAction SilentlyContinue
    if ($item) {
        if ($item.LinkType -eq 'Junction' -and "$(@($item.Target)[0])".TrimEnd('\') -eq $Workspace.TrimEnd('\')) { return }
        Say "$link is there already and isn't a link to $Workspace; left as it is." 'Yellow'
        return
    }
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $link -Parent)
    $null = New-Item -ItemType Junction -Path $link -Value $Workspace.TrimEnd('\')
    Say "$link links to the workspace $Workspace."
}

# D: for the apps that still expect D:\Projects\MindAttic (M.ORCH-T2620): a real D: stays as it is; else a blank disk
# with -FormatBlankDisk, else the hidden folder $DFolder on the workspace's drive, mapped as D: at every boot, holding
# a Projects\MindAttic junction to the workspace (the drive itself is never mapped, which would show all of it as D:).
function Ensure-DDrive([switch]$FormatBlankDisk) {
    $optical = Get-CimInstance Win32_Volume -Filter "DriveLetter='D:'" -ErrorAction SilentlyContinue
    if ($optical -and $optical.DriveType -eq 5) {
        $free = @('Z:', 'Y:', 'X:', 'W:') | Where-Object { -not (Get-CimInstance Win32_Volume -Filter "DriveLetter='$_'") } | Select-Object -First 1
        Say "Moving the DVD drive from D: to $free."
        $optical | Set-CimInstance -Property @{ DriveLetter = $free }
    }
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices'
    $want = "\??\$DFolder"
    if (Test-Path 'D:\') {
        if ((Get-ItemProperty -Path $key -Name 'D:' -ErrorAction SilentlyContinue).'D:' -eq $want) { Ensure-WorkspaceLink $DFolder }
        elseif (-not (Test-Path 'D:\Projects\MindAttic')) {
            Say "D: is there already, so it stays as it is; apps that still expect D:\Projects\MindAttic won't find the workspace $Workspace there." 'Yellow'
            return
        }
        Say 'D: is there.'
        return
    }

    $raw = Get-BlankDisk -FormatBlankDisk:$FormatBlankDisk
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as D:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter D | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Projects' -Confirm:$false | Out-Null
        Ensure-WorkspaceLink 'D:\'
        return
    }
    # No spare disk: D: is $DFolder, mapped by Windows at every boot (a persistent subst); the user part maps it for this
    # sign-in too, so no restart is needed now.
    $null = New-Item -ItemType Directory -Force -Path $DFolder
    $folder = Get-Item -LiteralPath $DFolder -Force
    $folder.Attributes = $folder.Attributes -bor [IO.FileAttributes]::Hidden
    Ensure-WorkspaceLink $DFolder
    if ((Get-ItemProperty -Path $key -Name 'D:' -ErrorAction SilentlyContinue).'D:' -ne $want) {
        Set-ItemProperty -Path $key -Name 'D:' -Value $want
        Say "D: will be $DFolder at every boot (D:\Projects\MindAttic is the workspace $Workspace)."
    }
}

# R: for the deploy folder and member temp (deploy-lib.ps1's R:\MindAttic\Apps, TempRoot's R:\Temp, M.ORCH-T2537): the
# same pattern as Ensure-DDrive, one step later, so a second spare disk becomes R:; else R: is mapped straight to the
# Temp and Cache folder (never a hardcoded assumption that R: already exists).
function Ensure-RDrive([switch]$FormatBlankDisk) {
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices'
    $want = "\??\$RFolder"
    if (Test-Path 'R:\') {
        if ($TempFolder -notlike 'R:\*' -and (Get-ItemProperty -Path $key -Name 'R:' -ErrorAction SilentlyContinue).'R:' -ne $want) {
            Say "R: is there already, so it stays as it is (Temp and Cache are $TempFolder; R: is mapped to it only when there is no R:)." 'Yellow'
        } else { Say 'R: is there.' }
        return
    }

    $raw = Get-BlankDisk -FormatBlankDisk:$FormatBlankDisk
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as R:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter R | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Apps' -Confirm:$false | Out-Null
        return
    }
    # No spare disk left: R: is the Temp and Cache folder, mapped by Windows at every boot (a persistent subst), same as D:'s fallback.
    $null = New-Item -ItemType Directory -Force -Path $RFolder
    if ((Get-ItemProperty -Path $key -Name 'R:' -ErrorAction SilentlyContinue).'R:' -ne $want) {
        Set-ItemProperty -Path $key -Name 'R:' -Value $want
        Say "R: will be $RFolder at every boot."
    }
}

function Invoke-Native([string]$what, [scriptblock]$block) {
    & $block
    if ($LASTEXITCODE -ne 0) { Fail "$what (exit $LASTEXITCODE)" }
}

function Ensure-Claude {
    Step 'Claude Code'
    Update-PathFromRegistry
    $userBin = Join-Path $env:USERPROFILE '.local\bin'
    if (Test-Path $userBin) { $env:Path = "$userBin;$env:Path" }
    if (Has 'claude') { Say "Claude Code $(Get-NativeOutput { claude --version })"; return }
    Say 'Installing Claude Code (native installer)...'
    try { Invoke-Expression (Invoke-RestMethod 'https://claude.ai/install.ps1') } catch { Say "Native installer failed: $($_.Exception.Message); trying npm." 'Yellow' }
    if (Test-Path $userBin) { $env:Path = "$userBin;$env:Path" }
    if (-not (Has 'claude')) { & npm install -g '@anthropic-ai/claude-code' | Out-Null; Update-PathFromRegistry }
    if (-not (Has 'claude')) { Fail 'Claude Code could not be installed.' }
}

function Clone-Or-Pull([string]$remote, [string]$path) {
    if (Test-Path (Join-Path $path '.git')) {
        Invoke-Logged { git -C $path pull --ff-only -q }
        if ($LASTEXITCODE -ne 0) { Say "  $(Split-Path $path -Leaf): couldn't fast-forward (local changes?); left as it is." 'Yellow' }
        return
    }
    Say "  cloning $remote"
    Invoke-Native "git clone $remote" { git clone -q $remote $path }
}

# A file of the agent standard in the workspace: MindAttic.Agency's, else the older mindattic-agent-standard copy's (M.ORCH-T5584).
function Get-StandardFile([string]$relative) {
    $file = Join-Path $Workspace "MindAttic.Agency\$relative"
    $copy = Join-Path $Workspace "mindattic-agent-standard\$relative"
    if (-not (Test-Path $file) -and (Test-Path $copy)) { $copy } else { $file }
}

function Install-App([string]$repo, [string]$script = 'run.ps1') {
    $path = Join-Path (Join-Path $Workspace $repo) $script
    if (-not (Test-Path $path)) { Say "  $repo has no $script; skipped." 'Yellow'; return }
    Say "  $repo ($script)..."
    # run.ps1 with no arguments opens its interactive menu, which would wait forever for a key (M.ORCH-T2610).
    # Two plain calls, not a splat: `if` hands back a one-element array as a bare string, and splatting that string to
    # powershell.exe garbled its arguments, so every run.ps1 failed at once.
    if ($script -eq 'run.ps1') { Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $path -Redeploy } }
    else { Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $path } }
    if ($LASTEXITCODE -ne 0) { Fail "$repo's $script failed (exit $LASTEXITCODE); the log is $Log." }
}

# D: and R: for this sign-in when Ensure-DDrive / Ensure-RDrive mapped them to folders (Windows maps them at every boot after).
function Mount-MappedDrives {
    if (-not (Test-Path 'D:\') -and (Test-Path $DFolder)) {
        & subst D: $DFolder
        Say "D: mapped to $DFolder for this sign-in (Windows maps it at every boot from now on)."
    }
    if (-not (Test-Path 'D:\')) { Fail 'There is no D: drive. Run this script again (it maps one), or add a second disk.' }
    if (-not (Test-Path 'R:\') -and (Test-Path $RFolder)) {
        & subst R: $RFolder
        Say "R: mapped to $RFolder for this sign-in (Windows maps it at every boot from now on)."
    }
    if (-not (Test-Path 'R:\')) { Fail 'There is no R: drive. Run this script again (it maps one), or add a second disk.' }
}

# The mesh transport's inbound firewall rules (M.ORCH-T4478, docs/electron/mesh-transport.md section 11.1): UDP MeshQuicPort
# (QUIC links, mutual TLS), UDP 7447 (signed LAN announcements, from the local subnet only) and UDP MeshPunchPort (hole punch),
# on the Private and Domain profiles only. The ports are the node's settings as the running gateway was given them (its
# gateway.json), or the defaults when it hasn't run.
$MeshTransportRuleGroup = 'MindAttic mesh transport'
$MeshLanAnnouncePort = 7447

function Get-MeshTransportPorts {
    $ports = @{ Quic = 7445; Punch = 7448 }
    # The gateway's folder is the engine's, the Orchestrator's, always (M.ORCH-T4966).
    $local = Join-Path $env:LOCALAPPDATA 'MindAttic\MindAttic.Orchestrator'
    $status = Join-Path $local 'gateway\gateway.json'
    $config = try { [string](Get-Content $status -Raw -ErrorAction Stop | ConvertFrom-Json).Config } catch { '' }
    $words = @($config -split '\s+' | Where-Object { $_ })
    for ($i = 0; $i -lt $words.Count - 1; $i++) {
        $n = 0
        if (-not [int]::TryParse($words[$i + 1], [ref]$n) -or $n -lt 1024 -or $n -gt 65535) { continue }
        if ($words[$i] -eq '--mesh-quic-port') { $ports.Quic = $n }
        elseif ($words[$i] -eq '--mesh-punch-port') { $ports.Punch = $n }
    }
    $ports
}

function Get-MeshTransportRules([int]$quicPort, [int]$punchPort) {
    @(
        @{ Name = "$MeshTransportRuleGroup QUIC (UDP $quicPort)"; Port = $quicPort; Remote = 'Any' },
        @{ Name = "$MeshTransportRuleGroup LAN (UDP $MeshLanAnnouncePort)"; Port = $MeshLanAnnouncePort; Remote = 'LocalSubnet' },
        @{ Name = "$MeshTransportRuleGroup punch (UDP $punchPort)"; Port = $punchPort; Remote = 'Any' }
    )
}

# Whether any of the three rules is missing (read-only, so it runs without administrator rights).
function Test-MeshTransportFirewall([int]$quicPort, [int]$punchPort) {
    foreach ($r in Get-MeshTransportRules $quicPort $punchPort) {
        if (-not (Get-NetFirewallRule -DisplayName $r.Name -ErrorAction SilentlyContinue)) { return $false }
    }
    $true
}

# Adds the missing rules and removes the group's rules for ports no longer in the settings. Needs administrator rights.
function Set-MeshTransportFirewall([int]$quicPort, [int]$punchPort) {
    $rules = Get-MeshTransportRules $quicPort $punchPort
    $wanted = $rules | ForEach-Object { $_.Name }
    Get-NetFirewallRule -Group $MeshTransportRuleGroup -ErrorAction SilentlyContinue |
        Where-Object { $wanted -notcontains $_.DisplayName } |
        ForEach-Object { Remove-NetFirewallRule -Name $_.Name; Say "Firewall: removed '$($_.DisplayName)'." }
    foreach ($r in $rules) {
        if (Get-NetFirewallRule -DisplayName $r.Name -ErrorAction SilentlyContinue) { continue }
        New-NetFirewallRule -DisplayName $r.Name -Group $MeshTransportRuleGroup -Direction Inbound -Action Allow -Protocol UDP `
            -LocalPort $r.Port -RemoteAddress $r.Remote -Profile Private, Domain | Out-Null
        Say "Firewall: inbound UDP $($r.Port) allowed on Private and Domain networks$(if ($r.Remote -ne 'Any') { ', from the local subnet only' }) ('$($r.Name)')."
    }
}

# Removes every mesh transport rule. Needs administrator rights.
function Remove-MeshTransportFirewall {
    $rules = @(Get-NetFirewallRule -Group $MeshTransportRuleGroup -ErrorAction SilentlyContinue)
    foreach ($r in $rules) { Remove-NetFirewallRule -Name $r.Name; Say "Firewall: removed '$($r.DisplayName)'." }
    if ($rules.Count -eq 0) { Say 'Firewall: no mesh transport rule to remove.' }
}