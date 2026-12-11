# Cross-platform audit

What in the Orchestrator only runs on Windows, so the Electron app (feature M.ORCH-T3824, Runs on macOS and Linux)
knows what has to change before a node runs on macOS or Linux. Story M.ORCH-T3841; the plan built from this list is
M.ORCH-T3910. Nothing here changes code.

## Plan

M.ORCH-T3910. How the rows below become work: the seams and where they live, how the projects target each OS, how each
OS's build is made and deployed, and which task takes each row.

### Owner decisions

- **First non-Windows node: mindattic-01 (Linux), decided 2026-12-09 (M.ORCH-T4482).** It runs the Rendezvous, so the
  chain that matters first is the Platform project (M.ORCH-T3936), secrets (M.ORCH-T3951), Core building for Linux
  (M.ORCH-T3984), Term and TermHost (M.ORCH-T3995), the other hosts (M.ORCH-T3997) and systemd (M.ORCH-T3972).
- **Still open: where macOS builds are made and signed.** A macOS package can only be built, signed and notarised on a Mac
  with an Apple Developer ID. The plan assumes a GitHub-hosted macOS runner (M.ORCH-T3999) and the owner's Developer ID
  (M.ORCH-T3959); neither exists yet.

### Seams

One new project, `src/MindAttic.Orchestrator.Platform` (plain `net10.0`, M.ORCH-T3936), holds every seam's interface,
its Windows implementation (today's code moved there) and its macOS and Linux implementations. `OsKind` says which OS
this is, and the `Platform` registry hands out the implementation for it. Core, Term, TermHost and the hosts call the
interfaces, never the OS APIs.

| Seam | Interface | Folder | Tasks |
|---|---|---|---|
| pty | `IPseudoTerminal` | `Pty/` (`Windows/ConPty`, `Unix/UnixPty` over libc `forkpty`) | M.ORCH-T3949, M.ORCH-T3968 |
| secrets | `ISecretProtector` | `Secrets/` (DPAPI; Keychain; Secret Service or a 0600 key file) | M.ORCH-T3951, M.ORCH-T3969 |
| user-only files | `UserOnlyFile` | `Files/` (ACLs; `File.SetUnixFileMode` 0600/0700) | M.ORCH-T3952 |
| paths | `IPlatformPaths` | `Paths/` (folder roots, exe names via one `AppExes.FileName`) | M.ORCH-T3954, M.ORCH-T3970 |
| process | `IProcessPlatform` | `Processes/` (WMI and Toolhelp; `/proc`; `ps` and `proc_pidinfo`) | M.ORCH-T3953 |
| ipc | `Ipc/` helpers | Unix socket files with owner, group and mode for the ACL'd pipes | M.ORCH-T3950, M.ORCH-T4633 |
| machine readings | `IMachineReadings` | `Machine/` (kernel32; `/proc`; `host_statistics64`) | M.ORCH-T3955 |
| service install | `IServiceInstaller` | `Services/` (Run key and scheduled tasks; launchd; `systemd --user`) | M.ORCH-T3957, M.ORCH-T3971, M.ORCH-T3972 |
| registry, desktop only | none | stays in its caller, fenced by `OperatingSystem.IsWindows()`, and reported as a capability | M.ORCH-T3956 |

### Targeting

Plain `net10.0` with OS checks, not multi-targeting. The trial build compiled every project under `net10.0`, so the work
is guarding rows, not forking code; one target keeps one build per runtime identifier (`win-x64`, `linux-x64`,
`linux-arm64`, `osx-arm64`) instead of a second compile of everything. The platform compatibility analyzer (CA1416) is
an error in Platform, Core, Term, TermHost, Gateway, UiHost, Daemon, Cli and Rendezvous, so an unguarded Windows call fails
the build. The WPF, WinUI and MAUI frontends stay `-windows`; the frozen WPF app and TermViewer are Windows-only for good.

### Build and deploy

- **Windows** builds as today on SnowCrash (`run.ps1`).
- **Linux** host binaries cross-publish on SnowCrash: `dotnet publish -r linux-x64` (and `linux-arm64`) needs no Linux
  machine, and the pty calls libc through P/Invoke, so no native shim is compiled. The Electron Linux packages (AppImage
  and deb) build on the Linux CI runner (M.ORCH-T3940, M.ORCH-T3999). `run.ps1`, `release.ps1` and `version.ps1` run under
  `pwsh` on every OS (M.ORCH-T3973).
- **macOS** host binaries cross-publish the same way (`-r osx-arm64`), but the app bundle, signing and notarisation need
  the macOS runner (M.ORCH-T3959).
- **Mesh deploy** (M.ORCH-T3937): each node publishes its OS and CPU with its presence; a release holds one folder per
  runtime identifier, and the deploy channel stages the folder that fits the receiving node. Install and start at logon
  go through the service-install seam (M.ORCH-T3987). The layout (M.ORCH-T4752): this machine's own deployed build,
  `<release folder>\<app>`, is the build for its own runtime identifier; a build for another is `<release folder>\<rid>\<app>`
  with its own `.publish.json`. `mesh deploy` ships each node the folder for the runtime identifier its heartbeat reports
  (or that its refusal names), and skips a node with a line saying so when no clean build of that commit for its runtime
  identifier was made. A node that reports none gets this machine's build, as before.

### Every audit row's task

Core:

| Audit rows | Task |
|---|---|
| Project: the TFM | M.ORCH-T3984 |
| Project: `AllowUnsafeBlocks`, `System.Management` | M.ORCH-T3953 |
| pty: TerminalPanes | M.ORCH-T3953 |
| pty: TermSendKeys clipboard | M.ORCH-T3956 (ShellApi's clipboard off Windows) |
| secrets: NodeKeys, MeshCa, MeshInstallKey, LoginTokens `CryptProtectData` | M.ORCH-T3951, M.ORCH-T3969 |
| secrets: LoginTokens' generated launcher | M.ORCH-T4260 |
| user-only files: MeshInstallKey, NodeKeys | M.ORCH-T3952 |
| user-only files: HubPolicy | M.ORCH-T3956 |
| paths: DiskVolumes, DiskWatch | M.ORCH-T3955 |
| paths: LocalNuGet (MilestoneAcceptance, MachineSetup), ClaudeExe, TermLauncher, ProcessTree, BackgroundJobs, TestTermHostReaper, HostSessionScanner, BranchQueue, MeshBuildReport, Installer exe names | M.ORCH-T3954 |
| paths: GatewayTokenReminders | M.ORCH-T3970 (and a note for MindAttic.Psst's window) |
| paths: AccountDirs `open-login.cmd`, AgentGate's hook | M.ORCH-T4260 |
| paths: Installer per-user folder | M.ORCH-T3987 |
| paths: OrchestratorOptions and the other release exe names | M.ORCH-T3956 |
| paths: ProcessReaper trimming, MemoryGuard; LegacyExeMigration | not needed |
| process: every WMI row, ProcessTree, ProcessReaper handles and times, the `cmd.exe /c` rows (ReleaseSmoke, DiffReview, BackgroundAgent) | M.ORCH-T3953 |
| process: HostSessionScanner `CommandLineToArgvW`; MeshDoctor (guarded) | not needed |
| process: SqlServerKeeper | M.ORCH-T3956 |
| process: AccountDirs status line and scripts, BranchQueue, WorkspaceBootstrap | M.ORCH-T4260 |
| process: AccountDirs junctions | M.ORCH-T3970 |
| ipc: every `Mutex` and plain named-pipe row | not needed (works on Unix as is) |
| ipc: FallbackViewers events and wait, SingleInstance events | M.ORCH-T3956 (WPF only) |
| ipc: Installer exit event | M.ORCH-T3987 |
| ipc: MeshPoker | M.ORCH-T4633 |
| machine readings: MachineHealth memory and page file, MeshResources, MemoryReclaim, TempRootCheck | M.ORCH-T3955 |
| machine readings: AgentGate's hook | M.ORCH-T4260 |
| service install: Installer Run key | M.ORCH-T3957, M.ORCH-T3971, M.ORCH-T3972 |
| service install: Installer shortcuts, MachineSetup PATH | M.ORCH-T3987 |
| service install: MachineSetup shims and launcher | M.ORCH-T4260 |
| service install: schtasks cleanup, LegacyExeMigration, `WM_SETTINGCHANGE`, the kit's settings folders | not needed |
| registry: LoginBrowser (both rows) | M.ORCH-T3956 (the default handler off Windows) |
| desktop only: Foreground, SessionControl's Explorer | M.ORCH-T3956 |
| desktop only: SingleInstance `AllowSetForegroundWindow` | not needed |

Hosts and CLI:

| Audit rows | Task |
|---|---|
| Projects: Term and TermHost TFMs | M.ORCH-T3995 |
| Projects: Gateway, UiHost, Daemon, Cli and Rendezvous TFMs | M.ORCH-T3997 |
| Projects: the ConPTY package; pty: Native, TermSession, HostOptions shell and command search | M.ORCH-T3949, M.ORCH-T3968 |
| pty: GatewayMirrorProbe | M.ORCH-T3970 |
| secrets: TermMemberCredentials | M.ORCH-T3956 (hub members are Windows accounts) |
| secrets: RendezvousOptions | M.ORCH-T3951, M.ORCH-T3969 |
| user-only files and ipc: TermPipeAcl, HostPipes (ACL'd pipe and elevation), HostOptions `--peer`, TermSession, Gateway's SID peer, GatewayMemberHosts' pipe | M.ORCH-T3950 |
| user-only files and ipc: GatewayMemberHosts folder | M.ORCH-T3952 |
| user-only files and ipc: MemberHost | M.ORCH-T3956 |
| user-only files and ipc: Registration's account name | M.ORCH-T3983 |
| user-only files and ipc: the plain pipes and every `Mutex` | not needed |
| user-only files and ipc: `ui watch`'s event | M.ORCH-T4633 |
| process: JobObject | M.ORCH-T3949 |
| process: Breakaway | M.ORCH-T3983 |
| process: GatewayMemberHosts `CreateProcessWithLogonW` | M.ORCH-T3956 |
| process: NodeExecCommand, NodeUpdateCommand, NodeCommands (elevation, ssh, remote PowerShell) | M.ORCH-T4634 |
| process: SoakCommand, TicketsRunner | M.ORCH-T3954 |
| paths: SetupConfig, TermGateway, TermHostInstalls, TermMemberHosts | M.ORCH-T3954 |
| paths: TermTailscale | not needed (Tailscale is being retired, M.ORCH-T3710) |
| paths: DbCutoverCommand, the help texts | M.ORCH-T3970 |
| paths: NodeCommands folder check and invite file | M.ORCH-T4634 |
| service install: Rendezvous `UseWindowsService` | M.ORCH-T3972 (`UseSystemd()` beside it) |

The scripts and packaging audit (M.ORCH-T3881) adds its own section; its rows join this table when it lands.

## How it was found

- **Search.** One ripgrep over every `.cs` and `.csproj` of the project for: `DllImport`, `LibraryImport`,
  `ProtectedData`, `DataProtectionScope`, `Microsoft.Win32`, `Registry.`, `schtasks`, `powershell`, `cmd.exe`,
  `FileSecurity`, `DirectorySecurity`, `WindowsIdentity`, `WindowsPrincipal`, `Local\`, `Global\`,
  `System.Management`, `ManagementObject`, `NamedPipe`, `SupportedOSPlatform`, `ConPty`, `CreatePseudoConsole`,
  `ServiceBase`, `UseWindowsService`, `net*-windows`, drive letters (`X:\`), `".exe`/`.exe"`, `.cmd"`, `kernel32`,
  `user32`, `advapi32`, `ntdll`, `APPDATA`, `LOCALAPPDATA`, `SpecialFolder`, `OperatingSystem.IsWindows`,
  `RuntimeInformation` and `Mutex`.
- **Trial build.** A copy of the projects outside the checkout (bin and obj left out), each `.csproj` retargeted from
  `net10.0-windows` to `net10.0`, built with `TreatWarningsAsErrors=false`. Nothing failed to compile: every
  Windows-only call surfaced as a CA1416 warning ("reachable on all platforms"), and those added the COM ProgIDs,
  named `EventWaitHandle`s, `NTAccount` and the security-descriptor types the search alone missed. A P/Invoke
  compiles everywhere and fails only when called, so the search, not the build, is what finds those.

## Seams

Each row names the seam a portable version would go behind:

| Seam | What it covers |
|---|---|
| pty | pseudoconsoles and the console a CLI runs in |
| secrets | data sealed to the user or machine (DPAPI today) |
| user-only files | files and folders only this account may read (ACLs today) |
| paths | folder roots, drive letters, `.exe` names |
| process | starting shells, finding, walking and killing processes, job objects |
| ipc | named pipes, named mutexes and named events between this machine's processes |
| machine readings | memory, CPU, disk, page file, temp roots |
| service install | start-at-logon, scheduled tasks, Windows services, shortcuts, PATH |
| registry | settings read from or written to the registry |
| desktop only | the Windows shell and window manager: foreground windows, clipboard, Explorer |

"macOS/Linux" says whether a node there needs the behaviour, and how it would get it.

Facts that apply to many rows:

- `Environment.SpecialFolder.ApplicationData` and `LocalApplicationData` are portable: .NET maps them to
  `~/.config` and `~/.local/share` on Unix, and `UserProfile` to `$HOME`. Uses of them are rows only when the folder
  has no Unix meaning (`Windows`, `ProgramFiles`, `Programs`, `Startup`, `Desktop`); doc comments that spell a path
  as `%APPDATA%\...` are false hits.
- `NamedPipeServerStream`/`NamedPipeClientStream` work on Unix, as Unix domain sockets under the temp folder, and
  `PipeOptions.CurrentUserOnly` checks the peer's uid there. What doesn't port is a pipe made with an ACL
  (`NamedPipeServerStreamAcl`, `CreateNamedPipeW`) or a pipe another user's session must reach.
- A named `Mutex` works on Unix (.NET keeps it under `/tmp/.dotnet/shm`, `Global\` across sessions, `Local\` per
  session), but a named `EventWaitHandle` throws `PlatformNotSupportedException`.
- The trial build compiled under plain `net10.0`, so moving the TFM is a matter of guarding the rows below, not of
  rewriting them first.

## Core

`src/MindAttic.Orchestrator.Core` (M.ORCH-T3878). Paths are relative to that folder.

### Project

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| MindAttic.Orchestrator.Core.csproj:4 | `net10.0-windows` TFM | the whole library | all | Needed: `net10.0` (or `net10.0;net10.0-windows`) once the rows below sit behind `OperatingSystem.IsWindows()` or a seam; the trial build compiled |
| MindAttic.Orchestrator.Core.csproj:9 | `AllowUnsafeBlocks` for `LibraryImport` | `CommandLineToArgvW` marshalling | process | Harmless on Unix; goes when the P/Invoke does |
| MindAttic.Orchestrator.Core.csproj:24 | `System.Management` package | WMI (rows under process) | process | The package loads on Unix but every call throws; keep it Windows-only behind the process seam |

### pty

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Sessions/TerminalPanes.cs:210-211 | `powershell.exe -EncodedCommand`, `cmd.exe /d /c` | the command line a new pane's host runs | pty | Needed: `/bin/sh -c` (or `pwsh` when installed) chosen by OS |
| Sessions/TermSendKeys.cs:233 | `powershell.exe` with `System.Windows.Forms.Clipboard` | puts a prompt image on the clipboard before pasting it into a CLI | pty / desktop only | Needed for image prompts: Electron's `clipboard.writeImage` through ShellApi, or `pbcopy`/`wl-copy`/`xclip` |

### secrets

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Mesh/Transport/NodeKeys.cs:29, 38, 41, 53, 60 | `ProtectedData.Protect/Unprotect`, `DataProtectionScope` | seals the node's ECDSA key (per user or per machine) | secrets | Needed: Keychain on macOS, libsecret (or a 0600 file keyed from it) on Linux, behind one `ISecretSealer` |
| Mesh/Transport/MeshCa.cs:43, 46, 48, 64 | `DataProtectionScope.CurrentUser/LocalMachine` | loads and saves the mesh CA's issuer and root keys | secrets | Needed: the same seam; "machine" scope becomes a root-owned 0600 file |
| Mesh/MeshInstallKey.cs:8 | DPAPI (comment) | the install key's private half is DPAPI-sealed | secrets | Needed: the same seam |
| Sessions/LoginTokens.cs:249 | PowerShell `[ProtectedData]::Unprotect` in a generated script | a CLI's launcher unseals its login token into the environment | secrets / process | Needed: the launcher on Unix asks the seam (`security find-generic-password`, `secret-tool`) instead |
| Sessions/LoginTokens.cs:390-406 | `crypt32` `CryptProtectData`/`CryptUnprotectData`, `kernel32` `LocalFree` | seals Claude login tokens without the managed DPAPI wrapper | secrets | Needed: the same seam |

### user-only files

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Mesh/MeshInstallKey.cs:68-76 | `FileSecurity`, `WindowsIdentity.GetCurrent()`, `SetAccessControl` | ssh refuses a key others can read: strips inherited ACEs off the install key | user-only files | Needed: `File.SetUnixFileMode(path, UserRead \| UserWrite)` |
| Mesh/Transport/NodeKeys.cs:93-96 | `FileSecurity`, `FileSystemAccessRule`, `WindowsIdentity` | node key file readable by this user only | user-only files | Needed: `SetUnixFileMode` 0600 |
| Setup/HubPolicy.cs:33 | `NTAccount.Translate(SecurityIdentifier)` | checks a Windows account name exists | user-only files | Windows-only (hub members are Windows accounts); on Unix `getpwnam` if members ever get Unix accounts |

### paths

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Activity/DiskVolumes.cs:106, 109 | `kernel32` `QueryDosDeviceW`, `GetVolumeNameForVolumeMountPointW` | maps drive letters (and `subst` drives) to volumes | paths / machine readings | Not needed as is: on Unix volumes are mount points (`DriveInfo.GetDrives()`, `/proc/mounts`, `statfs`) |
| Activity/DiskWatch.cs:46 | `SpecialFolder.Windows`, `%SystemDrive%` | watches the system drive | paths | Needed: `/` |
| Scheduling/MilestoneAcceptance.cs:36 | `C:\LocalNuGet` | the local package feed a build check looks in | paths | Needed: a setting (default `~/LocalNuGet`) |
| Setup/MachineSetup.cs:257, 265 | `C:\LocalNuGet` | the host kit's package feed | paths | Needed: the same setting |
| Sessions/ClaudeExe.cs:11-62 | `claude.exe`, `%USERPROFILE%\.local\bin`, `%APPDATA%\npm` | finds the Claude CLI | paths | Needed: `claude` on PATH, `~/.local/bin`, npm's global bin; the `.exe` suffix only on Windows |
| Sessions/TermLauncher.cs:105 | `MindAttic.Orchestrator.TermHost.exe` | the TermHost to start | paths | Needed: exe names without `.exe` off Windows (one `AppExes.FileName(name)` helper) |
| Sessions/ProcessTree.cs:21, 68-70 | `claude.exe`, `*.exe` names | which processes are ours | paths / process | Needed: match on name without `.exe` |
| Sessions/BackgroundJobs.cs:30, 87 | `bash.exe`, `powershell.exe`, `claude.exe` | finds a CLI's background shell | paths / process | Needed: `bash`, `sh`, `pwsh`, `claude` |
| Sessions/TestTermHostReaper.cs:22 | `MindAttic.Orchestrator.TermHost.exe` | which test hosts to reap | paths / process | Needed: name without `.exe` |
| Sessions/HostSessionScanner.cs:48 | `claude.exe` | recognises a Claude process by argv[0] | paths / process | Needed: name without `.exe` |
| Sessions/ProcessReaper.cs:83 | `.exe` trimming | normalises process names | paths | Portable already (a no-op without the suffix) |
| Sessions/GatewayTokenReminders.cs:61, 66 | `psst.exe`, `net10.0-windows` bin path | finds the Psst CLI | paths | Needed: `psst` and the TFM the Psst repo builds (note for MindAttic.Psst's window) |
| Sessions/AccountDirs.cs:45 | `open-login.cmd` | per-login opener script | paths / process | Needed: a `.sh` beside it with the executable bit |
| Scheduling/BranchQueue.cs:138 | `orchestrator.exe` | is this process the CLI | paths | Needed: `orchestrator` |
| Mesh/MeshBuildReport.cs:58 | `*.exe` in an app folder | an installed app's version | paths | Needed: the app's main file by name, not by extension |
| Setup/Installer.cs:17, 19, 25 | `*.exe` names | dashboard, legacy and daemon exes | paths | Needed: names without `.exe` (the WPF one stays Windows-only) |
| Setup/Installer.cs:43 | `LocalApplicationData\Programs` | per-user install folder | paths | Needed: `~/.local/share/...` (Linux) or `~/Applications` (macOS) |
| Setup/LegacyExeMigration.cs:15, 19, 142-149 | legacy `.exe` names; `Desktop`, `Programs`, `Startup` folders | moves shortcuts of the old WPF exe | paths / service install | Not needed: a Windows-only migration |
| OrchestratorOptions.cs:52; Settings/OrchestratorSettings.cs:808; Status/ShowPreviewFallback.cs:17 | `*.exe` release names | Tickets Desktop, Launcher and Media Viewer exes | paths | Needed where those apps ship for Unix; else hide the action |
| Setup/AgentGate.cs:77, 1045, 2573, 2595, 2626, 3601 | `claude.exe`, `node.exe`, `%APPDATA%`, `%LOCALAPPDATA%` in the generated Python hook | the hook finds the CLI and the store folder | paths | Needed: the hook reads `$HOME/.config`/`.local/share` and plain names when `os.name != "nt"` |
| Activity/MemoryGuard.cs:87 | `LocalApplicationData` | memory-simulate file | paths | Portable (false hit kept for the record) |

### process

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Sessions/BusyClis.cs:409-416 | WMI `Win32_Process` | command lines of running `claude.exe` | process | Needed: `/proc/<pid>/cmdline` on Linux, `ps -o command=` (or `sysctl KERN_PROCARGS2`) on macOS, behind one `IProcessTable` |
| Sessions/HostSessionScanner.cs:2, 164 | WMI `Win32_Process` | one process's command line | process | Needed: the same seam |
| Sessions/HostSessionScanner.cs:198, 201 | `shell32` `CommandLineToArgvW`, `LocalFree` | splits a Windows command line | process | Not needed: Unix gives argv already split |
| Sessions/ProcessReaper.cs:2, 313 | WMI `Win32_Process` | a process's command line before reaping it | process | Needed: the same seam |
| Sessions/ProcessReaper.cs:294-305 | `kernel32` `OpenProcess`, `GetProcessHandleCount`, `GetProcessTimes` | leak and age checks before reaping | process | Partly: start time from `Process.StartTime`; handle count has `/proc/<pid>/fd` on Linux only |
| Sessions/SessionLiveness.cs:1, 204 | WMI `Win32_Process` (every process) | which sessions still have a live CLI | process | Needed: the same seam |
| Sessions/TestTermHostReaper.cs:2, 124 | WMI `Win32_Process` | test TermHosts left behind | process | Needed (tests on Unix): the same seam |
| Sessions/ProcessTree.cs:117-126 | `kernel32` `CreateToolhelp32Snapshot`, `Process32FirstW/NextW` | parent/child process tree | process | Needed: `/proc/<pid>/stat` ppid on Linux, `proc_pidinfo` or `ps -o ppid=` on macOS |
| Activity/SqlServerKeeper.cs:56 | `sc.exe` | keeps the local SQL Server service running | process / service install | Not needed: SQL Server on Unix nodes is a container or remote; skip off Windows |
| Release/ReleaseSmoke.cs:185 | `cmd.exe /d /s /c` with redirection | runs a smoke prompt through `claude` | process | Needed: `/bin/sh -c` |
| Scheduling/DiffReview.cs:142 | `cmd.exe /d /s /c` | runs a review CLI | process | Needed: `/bin/sh -c` |
| Sessions/BackgroundAgent.cs:30 | `cmd.exe /d /s /c` | runs a background agent with its log | process | Needed: `/bin/sh -c` |
| Sessions/AccountDirs.cs:304 | `powershell -File statusline.ps1` | the Claude status line command written to a login's settings | process | Needed: `pwsh` when installed, else a `sh` status line |
| Sessions/AccountDirs.cs:440, 456 | PowerShell `NamedPipeClientStream`, `cmd.exe` in a generated script | the status line reports to the inbox pipe and runs the shared line | process / ipc | Needed: the same script in `sh` (or `pwsh`) |
| Sessions/AccountDirs.cs:532-550 | `cmd.exe mklink /J` | junctions a login's folders to the shared ones | process / paths | Needed: `Directory.CreateSymbolicLink` (portable; junctions were for no-admin on Windows) |
| Scheduling/BranchQueue.cs:194 | `powershell.exe` script runner | runs a queue step's PowerShell | process | Needed only where the scripts are PowerShell: `pwsh` on Unix |
| Setup/WorkspaceBootstrap.cs:146 | `powershell` | installs a workspace's apps | process | Needed: `pwsh` or a `sh` path |
| Mesh/MeshDoctor.cs:72, 434-437 | `OperatingSystem.IsWindows()`, `powershell.exe` | reads Windows Firewall rules | machine readings | Guarded already; Linux would read `nft`/`ufw`, macOS `socketfilterfw` |

### ipc

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Activity/DiskGuard.cs:119-130 | `Mutex` `Global\MindAttic.Orchestrator.DiskCleanup` | one disk cleanup across sessions | ipc | Works on Unix as is |
| Daemon.cs:653-681 | `Mutex` `Local\...FallbackViewers` | one daemon opens fallback viewers | ipc | Works on Unix as is |
| Setup/DaemonHost.cs:6-100; Setup/Installer.cs:32, 147-148 | `Mutex` `Local\MindAttic.Orchestrator.Daemon` | one daemon per session | ipc | Works on Unix as is |
| Sessions/LoginTokens.cs:127-139 | `Mutex` `Global\...LoginTokens.<hash>` | one token refresh per login | ipc | Works on Unix as is |
| Sessions/FallbackViewers.cs:27, 64, 115-128, 294 | `Mutex.TryOpenExisting` `Local\...TermViewer.<id>` | is a viewer open for a session | ipc | Works on Unix; the viewer itself is WPF (desktop only) |
| Sessions/FallbackViewers.cs:37, 66 | named `EventWaitHandle.TryOpenExisting` | asks a viewer to show itself | ipc | Throws on Unix: a pipe or socket message instead |
| Sessions/FallbackViewers.cs:319 | `SafeWaitHandle` on a process handle | waits for a viewer to exit | process | Needed: `Process.WaitForExitAsync` |
| Setup/SingleInstance.cs:19-110, 221 | `Mutex` `Local\...Dashboard.Instance` | one dashboard per session | ipc | Mutex works; Electron uses `app.requestSingleInstanceLock()` |
| Setup/SingleInstance.cs:62-64, 118-134 | named `EventWaitHandle`, `Session\<id>\` names | wakes the running dashboard, across Windows sessions | ipc | Throws on Unix: the hand-off pipe alone (or Electron's `second-instance`) |
| Setup/SingleInstance.cs:149, 164 | `NamedPipeClientStream`/`ServerStream`, `CurrentUserOnly` | hands args to the running instance | ipc | Works on Unix as is |
| Setup/Installer.cs:36, 359 | named event `Local\...Dashboard.Exit.<pid>` | asks a dashboard to exit | ipc | Throws on Unix: a pipe message |
| Mesh/MeshPoker.cs:51-58 | named event `Local\`/`Global\...MeshUi.Written` | pokes local readers that the mesh UI changed | ipc | Guarded by `IsWindows()`; Unix needs a pipe or socket broadcast |
| Health/LinkProbe.cs:235 | `NamedPipeClientStream` | probes the status stream | ipc | Works on Unix as is |
| Sessions/SessionControl.cs:202 | `NamedPipeClientStream` | sends a session control message | ipc | Works on Unix as is |
| Sessions/TermHostInput.cs:50 | `NamedPipeClientStream`, `CurrentUserOnly` | input to a TermHost | ipc | Works on Unix as is |
| Sessions/TermSendKeys.cs:322 | `NamedPipeClientStream`, `CurrentUserOnly` | keys to a TermHost | ipc | Works on Unix as is |
| Sessions/TerminalPanes.cs:294-341 | named pipe client and server | asks the dashboard to open a pane | ipc | Works on Unix as is |
| Status/StatusInbox.cs:76-132 | named pipe server and client | the status inbox | ipc | Works on Unix as is |
| Status/StatusStream.cs:414-575 | named pipe server and client | the status stream | ipc | Works on Unix as is |

### machine readings

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Activity/MachineHealth.cs:225, 238 | `kernel32` `GlobalMemoryStatusEx`, `K32GetPerformanceInfo` | memory load and commit for the memory gate | machine readings | Needed: `/proc/meminfo` on Linux, `host_statistics64`/`sysctl hw.memsize` on macOS (`GC.GetGCMemoryInfo()` gives total only) |
| Activity/MachineHealth.cs:192, 212-213 | registry `Memory Management\PagingFiles` | is the page file fixed or system-managed | registry / machine readings | Not needed: swap is configured differently; skip the check off Windows |
| Mesh/MeshResources.cs:263 | `kernel32` `GetSystemTimes` | CPU load published to the mesh | machine readings | Needed: `/proc/stat` on Linux, `host_processor_info` on macOS |
| Activity/MemoryReclaim.cs:204 | `psapi` `EmptyWorkingSet` | trims idle processes' working sets | machine readings | Not needed: no equivalent; skip off Windows |
| Health/TempRootCheck.cs:1, 20-27, 51-52 | `Registry.CurrentUser/LocalMachine/Users` `Environment` keys | where TEMP/TMP point for user, machine and SYSTEM | registry / machine readings | Partly: on Unix read `$TMPDIR` only |
| Setup/AgentGate.cs:86, 502, 2585, 2607, 2640 | `ctypes.windll.kernel32` in the generated Python hook | memory readings and parent process from the hook | machine readings / process | Needed: `/proc` or `psutil` when `os.name != "nt"` |

### service install

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Setup/Installer.cs:407-417, 496-497 | `Registry.CurrentUser` `...\Run` | starts the daemon at logon | service install | Needed: a launchd LaunchAgent plist (macOS), a `systemd --user` unit (Linux) |
| Setup/Installer.cs:409, 424, 491, 504 | `schtasks /Query /End /Delete` | the legacy scheduled-task daemon | service install | Not needed: a Windows-only cleanup |
| Setup/Installer.cs:442-443, 462 | `Programs`/`DesktopDirectory` folders, COM `WScript.Shell` | Start-menu and desktop shortcuts | service install | Needed: a `.desktop` file (Linux); an app bundle in `/Applications` (macOS, from electron-builder) |
| Setup/LegacyExeMigration.cs:140, 175, 199, 209 | COM `WScript.Shell`, `Schedule.Service` | rewrites old shortcuts and tasks | service install | Not needed: Windows-only migration |
| Setup/MachineSetup.cs:8, 340-347 | `Registry.CurrentUser` `Environment` | adds the shim folder to the user PATH | registry / service install | Needed: a line in the shell profile, or a symlink in `~/.local/bin` |
| Setup/MachineSetup.cs:354 | `user32` `SendMessageTimeoutW` | broadcasts `WM_SETTINGCHANGE` after the PATH edit | service install | Not needed off Windows |
| Setup/MachineSetup.cs:34, 287, 320 | `Set up this machine.cmd`, `tickets.cmd`, `powershell.exe -File setup-host.ps1` | the host kit's launcher and CLI shims | service install / process | Needed: `setup.sh` and `tickets` shell shims (chmod +x) |
| Setup/MachineSetup.cs:275-276 | `LocalApplicationData`, `ApplicationData` | settings copied into the kit | paths | Portable |

### registry

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Sessions/LoginBrowser.cs:2, 126-127 | `Registry.CurrentUser` `UrlAssociations\https\UserChoice` | the default browser, to open a login in it | registry | Needed: `xdg-settings get default-web-browser` (Linux), LaunchServices (macOS) |
| Sessions/LoginBrowser.cs:110-121 | `ProgramFiles(X86)`, `LocalApplicationData`, `chrome.exe`/`msedge.exe`/`brave.exe` | where each browser is installed | paths | Needed: `/Applications/*.app` (macOS), `google-chrome`/`brave-browser` on PATH (Linux) |

### desktop only

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Sessions/Foreground.cs:48-71 | `shell32` `SHQueryUserNotificationState`; `user32` foreground, shell, desktop windows, `GetWindowRect`, `MonitorFromWindow`, `GetMonitorInfoW` | is the user in a full-screen app or presenting; bring a window forward | desktop only | Keep Windows-only; Electron's `BrowserWindow.focus()` and `powerMonitor` cover the app's own window |
| Setup/SingleInstance.cs:136, 228 | `user32` `AllowSetForegroundWindow` (guarded) | lets the woken dashboard take the foreground | desktop only | Not needed: Electron focuses its own window |
| Sessions/SessionControl.cs:253 | `explorer.exe <folder>` | opens a session's folder | desktop only | Needed: Electron `shell.openPath` through ShellApi |

### False hits in Core

Matched the search but are not Windows-only:

- `Registry.` inside another name: Mesh/Transport/Candidates.cs:76 and Mesh/Transport/PathSelector.cs:13
  (`RendezvousRegistry.MaxCandidates`), Sessions/LauncherProviders.cs:25, 34, 78 (`AgentProviderRegistry`).
- Doc comments or messages that only spell a path the Windows way (the code uses portable `SpecialFolder` or
  settings): Activity/DiskVolumes.cs:13, 21; Activity/MachineHealth.cs:192 (covered by its row);
  Activity/ToolCallText.cs:84-85; Budget/RosterCredentialStore.cs:19, 26; Daemon.cs:1663; Mesh/AppLogins.cs:24;
  Mesh/MeshConfig.cs:7; Mesh/MeshDbShare.cs:209, 235; Mesh/MeshSqlLogin.cs:10; Mesh/PromptImages.cs:12;
  OrchestratorOptions.cs:32; Sessions/AutoTabName.cs:65; Sessions/BackgroundAgent.cs:17;
  Sessions/BackgroundJobs.cs:11; Sessions/LoginTokens.cs:60; Sessions/ProjectDiscovery.cs:59-60;
  Sessions/ProjectRoster.cs:42, 49, 134, 175; Sessions/SaveState.cs:5; Sessions/SessionRestore.cs:86;
  Sessions/TestTermHostReaper.cs:10; Setup/Installer.cs:38; Settings/JsonStore.cs:11, 36, 47, 50; Settings/OrchestratorDb.cs:44;
  Settings/OrchestratorHistory.cs:11; Settings/OrchestratorServer.cs:26; Settings/OrchestratorSettings.cs:806, 816;
  Settings/OrchestratorVaultSettings.cs:11, 27, 2645; Settings/RemoteSqlAdmin.cs:75; Setup/AgentGate.cs:1044,
  2511, 5249; Setup/HeavyGate.cs:27, 201; Setup/MachineRole.cs:56; Setup/MachineSetup.cs:301, 390;
  Setup/SingleInstance.cs:50; Status/PlanCatalog.cs:80; Tickets/OpenTicketSource.cs:52; Mesh/MeshInstallKey.cs:68.
- Portable folder lookups (`UserProfile`, `ApplicationData`, `LocalApplicationData`):
  Activity/ProviderLogReader.cs:19; Billing/ClaudeKeyChoice.cs:48; Budget/BudgetCalculator.cs:486;
  Budget/ClaudeAccount.cs:84; Budget/ClaudeMeterProbe.cs:53; Budget/ReportedUsage.cs:141;
  Mesh/MeshConfig.cs:19; Mesh/MeshInstallKey.cs:16; Mesh/MeshTls.cs:21; Mesh/Transport/NodeKeys.cs:20;
  OrchestratorLog.cs:26; OrchestratorOptions.cs:44, 49; Reminders/PsstClient.cs:23; Scheduling/Allocate.cs:44;
  Sessions/AccountDirs.cs:105; Sessions/BackgroundAgent.cs:19; Sessions/ContextCycler.cs:35, 175;
  Sessions/KimiConfigSync.cs:17; Sessions/LoginLook.cs:35; Sessions/ProjectRoster.cs:47, 51, 136;
  Sessions/SessionLiveness.cs:243; Settings/JsonStore.cs:38; Setup/AgentGate.cs:71, 5146, 5148, 5150;
  Setup/MachineRole.cs:58.
- Text the gates parse, not run: Setup/AgentGate.cs:2465-2502 and 3603 and Setup/HeavyGate.cs:174 recognise
  `cmd /c` and `powershell -c` inside a command an agent wants to run (they need `sh -c` added, not removed);
  Setup/HeavyGate.cs:253, 260 runs `powershell.exe` from the hook only for a PowerShell command.
- Activity/LedgerSweeper.cs:510 counts `.exe`/`.dll` files as build output (portable; Unix output has no `.exe`).
- Mesh/Transport/QuicPeerLink.cs (CA1416 only): `System.Net.Quic` is supported on Linux (with `libmsquic`) and
  macOS; `QuicPeerLink.IsSupported` already gates it.
- Term types the trial build flagged while building Core (Term/TermPipeAcl.cs) are listed under Hosts and CLI.

## Hosts and CLI

`src/MindAttic.Orchestrator.{Term, TermHost, Gateway, UiHost, Daemon, Cli, Rendezvous}` (M.ORCH-T3879). Paths are
relative to `src/MindAttic.Orchestrator.`. The trial build covered every project but Cli, whose reference to
MindAttic.Helpers resolves outside the copied tree; Cli was searched only. UiHost and Daemon had no CA1416 warnings
of their own: what they need is in Core and Term.

### Projects

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Term/MindAttic.Orchestrator.Term.csproj:9; TermHost/...csproj:10; Gateway/...csproj:17; UiHost/...csproj:12; Daemon/...csproj:10; Cli/...csproj:5; Rendezvous/...csproj:12 | `net10.0-windows` TFM | every host | all | Needed: `net10.0` once the rows below are guarded; UiHost, Daemon and Rendezvous are otherwise close to portable |
| TermHost/MindAttic.Orchestrator.TermHost.csproj:18 (and its `Microsoft.Windows.Console.ConPTY` package) | bundled `conpty.dll` | the pseudoconsole every CLI runs in | pty | Needed: a Unix pty (`openpty`/`forkpty`) behind one `IPseudoConsole`; the ConPTY package stays Windows-only. `DeBlasis.GhosttyVt`'s native parts need checking for Unix builds |

### pty

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| TermHost/Native.cs:35-68 | `conpty` `CreatePseudoConsole`/`ResizePseudoConsole`/`ClosePseudoConsole`; `kernel32` `CreatePipe`, proc-thread attribute lists, `CreateProcessW`, `WaitForSingleObject`, `GetExitCodeProcess`, `CloseHandle` | starts a CLI inside a pseudoconsole | pty | Needed: `forkpty` (or `posix_openpt` + `fork`/`execve` via a small native shim), `ioctl(TIOCSWINSZ)` for resize, `waitpid` for exit |
| TermHost/TermSession.cs:165, 199, 204 | `CreatePseudoConsole`, `Win32Exception` | one session's pty | pty | Needed: the same seam |
| TermHost/HostOptions.cs:26, 168 | `pwsh`, else `powershell.exe` | the shell a host runs with no command | pty | Needed: `$SHELL`, else `/bin/sh` |
| TermHost/HostOptions.cs:165, 176, 184; TermHost/Native.cs:77, 86 | `cmd.exe /d /c` for `.cmd`/`.bat`, PATHEXT-style `.exe .com .cmd .bat`, `CmdQuote` | runs a script command and finds a command on PATH | pty / process | Needed: no extension search and no cmd quoting; exec bit on PATH |
| Gateway/GatewayMirrorProbe.cs:12, 46 | `cmd.exe /d /q /k prompt probe$G` | the echo shell a mirror probe runs | pty | Needed: `/bin/sh` with `PS1='probe>'` |

### secrets

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Term/TermMemberCredentials.cs:163-175 | `advapi32` `CredWriteW`/`CredReadW`/`CredDeleteW`/`CredFree` | keeps a hub member's Windows password in Credential Manager | secrets | Not needed while hub members are Windows accounts; on Unix Keychain/libsecret behind the same seam as Core's |
| Rendezvous/RendezvousOptions.cs:35, 78-79 | `DataProtectionScope.LocalMachine/CurrentUser` | seals the rendezvous server's key | secrets | Needed (the rendezvous server is the likeliest Linux box): a root-owned 0600 key file or systemd credentials |

### user-only files and ipc

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Term/TermPipeAcl.cs:5, 29, 61-62 | `WindowsIdentity`, `SecurityIdentifier`, `NamedPipeServerStreamAcl.Create` | a host's pipe that this user and one member's SID may open | ipc / user-only files | Needed: a Unix socket file owned by the host user with mode 0660 and a shared group, peer checked by `SO_PEERCRED`/`getpeereid` |
| Term/TermPipeAcl.cs:68-74 | `kernel32` `GetNamedPipeServerProcessId` | which process serves a pipe | ipc / process | Needed: `SO_PEERCRED` (Linux), `LOCAL_PEERPID` (macOS) |
| TermHost/HostPipes.cs:16, 43-44 | `NamedPipeServerStream` | the host's own pipe | ipc | Works on Unix as is |
| TermHost/HostPipes.cs:5, 32-33 | `WindowsPrincipal.IsInRole(Administrator)` | is the host elevated (elevated hosts need an explicit pipe DACL) | ipc | Needed: `geteuid() == 0` |
| TermHost/HostPipes.cs:64-67, 99, 106-107, 126-155 | `CreateNamedPipeW` with an SDDL, `ConvertStringSecurityDescriptorToSecurityDescriptorW`, `ConvertSecurityDescriptorToStringSecurityDescriptorW`, `GetSecurityInfo`, `LocalFree` | an ACL'd pipe for a member's host | ipc / user-only files | Needed: the same Unix socket file with owner, group and mode |
| TermHost/HostOptions.cs:107 | `SecurityIdentifier.Value` | parses the `--peer` SID a member's host trusts | ipc | Needed: a uid instead of a SID |
| TermHost/TermSession.cs:5, 65, 97, 434-461 | `NamedPipeServerStream`, `SafeHandles` | serves the session over its pipe | ipc | Works on Unix once the ACL'd variant is a socket file |
| TermHost/MemberHost.cs:29-55, 68-75 | `RawSecurityDescriptor`, `RawAcl`, `CommonAce`; `kernel32` `GetCurrentProcess`, `advapi32` `GetKernelObjectSecurity`/`SetKernelObjectSecurity` | lets the owner's gateway open (and end) a member's host process | process / user-only files | Needed only if members get Unix accounts: same-group signalling, or the gateway asks the host to exit over its socket |
| TermHost/Registration.cs:123-124 | `WindowsIdentity.GetCurrent().Name` | which account a host runs as, in its registration | process | Needed: `Environment.UserName` |
| Gateway/Program.cs:65 | `TermPipeAcl.CurrentUser.Value` (SID) | the peer a member's host trusts | ipc | Needed: the uid |
| Gateway/GatewayMemberHosts.cs:291, 295 | `NamedPipeClientStream` with `TokenImpersonationLevel.Identification` | the gateway opens a member's host pipe | ipc | Needed: plain socket connect; the host checks the peer uid |
| Gateway/GatewayMemberHosts.cs:336-358 | `DirectorySecurity`, `FileSystemAccessRule`, `WellKnownSidType`, `NTAccount.Translate`, `SetAccessControl` | the member-hosts folder: SYSTEM, Administrators, owner and member only | user-only files | Needed: `chown`/`chmod 0770` with a shared group |
| Gateway/GatewayGrants.cs:278, 285; Gateway/Program.cs:110 | `NamedPipeClientStream` `CurrentUserOnly` | the gateway opens this user's host pipes | ipc | Works on Unix as is |
| Term/TermBus.cs:164 | `NamedPipeClientStream` `CurrentUserOnly` | posts to the term bus inbox | ipc | Works on Unix as is |
| Term/TermBroadcast.cs:171-189; Term/TermMemberKeys.cs:222-234; Term/TermPeerKeys.cs:147-158 | `Mutex` `Local\mindattic-orchestrator-*` | one writer of broadcast, member keys and peer keys | ipc | Works on Unix as is |
| Gateway/Program.cs:43 | `Mutex` `Local\mindattic-orchestrator-gateway` | one gateway per session | ipc | Works on Unix as is |
| Cli/DiskCleanupCommand.cs:40-69 | `Mutex` `Global\...DiskCleanup` | one disk cleanup | ipc | Works on Unix as is |
| Cli/SchedulingCommands.cs:310-317 | `Mutex` `Installer.DaemonMutex` | runs the daemon in the foreground, alone | ipc | Works on Unix as is |
| Cli/UiCommands.cs:366 | named `EventWaitHandle` `MeshPoker.UiWrittenEvent` (guarded) | `ui watch` wakes on a mesh UI write | ipc | Guarded; Unix needs the same pipe or socket broadcast as Core's MeshPoker row |

### process

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Term/JobObject.cs:131-146 | `kernel32` `CreateJobObjectW`, `SetInformationJobObject`, `AssignProcessToJobObject`, `TerminateJobObject`, `CloseHandle` | kill-on-close job for a host's children | process | Needed: process groups (`setpgid`, `kill(-pgid)`) plus `prctl(PR_SET_PDEATHSIG)` on Linux |
| Term/Breakaway.cs:173, 179 | `kernel32` `CreateProcessW` (`CREATE_BREAKAWAY_FROM_JOB`), `CloseHandle` | starts a process outside the caller's job | process | Needed: `setsid` so the child outlives the parent's group |
| Gateway/GatewayMemberHosts.cs:8, 40, 98-114, 193 | `advapi32` `CreateProcessWithLogonW`; `kernel32` `GetProcessTimes`, `TerminateProcess`, `CloseHandle` | starts a member's TermHost as that member's Windows account | process | Keep Windows-only while hub members are Windows accounts; on Unix `sudo -u`/`su` with a sudoers rule if it is ever wanted |
| Cli/NodeExecCommand.cs:54-55 | `kernel32` `GetCommandLineW` | the raw command line, to pass it on unchanged | process | Needed: `Environment.GetCommandLineArgs()` (argv is not re-parsed on Unix) |
| Cli/NodeUpdateCommand.cs:44 | `powershell -File` | runs a node's update script | process | Needed: `pwsh` or a `sh` script |
| Cli/NodeCommands.cs:299 | `powershell.exe Start-Process -Verb RunAs` | elevates node setup | process | Needed: `sudo` |
| Cli/NodeCommands.cs:381 | `System32\OpenSSH\<name>.exe` | Windows' own ssh/scp | paths / process | Needed: `ssh`/`scp` on PATH |
| Cli/NodeCommands.cs:406-417; Cli/Clixml.cs:15 | remote `powershell -EncodedCommand` over ssh, `WindowsIdentity`/`WindowsPrincipal` checks, CLIXML output | inspects and sets up a remote Windows node | process | Keep while the target is Windows; a Unix target needs a `sh` probe chosen by the remote OS |
| Cli/SoakCommand.cs:107 | `orchestrator.exe` fallback | re-runs this CLI | paths | Needed: `orchestrator` |
| Gateway/TicketsRunner.cs:27, 32, 59 | `tickets.exe`, `~/.dotnet/tools/tickets.exe`, `orchestrator.exe` | finds the tickets and orchestrator CLIs | paths | Needed: names without `.exe` |

### paths

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Term/SetupConfig.cs:9, 20-21, 47 | defaults `C:\MindAttic\Projects`, `C:\MindAttic\`, `Cli\orchestrator.exe` | the workspace, temp and release folders when setup chose none | paths | Needed: `~/MindAttic/Projects`, `~/MindAttic`, `orchestrator` |
| Term/SetupConfig.cs:79 | drive-root trimming (`R:\`) | keeps a drive root's separator | paths | Needed: keep `/` too (`Path.GetPathRoot`) |
| Term/TermGateway.cs:47; Term/TermHostInstalls.cs:19, 228 | `*.exe` names | gateway, TermHost and TermViewer exes | paths | Needed: names without `.exe` (TermViewer is WPF: Windows-only) |
| Term/TermMemberHosts.cs:64 | `SpecialFolder.CommonApplicationData` | the machine-wide member-hosts registry | paths | Needed: `/var/lib/mindattic` (Linux), `/Library/Application Support` (macOS); .NET gives `/usr/share`, which is read-only |
| Term/TermTailscale.cs:127, 132 | `tailscale.exe`, `ProgramFiles\Tailscale` | finds the Tailscale CLI | paths | Needed: `tailscale` on PATH, `/Applications/Tailscale.app/Contents/MacOS/Tailscale` |
| Cli/DbCutoverCommand.cs:25-31; Cli/Program.cs:300 | `R:\Backups\Databases` when an R: drive exists | where a cutover backs up the store | paths | Partly: the `LocalApplicationData` fallback already works; the R: check is Windows-only |
| Cli/NodeCommands.cs:271, 278-280 | `^[A-Za-z]:\\` regex on `--workspace`/`--temp`/`--release` | validates folders for a new node | paths | Needed: `Path.IsPathFullyQualified` for the target OS |
| Cli/NodeCommands.cs:69 | `<invite>.cmd` | the invite file a new node runs | paths / service install | Needed: a `.sh` alongside |
| Cli/SchedulingCommands.cs:553, 913 | `C:\MindAttic\Temp` in help and an error | describes the temp root | paths | Text follows the SetupConfig default |
| Cli/MachineCommands.cs:58 | `C:\LocalNuGet` in help | the host kit's feed | paths | Text follows Core's LocalNuGet setting |

### service install

| Where | API | For | Seam | macOS/Linux |
|---|---|---|---|---|
| Rendezvous/Program.cs:34 | `UseWindowsService` | runs the rendezvous server as a Windows service | service install | Needed: `UseSystemd()` (Microsoft.Extensions.Hosting.Systemd) beside it; both are no-ops outside their manager |

### False hits in hosts and CLI

- Doc comments and help text spelling a portable `SpecialFolder` path the Windows way: Term/SetupConfig.cs:8, 27,
  43; Term/TempRoot.cs:16; Term/TermActivity.cs:56; Term/TermGateway.cs:9, 75; Term/TermSessionRecord.cs:18;
  Term/TermSessions.cs:18; TermHost/HostLog.cs:4; TermHost/Native.cs:7; Gateway/GatewayOptions.cs:27;
  Gateway/GatewayTokens.cs:144; UiHost/MindAttic.Orchestrator.UiHost.csproj:24; UiHost/UiHostOptions.cs:7, 12;
  Daemon/MindAttic.Orchestrator.Daemon.csproj:5; Cli/DbCutoverCommand.cs:27; Cli/SchedulingCommands.cs:64, 585.
- Portable folder lookups: Term/SetupConfig.cs:29; Term/TermGateway.cs:77; Term/TermSessions.cs:20;
  TermHost/HostLog.cs:10; Gateway/GatewayApp.cs:319; Cli/PaceWatchCommand.cs:67.
- `Registry.` inside another name: Gateway/GatewayOptions.cs:154 (`RendezvousRegistry.MaxCandidates`).
- Term/AppExes.cs:32 trims a trailing `.exe` from a process name: portable.

### macOS signing and notarisation (M.ORCH-T3959)

`MINDATTIC_MAC_SIGN=1 npm run dist:mac` (or `npm run dist:mac:signed`) on a Mac runs `tools/mac-sign.ps1` from
electron-builder's `afterSign` hook (`mac-after-sign.cjs`): it signs UiHost, ChatHost and every other nested Mach-O file
and bundle inside-out, then the app (hardened runtime, timestamp, `build/entitlements.mac.plist`), notarises it with
`notarytool submit --wait`, staples it and checks `spctl -a -vv`, all before the dmg and zip are packed. Without the
variable the build stays unsigned. It stops at once off macOS or when a Vault field is missing.

The Vault entry is `~/Library/Application Support/MindAttic/Apple/signing.json` (`MINDATTIC_APPLE_SIGNING_JSON` overrides
the path): `identity` ("Developer ID Application: Name (TEAMID)"), `keyId`, `issuerId` (App Store Connect API key) and
`privateKey` (the `.p8` contents). The Developer ID certificate and its private key must already be in a keychain the
build user can use. Nothing secret is printed or put on a command line: the key goes through a 0600 temp file into a
`notarytool` keychain profile and is deleted. Not yet run: no Apple credentials exist (M.ORCH-T4006 checks it on a Mac).

## linux-check on linux-arm64 (M.ORCH-T4254)

`tools/linux-check.ps1` and `tools/linux-check.sh` build and start the headless hosts on Linux (M.ORCH-T4252, M.ORCH-T4253). The runtime is a setting:

- `-Rid linux-arm64` publishes every project self-contained for that runtime (`linux-x64`, the default, builds framework-dependent) and prints one `NATIVE <project> <package> no-linux-arm64-asset` line per restored NuGet package that ships native files for some runtime but none for arm64; they are listed under the table in `docs\linux-check-linux-arm64.md`. `-Plan -Rid linux-arm64` prints the plan.
- `-Ssh <host>` (alias `-Remote`; `-SshUser` and `-SshPort` when your ssh config names none) packs that output and `linux-check.sh` with `tar`, copies them with `scp` to a `mktemp` folder under `/tmp` on the arm64 box (a Raspberry Pi), runs `--run --no-build` there with the same isolated HOME and XDG folders, loopback only, then copies `run.json` to `docs\linux-check-run-linux-arm64.json`, writes `docs\linux-check-run-linux-arm64.md`, and removes the remote folder. The box needs no .NET SDK; nothing is installed.
- ssh and scp run with `BatchMode=yes` and your own ssh config, keys and agent: no password is asked, stored or put on a command line, and no key is printed. The remote refuses to run unless `uname -m` is aarch64 or arm64.

## Scripts, ChatHost and packaging (M.ORCH-T3881)

What is Windows-only outside the .NET projects, read from the files as they are on 2026-12-10. Nothing here was run on
macOS or Linux; "runs" means the file's own code has nothing that stops it there, and "stops" names what would.

### One thing every script shares

Every script but `tools/mac-sign.ps1` starts `#Requires -Version 5.1` and builds paths with a backslash inside one
`Join-Path` argument (`Join-Path $Repo 'src\MindAttic.Orchestrator.Maui\...'`). PowerShell 7 runs on macOS and Linux,
but there a backslash is an ordinary file-name character, not a separator, so each such path names a file that isn't
there. Any script below marked "runs" still needs its paths split into one `Join-Path` part per folder (or `/`, which
PowerShell accepts on every OS) first. The usage lines also say `powershell -NoProfile ... -File`, which is Windows
PowerShell; on macOS and Linux the command is `pwsh`.

### Every script

| Script | On macOS and Linux | What stops it |
| --- | --- | --- |
| `run.ps1` | No | The Windows build and install: `.exe` names throughout, `robocopy`, `WScript.Shell` shortcuts, `Win32_Process` via CIM, `cmd /c`, `$env:LOCALAPPDATA`, the old `C:\Apps\MindAttic.Orchestrator` install it moves off, and `D:\Projects\MindAttic` as a workspace root. The macOS and Linux builds are `npm run dist:mac` / `dist:linux` instead (below). |
| `release.ps1` | No | `robocopy`, `.exe` names, `$env:LOCALAPPDATA` and `$env:SystemRoot`, the Release folder chosen as `R:\Apps` or `C:\Apps`, and the zip's `Install.cmd`. |
| `version.ps1` | Yes, after the path fix | Only the backslash path to `src\MindAttic.Orchestrator.Wpf\MindAttic.Orchestrator.Wpf.csproj`; it otherwise only runs git. |
| `setup-node.ps1` | No | The Windows machine setup: `winget`, `icacls`, registry writes (`Set-ItemProperty`), `$env:TEMP` and `$env:APPDATA`, `C:\LocalNuGet`, `C:\MindAttic-Setup` and the `C:\MindAttic-D` / `C:\MindAttic-R` folders it maps to D: and R:. A macOS or Linux node needs its own setup script. |
| `setup-host.ps1` | No | As `setup-node.ps1`: `winget`, `HKLM:` writes, scheduled tasks, `C:\LocalNuGet`, `C:\MindAttic\Apps`, D: and R: mapping. |
| `setup-common.ps1` | No | Shared by both setups: `winget` (20 calls), `Win32_Volume`, the registry's drive mappings, and the D:/R: drive logic (`Test-Path 'D:\'`, `'R:\'`). |
| `enable-mesh-install.ps1` | No | Windows OpenSSH Server: `Get-Service`/`Start-Service sshd`, `C:\ProgramData\ssh\administrators_authorized_keys` set with `icacls`, a scheduled task, `C:\MindAttic-Setup`. |
| `interactive-session.ps1` | No | A scheduled task registered to run in the signed-in desktop session, and `Win32_Process` via CIM. |
| `set-pagefile.ps1` | No, and not needed | Sets `C:\pagefile.sys` through `Win32_PageFileSetting`; macOS and Linux manage swap themselves. |
| `update-node-app.ps1` | No | `WScript.Shell` for the shortcut, `.exe` names, `$env:LOCALAPPDATA` and `$env:TEMP`. |
| `installer/build.ps1` | No, and not needed | Builds the Windows installer exe (`winget` for its tool, `$env:ProgramFiles`); macOS and Linux get electron-builder's dmg and AppImage. |
| `tools/check-electron.ps1` | Yes, after the path fix | Names `MindAttic.Orchestrator.ChatHost.exe` in its messages; the npm steps run anywhere. |
| `tools/check-tauri.ps1` | Partly | Puts `$env:USERPROFILE\.cargo\bin` on the path (`$HOME/.cargo/bin` there) and names one `.exe`. |
| `tools/check-maui.ps1` | Not needed | MAUI's desktop target here is Windows only (the MAUI app is a Windows host). |
| `tools/check-wpfshell.ps1` | Not needed | Checks the WPF shell, a Windows-only project; its `\\(obj|bin)\\` match is Windows-separator-only too. |
| `tools/check-wpf-freeze.ps1` | Yes, after the path fix | Runs git only. |
| `tools/frontend-stress.ps1` | Yes, after the path fix | Builds and runs `tools/frontend-stress`; the harness itself reports `not measured` on an OS it can't drive. |
| `tools/linux-check.ps1` | No, by design | Runs the Linux check from Windows through `wsl.exe` (34 calls); on Linux the check is `tools/linux-check.sh`. |
| `tools/linux-check.sh` | Linux only | The Linux side of the check above. |
| `tools/mac-sign.ps1` | macOS only | Refuses anything but macOS (`$IsMacOS`); `codesign`, `xcrun notarytool`, `stapler`, `spctl`. |
| `tools/make-icons.ps1` | No | `Add-Type` for System.Drawing and Windows `.exe` tools. Icons are made once on Windows and committed, so macOS and Linux don't need it. |
| `tools/mesh-backup-common.ps1` | No | `$env:ProgramFiles`, `$env:LOCALAPPDATA`, `$env:APPDATA`, `R:\` and `.exe` names. |
| `tools/mesh-backup-log.ps1` | No | `icacls` and `Win32_Service` via CIM. |
| `tools/mesh-backup-pull.ps1` | No | `$env:SystemRoot`, `$env:USERPROFILE`, `$env:APPDATA`, `Get-Service`, `R:\`. |
| `tools/mesh-move.ps1` | No | `cmd /c`, `icacls`, `Win32_Service`, `$env:TEMP`, `$env:APPDATA`, `R:\`. |
| `tools/mesh-restore-test.ps1` | No | Restores into WSL (`wsl.exe`), and `R:\`. |
| `tools/mesh-sync-soak.ps1` | Yes, after the path fix | Talks to peers over ssh and Tailscale only. |
| `tools/token-leak-probe.ps1` | No, and not needed | Windows kernel pool and logon auditing: `auditpol`, `Get-WinEvent`, `DllImport` through `Add-Type`. |

### Every fixed drive path

Outside the tests. The test fixtures' `C:/repo`, `D:/Projects/...` and `D:\r\a.ts` strings
(`src/MindAttic.Orchestrator.ChatHost/test/*.test.ts`, `src/MindAttic.Orchestrator.Electron/test/*.test.ts` and
`e2e/*.spec.ts`) are sample data and need no change.

| Path | Where | What it is |
| --- | --- | --- |
| `R:\Apps` / `C:\Apps` | `release.ps1:159`, `installer/build.ps1:11`, `run.ps1:11` | The Release folder when none is set; `MINDATTIC_RELEASE` overrides it. |
| `C:\Apps\MindAttic.Orchestrator` | `run.ps1:46`, `run.ps1:120`, `run.ps1:221` | The old install `run.ps1` moves a machine off. |
| `D:\Projects\MindAttic` | `run.ps1:184`, `setup-common.ps1:201-206, 383-409, 483-487`, `setup-host.ps1:27, 87`, `setup-node.ps1:104, 287` | The workspace root, kept as D: for the apps that still expect it; setup maps D: to `C:\MindAttic-D` when the machine has none. |
| `R:\` | `setup-common.ps1:202-206, 419-420, 488-492`, `setup-host.ps1:27, 89`, `setup-node.ps1:57, 106, 287`, `tools/mesh-backup-*.ps1`, `tools/mesh-move.ps1`, `tools/mesh-restore-test.ps1` | The Temp folder, mapped to `C:\MindAttic-R` when the machine has none. |
| `C:\MindAttic\`, `C:\MindAttic\Projects\`, `C:\MindAttic\Apps`, `C:\MindAttic\Cache` | `setup-common.ps1:227-228`, `setup-host.ps1:21-22, 127`, `setup-node.ps1:14-20` | The defaults a fresh machine's setup offers. |
| `C:\MindAttic-Setup` | `enable-mesh-install.ps1:42`, `setup-host.ps1:121`, `setup-node.ps1:171` | The setup log folder before the Temp folder exists. |
| `C:\MindAttic-D`, `C:\MindAttic-R` | `setup-host.ps1:125-126`, `setup-node.ps1:187-188` | The folders setup maps to D: and R:. |
| `C:\LocalNuGet` | `release.ps1:8`, `setup-host.ps1:32, 55, 128, 326`, `setup-node.ps1:38, 198, 497` | The local NuGet feed of the MindAttic.* packages. |
| `C:\ProgramData\ssh\administrators_authorized_keys` | `enable-mesh-install.ps1:12` | Windows OpenSSH's admin keys file; `~/.ssh/authorized_keys` on macOS and Linux. |
| `C:\pagefile.sys` | `set-pagefile.ps1:4` | Windows' page file. |

On macOS and Linux each of these becomes a folder under the home directory or one set by the `MINDATTIC_*`
variables. None can stay a drive letter.

### ChatHost

`src/MindAttic.Orchestrator.ChatHost` is already written for all three OSes:

- `src/paths.ts` picks `path.win32` or `path.posix` by platform, and finds the data folder as .NET's
  LocalApplicationData does: `%LOCALAPPDATA%`, `~/Library/Application Support`, or `$XDG_DATA_HOME`.
- `src/instance.ts:41` makes its folder user-only with `chmod` everywhere but Windows.
- `src/sessions/FileSearch.ts` runs `git ls-files` (git must be on the path; `windowsHide` is ignored elsewhere).
- `scripts/package-sea.mjs` packages `win-x64`, `osx-arm64`, `osx-x64` and `linux-x64`, each on its own OS and CPU,
  gives the executable `.exe` only on Windows, `chmod 755`s it elsewhere and re-signs it ad hoc on macOS. It needs Node
  22.5 or newer (M.ORCH-T4380).
- `src/log.ts` writes to MindAttic.Log's database. Its comment names the Windows path
  (`%APPDATA%\MindAttic\Logging\...`); where it goes on macOS and Linux is MindAttic.Log's to say (below).

### Electron packaging

- **Windows** is built by `run.ps1` through the kit's Windows-only release (the comment at
  `src/MindAttic.Orchestrator.Electron/electron-builder.config.js:4`).
- **macOS and Linux:** `npm run dist:mac` and `npm run dist:linux` run `scripts/stage-backends.mjs`, which publishes
  UiHost for `osx-<arch>` or `linux-<arch>` and packages ChatHost for the same, and then
  `electron-builder --mac|--linux --config electron-builder.config.js`. The config refuses any other OS (line 16).
  `dist:mac:signed` sets `MINDATTIC_MAC_SIGN=1`, so `mac-after-sign.cjs` runs `tools/mac-sign.ps1` (needs `pwsh` on
  the Mac).
- **Electron's main process** still has Windows-only parts:
  - `src/main/index.ts:45-48` falls back to `net10.0-windows/...UiHost.exe` for a dev run on Windows.
  - `index.ts:83` names Tickets Desktop with "run MindAttic.Tickets/run.ps1".
  - `index.ts:109` starts the Shells > Admin entry through `powershell.exe` and UAC; there is no macOS or Linux
    counterpart.
  - `src/main/dataFolder.ts` already has all three OSes.
- **Tauri** keeps its Windows parts behind `#[cfg(windows)]`:
  - `src-tauri/src/default_ui.rs` uses `reg.exe` and `frame.rs` the window frame.
  - `native.rs:9-12, 94, 222` names `MindAttic.Tickets.Desktop.exe`, `cmd.exe`, `powershell.exe` and
    `explorer.exe /select`. These would need macOS and Linux branches (`open -R`, `xdg-open`) before those actions
    work there.

### Requests for other repos

Change nothing there from here. Each is a request for that repo's own window.

- **MindAttic.Vault:** it has `net10.0-windows` projects, and `Configuration/MindAtticConfigurationProvider.cs`,
  `Databases/DatabaseEntry.cs` and `Databases/DatabaseRegistry.cs` call Windows-only APIs. On macOS and Linux it must
  keep secrets in the Keychain or the Secret Service (libsecret), or a user-only file. It must also offer the same
  lookup through a `net10.0` library the Orchestrator's hosts can load.
- **MindAttic.Log:** it has `net10.0-windows` projects, and `MindAtticLogOptions.cs` and
  `Extensions/LoggerConfigurationExtensions.cs` hold its Windows paths. It must say where `MindAttic.Log.db` lives on
  macOS (`~/Library/Application Support/MindAttic/Logging/...`) and Linux (`$XDG_DATA_HOME/MindAttic/Logging/...`), and
  its Node sink (`@mindattic/electron-main/log`) must use the same folder.
- **The tickets CLI (MindAttic.Tickets):** three `net10.0-windows` projects beside ten `net10.0` ones. The `tickets`
  command and its database client must build and run as `net10.0` on macOS and Linux. Tickets Desktop, which the
  Orchestrator launches, needs a macOS and Linux build, or the launch must say it isn't there.
- **MindAttic.Components.Electron.Host and the kit's release:**
  - The kit's packaged release is Windows only (`electron-builder.config.js:4`).
  - Its `@mindattic/electron-main` must support macOS and Linux: `createApp`, the single-instance lock, the log sink and
    the tray.
  - The kit's NuGet packages the hosts use must target plain `net10.0`.
- **mindattic-agent-standard:**
  - Its tools are PowerShell scripts (`install.ps1`, `install-hooks.ps1`, `schedule-wakeup.ps1` and others).
  - `schedule-wakeup.ps1` resumes a CLI through a one-shot Windows scheduled task; macOS needs `launchd` and Linux
    `systemd --user` or `at`.
  - The hooks the Orchestrator writes into `~/.claude` are Python and run anywhere, but the scripts that install them
    must run under `pwsh` with forward-slash paths, as above.
