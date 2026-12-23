# The Orchestrator mesh: user guide

The mesh lets several Windows 11 PCs work as one Orchestrator. Every PC runs its own daemon, dashboard and CLIs. All of
them share one ticket database. This page says what you see, how to add a PC, how to remove one, and what happens when
something breaks. The operator side (backups, restore, settings) is in [Mesh operations](MESH_OPERATIONS.md). The design
record is [Mesh architecture](MESH_ARCHITECTURE.md).

The shared databases (`MindAttic.Tickets`, `MindAttic.Mesh`) are on the SQL Server of the machine the owner chose, today
the rig's own local SQL Server (`localhost`), not `mindattic-01` (M.ORCH-T5370). Nothing in the mesh is reached over the
public internet: every connection goes through Tailscale.

## What the mesh is

- **Every PC is a peer.** Each runs its own CLIs and can work on its own. Joining the mesh adds abilities and removes
  none. No PC is the boss, so any one of them can be off.
- **One shared ticket database.** Tickets live on the shared server, not on one PC. Every PC reads and writes them
  there. A PC that is not in a mesh keeps working exactly as before ("a mesh of one").
- **Exactly-once claims (M.ORCH-T2565).** A ticket is claimed by one CLI on one PC at a time. The claim is a lease the
  claiming PC's daemon renews every `ClaimLeaseMinutes / 3` (the lease is 10 minutes by default). If the PC goes quiet,
  the claim shows as orphaned and the ticket goes back in the queue only after a further `ClaimOrphanGraceMinutes`
  (30 by default). A stale holder can never close a ticket another PC has taken over.
- **Pull before work (M.ORCH-T2569).** Before a CLI is handed a ticket, its checkout is brought up to date: fetch, then
  fast-forward, or a merge on a clean tree that has local commits (aborted on a conflict). Uncommitted work is never
  touched.
- **Cluster pacing (M.ORCH-T2570 to T2572).** A Claude login can be signed in on several PCs. Each PC publishes its
  burn for each login; the pace is computed on the sum, and the subagent allowance is split by demand. The login stops at
  its 5-hour and weekly cutoffs once, not once per PC. The usage report shows each login's cluster total and every PC's
  share.
- **Type into any CLI from any PC (M.ORCH-T2556 to T2558).** The Team Wall on each PC lists every PC's CLIs. A CLI that
  runs on another PC takes your keystrokes. See "One keyboard per CLI" below. A PC's first `mesh join` (setup-node.ps1
  runs it) shares every CLI on it with your paired PCs and says so; `orchestrator broadcast unshare all` turns that off,
  and a later join leaves it off (M.ORCH-T2691).
- **Lost and out-of-date PCs are shown.** See "What the indicators mean".

## What you see

**Team Wall.** The wall merges the tiles of every PC. A tile for a CLI on another PC works like a local one.

**One keyboard per CLI.** A CLI has one keyboard holder at a time. Your keystrokes are delivered when you hold the
keyboard, or when the holder has been idle for `InputHandoffSeconds` (2 by default). The keyboard then passes to you.
Keystrokes from a non-holder inside that window are dropped, so two half-typed lines never mix into one prompt. The
frame shows who is typing, and "Take keyboard" takes it at once.

**Logins grid (M.ORCH-T2593).** The dashboard's accounts panel shows a grid of machine by login. Each cell says whether
that login is signed in on that PC.

- A login signed in on this PC shows "Signed in".
- A login missing on this PC shows a Sign in button.
- A login missing on another PC shows the command to run on that PC.

Only the login's email address and the signed-in flag leave a PC. The grid refreshes every `MeshDashboardReadSeconds`
(30 by default).

**Push, with the poll as fallback (M.ORCH-T2693).** A PC pokes every paired peer's gateway when something changes on it,
so the other dashboards refresh at once instead of at their next timed read:

