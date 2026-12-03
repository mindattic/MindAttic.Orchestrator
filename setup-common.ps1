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

function Install-Package([string]$id, [string]$name, [string]$override) {
    $listed = winget list --id $id -e --accept-source-agreements 2>$null | Out-String
    if ($LASTEXITCODE -eq 0 -and $listed -match [regex]::Escape($id)) { Say "$name is installed."; return }
    Say "Installing $name ($id)..."
    $wargs = @('install', '--id', $id, '-e', '--silent', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity')
    if ($override) { $wargs += @('--override', $override) }
    & winget @wargs | Out-Null
    # 0 ok; -1978335189 already installed / no newer; -1978335135 already installed.
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189 -and $LASTEXITCODE -ne -1978335135) { Say "winget couldn't install $name (exit $LASTEXITCODE); see above." 'Yellow' }
}

function Ensure-DDrive {
    $optical = Get-CimInstance Win32_Volume -Filter "DriveLetter='D:'" -ErrorAction SilentlyContinue
    if ($optical -and $optical.DriveType -eq 5) {
        $free = @('Z:', 'Y:', 'X:', 'W:') | Where-Object { -not (Get-CimInstance Win32_Volume -Filter "DriveLetter='$_'") } | Select-Object -First 1
        Say "Moving the DVD drive from D: to $free."
        $optical | Set-CimInstance -Property @{ DriveLetter = $free }
    }
    if (Test-Path 'D:\') { Say 'D: is there.'; return }

    $raw = Get-Disk | Where-Object { $_.PartitionStyle -eq 'RAW' -and -not $_.IsBoot -and -not $_.IsSystem } | Select-Object -First 1
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as D:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter D | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Projects' -Confirm:$false | Out-Null
        return
    }
    # No spare disk: D: is C:\MindAttic-D, mapped by Windows at every boot (a persistent subst); the user part maps it for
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
function Ensure-RDrive {
    if (Test-Path 'R:\') { Say 'R: is there.'; return }

    $raw = Get-Disk | Where-Object { $_.PartitionStyle -eq 'RAW' -and -not $_.IsBoot -and -not $_.IsSystem } | Select-Object -First 1
    if ($raw) {
        Say "Formatting the blank disk $($raw.Number) ($([math]::Round($raw.Size / 1GB)) GB) as R:."
        Initialize-Disk -Number $raw.Number -PartitionStyle GPT
        New-Partition -DiskNumber $raw.Number -UseMaximumSize -DriveLetter R | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Apps' -Confirm:$false | Out-Null
        return
    }
    # No spare disk left: R: is C:\MindAttic-R, mapped by Windows at every boot (a persistent subst), same as D:'s fallback.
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
    if (Has 'claude') { Say "Claude Code $(& claude --version 2>$null)"; return }
    Say 'Installing Claude Code (native installer)...'
    try { Invoke-Expression (Invoke-RestMethod 'https://claude.ai/install.ps1') } catch { Say "Native installer failed: $($_.Exception.Message); trying npm." 'Yellow' }
    if (Test-Path $userBin) { $env:Path = "$userBin;$env:Path" }
    if (-not (Has 'claude')) { & npm install -g '@anthropic-ai/claude-code' | Out-Null; Update-PathFromRegistry }
    if (-not (Has 'claude')) { Fail 'Claude Code could not be installed.' }
}

function Clone-Or-Pull([string]$remote, [string]$path) {
    if (Test-Path (Join-Path $path '.git')) {
        & git -C $path pull --ff-only -q 2>&1 | Out-Null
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
    & powershell -NoProfile -ExecutionPolicy Bypass -File $path *>> $Log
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