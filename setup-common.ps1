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

# Which drive holds the installation (the workspace and apps, seen as D:) and which holds Temp and Cache (seen as R:),
# asked in the user part before the UAC prompt (M.ORCH-T2608). A chosen drive that isn't D: (or R:) itself gets the
# folder <drive>:\MindAttic-D (or -R), mapped as D: (or R:) at every boot. The answers are kept in $DrivesFile, so a
# rerun doesn't ask; -ChooseDrives asks again, -InstallDrive / -TempDrive answer without asking.
$DrivesFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Setup\drives.json'

function Get-FixedDrives {
    @(Get-CimInstance Win32_Volume -Filter 'DriveType=3' -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Sort-Object DriveLetter | ForEach-Object {
        [pscustomobject]@{ Letter = $_.DriveLetter.Substring(0, 1).ToUpperInvariant(); Free = $_.FreeSpace; Size = $_.Capacity; Label = $_.Label }
    })
}

# The folders D: and R: are mapped to, from the chosen drives (C:\MindAttic-D and -R when none was chosen).
function Set-DriveFolders {
    if ($script:InstallDrive) { $script:DFolder = "$($script:InstallDrive):\MindAttic-D" }
    if ($script:TempDrive) { $script:RFolder = "$($script:TempDrive):\MindAttic-R" }
}