- It pokes when it joins (`orchestrator mesh join`) or removes a PC (`orchestrator mesh remove`), when a CLI starts or ends
  on it, and when what it shares changes (`orchestrator broadcast`, or the dashboard's share and pause buttons).
- A poke is `POST /mesh/poke` `{ what }` (`members`, `sessions` or `stats`) with the PC's peer token. The gateway puts it on
  the daemon's status bus, and each dashboard there reads the shared database and the peer gateways right away.
- Changes within `MeshPokeDebounceMs` (1000 by default) go as one poke. Each peer gets `MeshPokeTimeoutSeconds` (3 by
  default). A peer that misses one is only logged.
- The timed read every `MeshDashboardReadSeconds` stays. A lost poke only costs the wait.

**Start and stop CLIs on another PC (M.ORCH-T2616).** Each PC's gateway takes a start or a stop from another mesh PC
through its peer key, with no hub policy needed:

- `POST /sessions` `{ repo, login }` runs that PC's own `orchestrator start <repo> --account <login> --peer <asking PC>`.
  It goes through the same checks as a local start there: login locks, the CLIs-per-login limit, the memory and disk
  guards. On top of those, it refuses a login not signed in on that PC (nobody is there for a browser sign-in) and a repo
  whose pin names another PC or login. A roster repo not cloned there yet is cloned by the Launcher's `host --path`.
- `DELETE /sessions/{id}` ends that CLI's CliHost.
- The receiving PC's gateway audit log records every remote start, stop and refusal as `peer <asking PC>: ...`.
- A PC whose Orchestrator predates remote starts answers 404. The asking PC then says "update that machine" and does not
  fail. The mesh protocol number is unchanged.

**In the dashboard (M.ORCH-T2627).** The sidebar has one pane per PC, titled with its name ("SnowCrash", "Omni"; M.ORCH-T2674), this PC's
first: collapsible and dragged as a whole, with a plain **Users** heading over its logins and a plain **Resources** heading
over its drives and RAM (every ready fixed or removable drive, found anew each refresh, so a USB drive plugged in or pulled
shows or goes without a restart, M.ORCH-T2687; the RAM row reads what is free, "RAM 31.3 GB (5%) Free", while its bar fills with the share in use;
M.ORCH-T2686). Under another PC's **Users** heading, while its paired gateway answers:

- Each login signed in there has **+ Add**. It opens the repo picker with this PC's roster, cloned here or not (a PC can't
  list its own repos to another yet); each ticked repo is started there on that login. A repo that PC hasn't cloned is
  cloned there.
- Each CLI there has a **Stop** (an x, after a confirm) that ends it on that PC; a click on the CLI opens it through the
  Team Wall's pop-out, interactive when the grant allows it (one keyboard holder at a time).
- The PC's answer to the last start or stop stays under the login: "Started Foo.", or its refusal and why (not signed in
  there, pinned elsewhere, the memory guard, "update that machine").
- The other PCs' panes always sit right after this PC's own pane, wherever it is dragged.

**Peers' CLIs as tabs (M.ORCH-T2694).** With "Mirror peers' CLIs as tabs" on (`MeshMirrorPeerTabs`, on by default), every
CLI another PC shares opens as a tab here by itself. It uses the same path as **Open as a tab here**: live, typeable when
the grant allows it, one keyboard holder at a time, labelled "Omni: Repo".

- Each mesh read checks the tabs, whether it is the timed read or one a peer's poke started.
- A new CLI on a peer gets a tab. It opens without taking focus. A CLI never gets two tabs.
- A mirrored tab closes when its PC's gateway answers without that CLI, or when the PC is lost or leaves the mesh.
- A mirrored tab you close stays closed while that CLI runs. A restarted CLI has a new id, so it opens again.
- Turning the setting off stops new tabs. Tabs already open stay until they end or you close them.

### What the indicators mean

| Indicator | Where | Meaning |
| --- | --- | --- |
| "LAPTOP unreachable since 14:02" | Team Wall tiles, greyed | That PC has stopped sending its heartbeat for more than `MeshPeerStaleSeconds` (600 s). Its tiles are paused, not deleted. They go live again by themselves. |
| Orphaned claim with a requeue time | Team Wall header | A ticket held by a lost PC. The time is the later of the lease expiry and the end of any outage, plus `ClaimOrphanGraceMinutes`. |
| "LAPTOP needs update" | That PC's chip on every Team Wall | The PC runs an older mesh protocol than the newest one seen. It can still watch and type, but it is refused claims, pacing and placement until it is updated (M.ORCH-T2568). |
| "Shared database unreachable since HH:MM - no new tickets" | Dashboard menu bar | This PC cannot reach the shared server. See the next section. |

## When the shared server is down

The shared server and the link to it are the one thing the mesh cannot do without. While it is unreachable:

- **No new claims** are granted on any PC. A ticket is never handed out as if it had been claimed.
- **Running work continues.** Every CLI keeps going, you can still type into CLIs on reachable PCs, and `git` commits
  and pushes still work, because git does not use the database.
- **Pacing carries on alone.** Each PC paces each login with its allowance divided by the PCs last seen running it, and
  stops `MeshOfflinePaceMarginPercent` points (3 by default) below each cutoff.
- **The daemon logs the outage once.** Each call waits at most `MeshConnectTimeoutSeconds` (5 s), so the daemon's tick
  never stalls.

When the server returns, each PC renews its own claims first, then sets a recovery time. No claim is put back in the
queue until `ClaimOrphanGraceMinutes` after that, because silence during an outage does not mean the holder is dead.

Not built yet: the Tickets CLI serving reads from its local copy while the server is down. Until then, ticket reads
fail during an outage unless the local copy is known to be current.

## Install with the one exe

The simplest way to add a PC: one exe, a wizard, done. It runs the same setup as below, with the answers it collects.

1. Get `MindAttic-Orchestrator-Setup-<version>.exe`: from the repo's GitHub releases (`installer-v<version>`), or
   build it with `installer\build.ps1` (see below).