function Read-DriveChoice([string]$question, $drives, [string]$default) {
    Say ''
    Say $question 'Cyan'
    for ($i = 0; $i -lt $drives.Count; $i++) {
        $d = $drives[$i]
        $mark = if ($d.Letter -eq $default) { '   (default)' } else { '' }
        Say ("  {0}. {1}:  {2,6:N0} GB free of {3:N0} GB  {4}{5}" -f ($i + 1), $d.Letter, ($d.Free / 1GB), ($d.Size / 1GB), $d.Label, $mark)
    }
    while ($true) {
        $answer = try { Read-Host "  Number or drive letter (Enter for $default)" } catch { Say "  No console to ask on; using $default." 'Yellow'; '' }
        $answer = "$answer".Trim().TrimEnd('\').TrimEnd(':')
        if (-not $answer) { return $default }
        if ($answer -match '^\d+$' -and [int]$answer -ge 1 -and [int]$answer -le $drives.Count) { return $drives[[int]$answer - 1].Letter }
        if ($answer.Length -eq 1 -and ($drives.Letter -contains $answer.ToUpperInvariant())) { return $answer.ToUpperInvariant() }
        Say '  That isn''t one of the drives above; try again.' 'Yellow'
    }
}

# Sets $script:InstallDrive and $script:TempDrive (each a letter, or empty when D: and R: are there and nothing was chosen)
# and the folders they map to. Asks only when nothing answers it already.
function Resolve-SetupDrives([switch]$ChooseDrives) {
    Step 'Drives'
    $drives = Get-FixedDrives
    $fix = { param($l) if ($l) { "$l".Substring(0, 1).ToUpperInvariant() } }
    $script:InstallDrive = & $fix $script:InstallDrive
    $script:TempDrive = & $fix $script:TempDrive
    foreach ($l in @($script:InstallDrive, $script:TempDrive) | Where-Object { $_ }) {
        if (-not (Test-Path "${l}:\")) { Fail "There is no ${l}: drive on this machine." }
    }
    $saved = try { if (Test-Path $DrivesFile) { Get-Content $DrivesFile -Raw | ConvertFrom-Json } } catch { $null }
    if ($saved -and -not ((Test-Path "$($saved.InstallDrive):\") -and (Test-Path "$($saved.TempDrive):\"))) {
        Say "The drives chosen before ($($saved.InstallDrive): and $($saved.TempDrive):) aren't both here any more; asking again." 'Yellow'
        $saved = $null
    }

    if (-not $ChooseDrives -and -not ($script:InstallDrive -and $script:TempDrive)) {
        if ($saved) {
            if (-not $script:InstallDrive) { $script:InstallDrive = $saved.InstallDrive }
            if (-not $script:TempDrive) { $script:TempDrive = $saved.TempDrive }
            Say "Installation on $($script:InstallDrive):, Temp and Cache on $($script:TempDrive): (chosen before, kept in $DrivesFile; -ChooseDrives to change)."
            Set-DriveFolders
            return
        }
        if ((Test-Path 'D:\') -and (Test-Path 'R:\')) {
            Say 'D: and R: are there already; using them as they are (-ChooseDrives to pick other drives).'
            Set-DriveFolders
            return
        }
    }

    if (-not $drives.Count) { Fail 'No fixed drives found to install on.' }
    $largest = ($drives | Sort-Object Free -Descending | Select-Object -First 1).Letter
    $defaultFor = { param($letter) if ($drives.Letter -contains $letter) { $letter } else { $largest } }
    if (-not $script:InstallDrive) {
        $default = if ($saved -and -not $ChooseDrives) { $saved.InstallDrive } else { & $defaultFor 'D' }
        $script:InstallDrive = Read-DriveChoice 'Which drive should hold the installation (the workspace and apps; it is used as D:)?' $drives $default
    }
    if (-not $script:TempDrive) {
        $script:TempDrive = Read-DriveChoice 'Which drive should hold Temp and Cache (and the deployed apps; it is used as R:)?' $drives (& $defaultFor 'R')
    }
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $DrivesFile -Parent)
    [IO.File]::WriteAllText($DrivesFile, ([ordered]@{ InstallDrive = $script:InstallDrive; TempDrive = $script:TempDrive } | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
    Set-DriveFolders
    Say "Drives: installation on $($script:InstallDrive):, Temp and Cache on $($script:TempDrive): (kept in $DrivesFile; -ChooseDrives to change)." 'Green'
}

# Which GitHub account the workspace comes from and which topic marks its roster (M.ORCH-T2612), asked in the user part
# before the UAC prompt, like the drives. The answers are kept in $SetupFile as {GitHubOwner, Topic, Workspace}: the
# Launcher reads that file to clone a repo the first time a CLI is opened for it (M.LNCH-T235). -GitHubOwner / -Topic
# answer without asking; a machine that already has the workspace and no saved answers takes the defaults silently.
$SetupFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Setup\setup.json'
$DefaultGitHubOwner = 'mindattic'
$DefaultTopic = 'wip'

function Test-GitHubOwner([string]$name) { $name -match '^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$' }
function Test-GitHubTopic([string]$name) { $name -cmatch '^[a-z0-9][a-z0-9-]{0,49}$' }

function Read-SetupAnswer([string]$question, [string]$default, [scriptblock]$valid) {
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

function Ensure-DDrive([switch]$FormatBlankDisk) {
    $optical = Get-CimInstance Win32_Volume -Filter "DriveLetter='D:'" -ErrorAction SilentlyContinue
    if ($optical -and $optical.DriveType -eq 5) {
        $free = @('Z:', 'Y:', 'X:', 'W:') | Where-Object { -not (Get-CimInstance Win32_Volume -Filter "DriveLetter='$_'") } | Select-Object -First 1
        Say "Moving the DVD drive from D: to $free."
        $optical | Set-CimInstance -Property @{ DriveLetter = $free }
    }
    if (Test-Path 'D:\') {
        if ($InstallDrive -and $InstallDrive -ne 'D' -and (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices' -Name 'D:' -ErrorAction SilentlyContinue).'D:' -ne "\??\$DFolder") {
            Say "D: is there already, so it stays as it is (the chosen drive $InstallDrive`: is used only when there is no D:)." 'Yellow'
        } else { Say 'D: is there.' }
        return
    }
    if ($DFolder -like 'D:*') { Fail 'D: was chosen for the installation, but there is no D: drive. Run this again with -ChooseDrives.' }

    $raw = Get-BlankDisk -FormatBlankDisk:$FormatBlankDisk
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as D:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter D | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Projects' -Confirm:$false | Out-Null
        return
    }
    # No spare disk: D: is <chosen drive>:\MindAttic-D (C: when none was chosen), mapped by Windows at every boot (a persistent subst); the user part maps it for
    # this sign-in too, so no restart is needed now.
    $null = New-Item -ItemType Directory -Force -Path $DFolder
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices'
    $want = "\??\$DFolder"
    if ((Get-ItemProperty -Path $key -Name 'D:' -ErrorAction SilentlyContinue).'D:' -ne $want) {
        Set-ItemProperty -Path $key -Name 'D:' -Value $want
        Say "D: will be $DFolder at every boot (no spare disk to give it)."
    }
}

# R: for the deploy folder and member temp (deploy-lib.ps1's R:\MindAttic\Apps, TempRoot's R:\Temp, M.ORCH-T2537): the
# same pattern as Ensure-DDrive, one step later, so a second spare disk becomes R: and a lone one is split between the
# two by folder instead (never a hardcoded assumption that R: already exists).
function Ensure-RDrive([switch]$FormatBlankDisk) {
    if (Test-Path 'R:\') {
        if ($TempDrive -and $TempDrive -ne 'R' -and (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices' -Name 'R:' -ErrorAction SilentlyContinue).'R:' -ne "\??\$RFolder") {
            Say "R: is there already, so it stays as it is (the chosen drive $TempDrive`: is used only when there is no R:)." 'Yellow'
        } else { Say 'R: is there.' }
        return
    }
    if ($RFolder -like 'R:*') { Fail 'R: was chosen for Temp and Cache, but there is no R: drive. Run this again with -ChooseDrives.' }

    $raw = Get-BlankDisk -FormatBlankDisk:$FormatBlankDisk
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as R:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter R | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Apps' -Confirm:$false | Out-Null
        return
    }
    # No spare disk left: R: is <chosen drive>:\MindAttic-R (C: when none was chosen), mapped by Windows at every boot (a persistent subst), same as D:'s fallback.
    $null = New-Item -ItemType Directory -Force -Path $RFolder
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\DOS Devices'
    $want = "\??\$RFolder"
    if ((Get-ItemProperty -Path $key -Name 'R:' -ErrorAction SilentlyContinue).'R:' -ne $want) {
        Set-ItemProperty -Path $key -Name 'R:' -Value $want
        Say "R: will be $RFolder at every boot (no spare disk to give it)."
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