2. Put it anywhere and double-click it. Dropped into an empty folder, or one named `MindAttic` (for example an empty
   `D:\Projects\MindAttic\`), that folder becomes the workspace.
3. Answer the wizard:
   - **Folders.** The workspace folder (default: the exe's folder when it is empty or named `MindAttic`, else
     `D:\Projects\MindAttic\` when D: exists, else `C:\Projects\MindAttic\`) and the Temp and Cache folder (default
     `R:\` when R: exists, else `<workspace drive>:\MindAttic-Temp\`). Both are full paths ending in `\`.
   - **GitHub.** The account the repos come from and the topic that marks them (`mindattic` and `wip`).
   - **Claude logins.** The emails this PC should have, one per line. Optional.
   - **Sign-ins.** Tailscale must be installed and signed in before setup can start; the page has buttons to install
     it (winget) and sign in (`tailscale login`, a browser page). It also explains the two sign-ins that come later.
   - **Ready.** A summary of every answer.
4. Click Install. A console window shows setup's progress live; leave it until it closes. In it you approve one UAC
   prompt (the administrator part), sign in to GitHub (`gh auth login --web`: a browser page and a one-time code) and
   approve Tailscale's `tailscale ssh` check in the browser.
5. After setup, the wizard signs in each Claude login you listed, one after the other: each runs
   `orchestrator login <email>` in a console window and opens its browser sign-in.

The wizard never asks for a password and stores none; every sign-in happens in the browser. If setup stops, the wizard
shows the last lines of the log (`<Temp and Cache folder>MindAttic\Setup\setup-node.log`, or
`C:\MindAttic-Setup\setup-node.log` before that folder is ready) and how to rerun: run the exe again, or double-click
`%LOCALAPPDATA%\MindAttic\Setup\installer\Setup-Node.cmd`, where the exe leaves its copy of the setup scripts. Every
step checks first, so a rerun picks up where it stopped.

Why the exe isn't elevated: setup must run as you, so `%APPDATA%`, `%LOCALAPPDATA%`, GitHub and Claude Code are
yours, and it asks for administrator rights itself (one UAC prompt). An elevated installer would either run setup as
the administrator account or need a second UAC prompt.

**Building it.** `installer\build.ps1` compiles `installer\MindAttic-Orchestrator-Setup.iss` with Inno Setup 7 (or
6) into `R:\MindAttic\Apps\MindAttic.Orchestrator\Installer\MindAttic-Orchestrator-Setup-<version>.exe`, carrying this
checkout's `setup-node.ps1`, `setup-common.ps1` and `Setup-Node.cmd`; the version is `version.ps1`'s number. It stops
if those files hold an IP address (the repo is public). `-Publish` also uploads the exe to the GitHub release
`installer-v<version>`, made when missing.

## Add a machine with one click

You need a Windows 11 PC, an internet connection, and the owner's Tailscale and GitHub accounts.

1. Install Tailscale on the new PC and sign it in with the same account as your other machines. Setup stops with
   instructions if Tailscale is missing or signed out.
2. Run setup, either way:
   - double-click `Setup-Node.cmd` in a copy of this repo; or
   - paste this into PowerShell:

     ```powershell
     irm https://raw.githubusercontent.com/mindattic/MindAttic.Orchestrator/main/setup-node.ps1 | iex
     ```

3. Answer the two folder questions. **Workspace folder** (every repo is a folder inside it): the default is
   `D:\Projects\MindAttic\` when that exists, otherwise `\Projects\MindAttic\` on the drive with the most free space.
   **Temp and Cache folder**: the default is `R:\` when there is an R:, otherwise `MindAttic-Temp\` on the workspace's
   drive. Type a full path (for a laptop, say `C:\Projects\MindAttic\` and `C:\MindAttic-Temp\`) or press Enter for the
   default. Quotes and spaces are trimmed, environment variables are expanded, and the path must be on one of the PC's
   own fixed drives. Setup adds the trailing `\`, creates a folder that isn't there and shows both back. It keeps them
   in `%LOCALAPPDATA%\MindAttic\Setup\setup.json` as `Workspace` and `TempFolder`, and sets them as the user
   environment variables `MINDATTIC_WORKSPACE` and `MINDATTIC_TEMP`, each ending in `\`. Those variables are what the
   other repos read (M.ORCH-T2619). A third folder, the **Release folder**, is where every app's one deployed Release
   build goes, `<Release folder>\<repo>` (MAT-T550; the Orchestrator installs there too). Its default is
   `<Temp and Cache folder>\Apps` (`R:\Apps` on the rig); it is asked with the other two, passed as `-ReleaseFolder`
   (`--release` to `orchestrator node install`, a page of its own in the installer's Folders step), kept as
   `ReleaseFolder` and set as `MINDATTIC_RELEASE`. A rerun only shows the answers. Answers an older setup kept in `drives.json` are
   carried over. A PC that already has `D:\Projects\MindAttic` and an R: isn't asked at all.
   Until every repo reads those variables, some still expect `D:\Projects\MindAttic` and `R:\`. On a PC with no D:,
   setup makes a hidden `<workspace drive>:\MindAttic-D` folder that Windows maps as D: at every boot. Inside it,
   `Projects\MindAttic` is a junction to the workspace, so the whole drive is never shown as D:. On a PC with no R:,
   R: is mapped straight to the Temp and Cache folder. A D: or R: that is already there stays as it is. Nothing is
   formatted.
   Then two more questions: the GitHub account the workspace comes from and the topic that marks the repos to work on
   (press Enter for `mindattic` and `wip`). Setup keeps them in `%LOCALAPPDATA%\MindAttic\Setup\setup.json` as
   `{GitHubOwner, Topic, Workspace}`; the Launcher reads that file to clone a repo the first time a CLI is opened for
   it. A PC that already has the workspace takes the defaults without asking.
   The Orchestrator reads all four through one resolver, `SetupConfig` in MindAttic.SideBar.Term (M.ORCH-T2623):
   the variables, then `setup.json`, then `D:\Projects\MindAttic` and `R:\`. Every default path it has is built from
   them: the temp root (`<Temp>\Temp`), backups (`<Temp>\Backup\MindAttic`), deployed apps such as the Launcher and
   Tickets Desktop (`<Temp>\MindAttic\Apps\<repo>\Release`), timelapse captures, the worktree root
   (`<workspace>.worktrees`), the GunGreenEyes workspace beside the workspace, and the hooks' workspace; the roster's
   topic is `Topic`. Vault settings that hold one of these paths keep any value you set; only their defaults follow
   setup. setup-node's log moves from `C:\MindAttic-Setup` to `<Temp>\MindAttic\Setup` once the folders are chosen.
4. Answer the three owner prompts:
   - **UAC.** One prompt, for the administrator part: the D: and R: mappings above (or a blank disk with
     `-FormatBlankDisk`), long paths, git, GitHub CLI, the .NET 10 SDK, Python 3, Node.js LTS, and a firewall rule that opens the
     gateway's port (7443) on the Tailscale interface only.
   - **GitHub sign-in.** A browser page opens. Use the account that can push to the `mindattic` repos.
   - **Tailscale SSH browser check.** Setup makes this PC's own SQL login on the shared server through
     `tailscale ssh`. Tailscale asks you in a browser to approve it. Your approval is what authorises the login.
5. Wait. Setup then clones the workspace root, MindAttic.Agency (the agent standard) and the core repos (the other repos come when first needed),
   deploys MindAttic.Vault, MindAttic.Tickets, MindAttic.Orchestrator and MindAttic.Launcher,
   installs the agent hooks, starts the dashboard, turns the gateway on bound to the Tailscale address, and joins the
   mesh. The log is `R:\MindAttic\Setup\setup-node.log`.
6. **Sign in each Claude login by hand.** In the dashboard use a login's Sign in tab, or run
   `orchestrator login <email>` (`orchestrator login` alone lists them). Credentials stay in that PC's own Vault and
   `~/.claude-accounts` folders and are never copied between PCs. Copying them could sign the other PC out.

Setup is safe to run again. Every step checks first and does only what is missing, so it repairs a half-finished node
and changes nothing on a finished one. It never stops the daemon, the CLIs or the dashboard.

Options (pass them after the script or `Setup-Node.cmd`):

| Option | Effect |
| --- | --- |
| `-GitHubOwner <account>` | The GitHub account the workspace and its repos come from, so setup doesn't ask. Default `mindattic`. |
| `-Topic <topic>` | The GitHub topic that marks the repos to work on, so setup doesn't ask. Default `wip`. |
| `-AllRepos` | Clone every repo tagged with the topic now. Without it setup clones only MindAttic.Agency and the core repos (Vault, Tickets, Launcher, Orchestrator, Scheduler), the library repos when it has to pack packages, and the Launcher clones the rest when first needed. |
| `-CoreOnly` | The default now; still accepted. |
| `-Redeploy` | Run the four apps' `run.ps1` again even when they are installed. Use it to update a node. |
| `-Server <name>` | The Tailscale name of a remote shared server. Default `mindattic-01`, ignored when `database.json` connects to this machine's own SQL Server. |
| `-Workspace <path>` | The workspace folder, a full path, so setup doesn't ask. Use it for unattended runs. |
| `-TempFolder <path>` | The Temp and Cache folder, a full path, so setup doesn't ask. |
| `-FormatBlankDisk` | Format a spare disk with no partitions as D: (and a second as R:). Without it D: and R: are folders mapped at every boot, because a disk holding a filesystem Windows can't read also looks blank. |
| `-InstallDrive <letter>` | Older form of `-Workspace`: `D` means `D:\Projects\MindAttic\`, another drive `<drive>:\MindAttic-D\Projects\MindAttic\`. |
| `-TempDrive <letter>` | Older form of `-TempFolder`: `R` means `R:\`, another drive `<drive>:\MindAttic-R\`. |
| `-ChooseFolders` | Ask the two folder questions again, even if they were answered before. `-ChooseDrives` still works. A D: or R: that is already there stays as it is. |

What setup leaves on the PC:

- `%APPDATA%\MindAttic\Mesh\database.json` and `%APPDATA%\MindAttic\MindAttic.Tickets\database.json`: this PC's name
  and its connection to the shared server. The SQL password is random, is made on this PC, and stays only in these
  two files, in plain text: they are not encrypted, your Windows account is what protects them, and the login reaches
  only the two shared databases over the tailnet. Setup never overwrites either file once it holds a connection, and
  stops if the Tickets one points at another SQL Server (see the [operator runbook](MESH_OPERATIONS.md)). The
  environment variable `MINDATTIC_MESH_SQLSERVER` overrides the mesh connection.
- A SQL login `mesh_<machine>` on the shared server, with rights on the two shared databases only.

New PCs pair with the rest by themselves. After setup, each existing PC's daemon looks at the member list every
`MeshPairCheckSeconds` (300 s) and pairs with any new live member.

## Add a machine from another machine

A new PC needs only Tailscale and one approval; any machine already in the mesh does the rest (M.ORCH-T2628).

Once, on any mesh machine (the first time only): `orchestrator node install-key`. It makes the mesh install key, keeps its
private half DPAPI-sealed in `%APPDATA%\MindAttic\Mesh\`, and its gateway serves the public half at `/mesh/install-key`.

On the new PC (sitting at it):

1. Install Tailscale (https://tailscale.com/download/windows) and sign in with the same account as your other machines.
2. Run `enable-mesh-install.cmd -FromNode <a mesh machine's tailnet name>` (from the repo, or the installer's folder; the
   one-exe installer's "Remote install" page does the same). Approve the one UAC prompt. It turns on Windows' OpenSSH Server
   on the Tailscale address only, with key sign-in only, and trusts the mesh install key. Without a copy of the repo:
   `irm https://raw.githubusercontent.com/mindattic/MindAttic.Orchestrator/main/enable-mesh-install.ps1 -OutFile $env:TEMP\emi.ps1`,
   then in an administrator PowerShell `& $env:TEMP\emi.ps1 -FromNode <name>`.

Then from any mesh machine:

```
orchestrator node install <new-pc> --check
orchestrator node install <new-pc> --workspace E:\Projects\MindAttic\ --temp E:\MindAttic-Temp\ --logins you@example.com
```

`--check` says whether the PC answers, its sshd lets the key in, and the session is an administrator's and whose profile it
is. The install copies setup-node.ps1 and its helpers there and runs it with `-NonInteractive` (a missing answer stops it
with the option to give, instead of a question), its log streaming to your terminal. Options: `--user` (the PC's Windows
account, default yours; it must be the owner's own profile there, since %APPDATA%, gh and Claude Code go into it),
`--workspace`, `--temp`, `--github-owner`, `--topic`, `--logins`, `--redeploy`.

What still needs you: GitHub's sign-in prints a one-time code in your terminal; open https://github.com/login/device in
any browser and enter it. Claude logins can't be finished from another machine (their sign-in returns to a browser on the
new PC), so the install ends by naming each one to sign in there with `orchestrator login <email>` or the dashboard's
Sign in tab. The dashboard is started in the signed-in user's session on the new PC; when nobody is signed in there, it
starts at the next sign-in.

To turn remote install off: `orchestrator node install <pc> --disable`, or `enable-mesh-install.cmd -Disable` on the PC.
See [MESH_OPERATIONS.md](MESH_OPERATIONS.md#the-mesh-install-key) for the key and its security.

## Remove a machine

Run this on any other PC of the mesh, not on the one being removed:

```powershell
orchestrator mesh remove <machine>
```

It deletes the PC's row from the member list, asks every reachable peer to revoke its key and drop its remote, does the
same locally, and drops the PC's `mesh_<machine>` SQL login on the shared server through `tailscale ssh` (it prints the
T-SQL to run there if it cannot). A removed PC is cut off on its next request. The machine name is 1 to 40 letters,
digits, dots, dashes or underscores. If a step cannot finish, the command says which and exits 2; run it again.

For a lost or stolen laptop see "Revoke a lost laptop" in [Mesh operations](MESH_OPERATIONS.md).

## Pin work to a machine or a login

You decide which PC and which login works a repo or a ticket (M.ORCH-T2624):

```powershell
orchestrator pin MindAttic.Orchestrator --machine desk-pc            # the repo's work only on desk-pc
orchestrator pin M.ORCH-T123 --login ryan@example.com                # this ticket only on that login, any PC
orchestrator pin M.ORCH-T124 --machine laptop --login amy@example.com
orchestrator pins                                                    # every pin, who set it and when
orchestrator unpin M.ORCH-T123
```

- A ticket ID pins that ticket; anything else is a repo name. A ticket's own pin overrides its repo's.
- The shared database refuses a pinned ticket's claim to any other PC or login, whichever path asks: `/allocate`'s
  `next --claim`, `orchestrator claim`, the daemon's lease pass. `/allocate` also skips pinned work it can't have, so it
  isn't asked for again and again ("N pinned to another machine or login wait for it"). Starting a pinned ticket from the
  dashboard on the wrong PC is refused; with no login chosen it opens on the pinned login, or waits until that login is
  signed in on this PC.
- A pin to a login refuses a claim whose login isn't known.
- A pin applies to new claims. Work already claimed elsewhere when you pin it carries on until it is released.
- In the dashboard, right-click a CLI tab and use **Pin to...** to pin its repo or its ticket to this PC, its login, or
  both, or to unpin. A pin already set shows a pin mark and what it is pinned to.
- Any PC can set or clear any pin, so a pin to a PC that is switched off can still be cleared from another.
- Pins need shared schema version 3. On an older schema `pin` says to run setup-node.ps1 and nothing is pinned.

## Commands

| Command | What it does |
| --- | --- |
| `orchestrator mesh serve` | Turns this PC's gateway on, bound to its Tailscale address, and records its URL and certificate pin on its member row. Waits up to `MeshServeWaitSeconds` for the daemon to start the gateway. |
| `orchestrator mesh join [--again]` | Pairs this PC with every other member. `--again` pairs anew with members already paired (each gets a new key). |
| `orchestrator mesh remove <machine>` | Removes a machine, as above. |
| `orchestrator login [email]` | Signs a Claude login in on this PC. |
| `orchestrator pin <repo\|ticket-id> [--machine NAME] [--login EMAIL]` | Pins a repo's or a ticket's work to a PC and/or a login, as above. |
| `orchestrator unpin <repo\|ticket-id>` | Clears its pin. |
| `orchestrator pins` | Lists every pin. |
| `orchestrator may-close <ID> --session <sid>` | Used by the commit gate. Exit 2 refuses a close while another PC, or another CLI here, holds the ticket. |

`mesh admit` also exists but is run by the gateway, not by you.

## FAQ

**Do I need the mesh to use the Orchestrator?** No. A PC with no mesh config is a mesh of one and behaves as it always
did.

**Can a PC work while the others are off?** Yes. Any PC can claim and work as long as the shared server is reachable.

**Does a closed laptop lose its ticket?** Its claim lapses after the lease. The ticket returns to the queue
`ClaimOrphanGraceMinutes` later, not at once, because a sleeping laptop often still holds uncommitted work. If it
wakes first and nobody took the ticket, it renews and carries on. If somebody did, the laptop's CLI is told "this
ticket moved to <machine>; commit or drop your work", its close is refused, and it can still push commits.

**Why must I sign each login in on each PC?** Credentials are never copied. Claude's refresh tokens rotate, so a copy
on one PC can sign the other out.

**Why is a PC greyed out?** It has not sent a heartbeat for `MeshPeerStaleSeconds`. It is asleep, offline or off.

**Why does a PC say "needs update"?** It is on an older mesh protocol. Re-run setup there with `-Redeploy`.

**Where is the log?** `R:\MindAttic\Setup\setup-node.log` for setup. The daemon logs mesh events with the rest of its
log.

**Is it safe to put secrets in this repo?** No. The repo is public. Setup writes no secret into any file in the repo.
