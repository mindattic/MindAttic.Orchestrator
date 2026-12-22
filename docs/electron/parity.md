# WPF to Electron parity

One row for each thing the WPF dashboard does, with the file it lives in and the Electron ticket that replaces it (`none` where no
ticket covers it yet). Owner direction 2026-12-07: WPF is frozen and Electron reaches parity (M.ORCH-T3807, M.ORCH-T3765, M.ORCH-T3832).
The sections below are written by separate tickets; each adds only its own section. The WPF shell column (M.ORCH-T4779) says how
`src/MindAttic.Orchestrator.WpfShell` covers each row: its window shows the same renderer as Electron (M.ORCH-T4588), so a row
Electron has is `as Electron`, a row Electron has not built is `not built`, and host-specific rows name their task.

## State at v1101 (M.ORCH-T4332)

Read from the live sweeps of 2026-12-08 and the commits since; no test suite has been run on this work, and the tests
named below that were written with their commits are written, not run.

- Electron: all 32 routes show content or a proper empty state with no console errors (M.ORCH-T4313, M.ORCH-T4321).
  Tauri shows the same on the same renderer (M.ORCH-T4324), and so does the WPF shell (M.ORCH-T4588). Not built: the Flow graph page, the Team Wall (rows 28, 40),
  CLI tab and tree-row context menus beyond Change Color (row 59, M.ORCH-T3597) and the chat pages (the ChatHost chain).
  Open: M.ORCH-T4317, the ticket route does not scroll the ticket into view (the kit tree has no scroll-to). The
  frontends' own state is in [frontends.md](frontends.md), [maui.md](maui.md) and [maui-parity.md](maui-parity.md).
- Window title, Electron, Tauri and MAUI: `MindAttic Orchestrator v{N} ({Platform})` (M.ORCH-T4299, row 82); the WPF
  shell sets its own (M.ORCH-T4588, M.ORCH-T4611).
- WPF shell host natives, read from [frontends.md](frontends.md) (25e44a646): its own window (M.ORCH-T4600, M.ORCH-T4609),
  a second launch hands over only a route or `orchestrator://` link (M.ORCH-T4601), tray menu and hide-to-tray
  (M.ORCH-T4531), clipboard reads and page-only zoom (M.ORCH-T4590), dropped paths (M.ORCH-T4607), admin shell, desktop
  pin, timelapse, host instructions and `app_build` as OrchestratorWebShell natives (M.ORCH-T4585), the terminal over the
  term relay (M.ORCH-T4585) and notifications as the kit's Windows toasts.
- Moved into Core, so every frontend gets them: Quick Load All (M.ORCH-T4112, 9aefe3bf), restore all at UiHost's start
  (M.ORCH-T4290, 980010a0), the Claude session id on the open-CLI seam so a saved tab reopens with `claude --resume`
  (M.ORCH-T4292, f05ef2be), peer CLIs mirrored as tabs while `MeshMirrorPeerTabs` is on (M.ORCH-T4181, 6c592ae6), and
  `cmd.allocate.set` reaching the other mesh machines' CLIs through `POST /mesh/allocate` (M.ORCH-T4293, eb753b41).
  Not done: each person's last tab is not
  reselected at start (M.ORCH-T4302).
- Daemon test runs: suite runs have a memory ceiling (`MainTestsMemoryCeilingGb`, default 16, 0 is off) and are the first
  thing the memory guard ends (M.ORCH-T4312, bc10bbe0). The setting `MainTestsEnabled` (default true, mesh-shared;
  `orchestrator settings --main-tests <ON>`) switches the Daemon's main-line suites, bisect and feature gate off
  (M.ORCH-T4325, 44ad82f3). The owner has it off for now, until the three frontends reach their epic milestones; that
  is a setting, not something the code holds.

## Main window (M.ORCH-T3863)

Source paths are under `src/MindAttic.Orchestrator.Wpf/`. `xaml` = `MainWindow.xaml`, `cs` = `MainWindow.xaml.cs`; other partials are named
in full. Electron ticket names are all `M.ORCH-T`; `none` means no ticket yet and one has to be filed.

### Panels and named regions (MainWindow.xaml)

| # | WPF thing | Source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- |
| 1 | Root grid, compact/phone layout switch, `PhonePickers`, `DrawerButton` (sidebar drawer) | xaml `Root`, `MainWindow.Compact.cs` (`WantsCompact`, `ApplyCompact`, `FitToScreen`) | M.ORCH-T3597, M.ORCH-T3823 | as Electron (M.ORCH-T4588) |
| 2 | `MainMenuBar` (Dashboard, Projects, Git, Settings, Shells) | xaml, `MainWindow.MainMenu.cs` `MainMenu_Click` | M.ORCH-T3612 | as Electron (M.ORCH-T4588) |
| 3 | `Sidebar` with `TopRow` panel group | xaml `Sidebar`, `TopRow` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 4 | Sidebar panel order and collapsed state kept, shared across mesh nodes | `MainWindow.SidebarPanels.cs` (`AttachSidebarPanels`, `SaveSidebarLayout`, `SharedPanelOrder`) | M.ORCH-T3623 | as Electron (M.ORCH-T4588) |
| 5 | `OrgStrip` organization pills | xaml `OrgStrip` | M.ORCH-T3746 | as Electron (M.ORCH-T4588) |
| 6 | `LoginTabStrip` / `LoginTabScroller` flat login tabs with status icon, idle, busy, thinking-count, asking, locked and disabled badges | xaml `LoginTabItem`, `Tab*Badge` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 7 | `LoginTabMoreButton` and `LoginTabAddButton` ("+ Add") | xaml, cs `LoginTabMoreButton_Click`, `AddTabButton_Click` | M.ORCH-T3597, M.ORCH-T3742 | as Electron (M.ORCH-T4588) |
| 8 | `LoginTree` machines > logins > CLIs tree: header, chevron, status icon, locked badge, more button, General Prompt placeholder | xaml `LoginTree*`, cs `LoginTreeHeader_*`, `LoginTreeChevron_*` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 9 | Tree child rows (CLI panes) with tooltips, `TreePaneRow`, `TreePaneMoreButton`, `LoginTreeAddLeaf`, `LoginTreeAgents` | xaml, cs `LoginTreeChild_*`, `TreePaneMoreButton_Click`, `LoginTreeAddLeaf_MouseLeftButtonDown` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 10 | Tree drag and drop: reorder a CLI, drop onto another login to move it, drop line adorner, Ctrl+drag to switch login | cs `LoginTreeChildRow_*`, `LoginTree_Drop`, `TransferAsync`, `ReorderWithPlaceholder`, `DropLineAdorner`; `LoginDragDrop`, `LoginReorderDrag` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 11 | `HostStatsBars` (disks, RAM calm/warn/bad text, `ResourceMessages`) | xaml `HostStatsBars`, `Ram*Text`, `ResourceMessages` | M.ORCH-T3607, M.ORCH-T3839 | as Electron (M.ORCH-T4588) |
| 12 | `MeshMachineGroups` other nodes' sections, `MeshCliRow` (click opens), `MeshAddLeaf` | xaml, cs `ShowPeerRepoWindow` | M.ORCH-T3597, M.ORCH-T3622, M.ORCH-T4129 | as Electron (M.ORCH-T4588) |
| 13 | `TerminalsPanel`, `TerminalsEmptyHint`, `OrgEmptyPanel` | xaml, cs `UpdateTerminalsCover` | M.ORCH-T3601 | as Electron (M.ORCH-T4588) |
| 14 | `TerminalTabStrip` (`TerminalTabs`, scroll left/right, bring selected into view, reorder, sizing) | xaml, cs `SizeTerminalTabs`, `TerminalTabScroll*_Click`, `TerminalTabs_Reordered` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 15 | Terminal tab parts: status icon, idle/busy/goal/asking badges, launcher icon, queue count, name marquee, shared and watched glyphs, close and more buttons, moving spinner | xaml `TerminalTab*`, `TerminalCloseButton`, `TerminalMoreButton`, `TerminalMovingSpinner` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 16 | Tab rename by double-click on the name (inline edit) | cs `TerminalTabName_MouseLeftButtonDown`, `TerminalTabNameEdit_*`, `EndTerminalTabRename` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 17 | `WaitingButton` (jump to CLI waiting on you) | xaml, `JumpToWaitingCommand` | M.ORCH-T3603 | as Electron (M.ORCH-T4588) |
| 18 | `BroadcastBanner` with pause, pause-all and text | xaml `Broadcast*` | M.ORCH-T3601 | as Electron (M.ORCH-T4588) |
| 19 | `AgentsBody` and `TerminalFrame`, `TerminalPanesHost` (hosted CLI view, clipping, focus pinning) | xaml, cs `PinTerminalFocus`, `KeepsFocus`; `TerminalClip`, `TerminalKeyboard`, `TerminalMouse` | M.ORCH-T3601, M.ORCH-T3602 | as Electron (M.ORCH-T4588) |
| 20 | `PromptQueuePanel` (header toggle, list, item text, by-whom, inline edit) | xaml `PromptQueue*`, `MainWindow.PromptQueue.cs` | M.ORCH-T3605 | as Electron (M.ORCH-T4588) |
| 21 | Prompt queue: Alt+Up/Down reorder, F2 edit, Delete cancel, drag reorder, double-click edit, context menu Edit and Cancel | `MainWindow.PromptQueue.cs` `PromptQueueList_*`, `BeginQueueEdit`, `EndQueueEdit` | M.ORCH-T3605, M.ORCH-T3753, M.ORCH-T4159, M.ORCH-T4169 | as Electron (M.ORCH-T4588) |
| 22 | `PromptCompose` box (text, pasted images, message line) | xaml `PromptCompose*`, `MainWindow.PromptCompose.cs` | M.ORCH-T3605 | as Electron (M.ORCH-T4588) |
| 23 | Compose box keys: Enter sends, Alt+V or Ctrl+V pastes a clipboard image, Esc/arrows/Tab/Ctrl+C pass through to the CLI | `MainWindow.PromptCompose.cs` `PromptComposeText_PreviewKeyDown`, `Passthrough` | M.ORCH-T3605, M.ORCH-T3753, M.ORCH-T4188, M.ORCH-T4189 | as Electron (M.ORCH-T4588) |
| 24 | `TerminalUsageChart` | xaml | M.ORCH-T3607 | as Electron (M.ORCH-T4588) |
| 25 | `StatusBar`: `HostStatus`, `ConnectedMembersChip`/`Text`, `NoticesButton`, `Announcer` (screen-reader live text) | xaml, cs `NoticesButton_Click`, `Announce` | M.ORCH-T3597, M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 26 | `TouchBar` for phone: `PhoneStatus`, `SayRow` (`MicButton`, `SayBox`, `SayButton`), `TouchKeysPanel` | xaml, `MainWindow.Compact.cs` `TouchKey_Click`, `MicButton_Click`, `Say`, `Sequence` | M.ORCH-T3597, M.ORCH-T4124 (`PhoneStatus`; Compact layout synced through `cmd.layout.compact`) | as Electron (M.ORCH-T4588) |
| 27 | `Loader` cover with `LoaderSpinner` | xaml | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 28 | Team Wall button and window | `MainWindow.TeamWall.cs` `TeamWallButton_Click`, `ActivityOf` | M.ORCH-T3607 (not built at v1101) | built: panel/wall (`renderer/wall/TeamWall.tsx`), every login's and node's CLIs, terminal and chat, as tiles, those needing the person first |
| 29 | Pop out (interactive, watch only) of a CLI into a viewer window | cs `AddPopOutItems` | M.ORCH-T3833, M.ORCH-T3866 | own window (M.ORCH-T4600, M.ORCH-T4609) |

### Modals in MainWindow.xaml

| # | Modal | Source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- |
| 30 | `LoginsModal` "User Management": add login, sign in all, usage report, mesh logins grid, billing line, credentials list | xaml `LoginsModal`, `OrgToolbar`, `UserCredentialsList` | M.ORCH-T3745, M.ORCH-T3746 | as Electron (M.ORCH-T4588) |
| 31 | `UserSettingsModal`: email, rename and prefix, 5-hour and weekly limits | xaml `UserSettingsModal`, `LimitSection`, `RenameSection` | M.ORCH-T3745, M.ORCH-T3773 | as Electron (M.ORCH-T4588) |
| 32 | `RenameTabModal` (Save, Cancel, Reset, Enter and Esc) | xaml, cs `OpenRenameTab`, `RenameTab*_Click`, `RenameTabBox_KeyDown` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 33 | `CloseCliModal` "Close CLI?" (confirm, cancel; Esc cancels) | xaml, cs `ConfirmCloseTerminal`, `CloseCliModalFor` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 34 | `InboxModal` (empty state, list, actions) | xaml `InboxModal` | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 35 | `PlansModal` and Roadmap | xaml `PlansModal`, Dashboard menu Plans and Roadmap | M.ORCH-T3606 | as Electron (M.ORCH-T4588) |
| 36 | `NotificationsModal` | xaml `NotificationsModal` | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 37 | About message box (version, Debug or Release) | `MainWindow.MainMenu.cs` `ShowAbout`, `AboutText`, `VersionedTitle` | M.ORCH-T3612 | OrchestratorWebShell native (M.ORCH-T4585), `app_build` |
| 38 | Quick Save All and Quick Load All confirm and elapsed-time report | cs `RunQuickAllAsync` | none for the confirm and elapsed-time report; Quick Load All is in Core and toasts what it did (M.ORCH-T4112), which Electron's menu item calls (M.ORCH-T4300) | built (M.ORCH-T4875): each asks first with what it does, Core toasts what it did, and a second toast says how long it took |

### Menus

| # | Menu item | Source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- |
| 39 | Dashboard > New CLI... (Ctrl+Shift+N) | `MainWindow.MainMenu.cs`, cs `ShowNewCliWindow`, `OnNewCliKey` | M.ORCH-T3609 | as Electron (M.ORCH-T4588) |
| 40 | Dashboard > Team Wall | `MainWindow.MainMenu.cs` | M.ORCH-T3607 | as Electron (M.ORCH-T4588) |
| 41 | Dashboard > Inbox (with count) | `MainWindow.MainMenu.cs` | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 42 | Dashboard > Notifications (with count) | `MainWindow.MainMenu.cs` | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 43 | Dashboard > Plans, and the Roadmap item | `MainWindow.MainMenu.cs` | M.ORCH-T3606 | as Electron (M.ORCH-T4588) |
| 44 | Dashboard > Open Tickets | `MainWindow.MainMenu.cs` `OpenTicketsAppCommand` | M.ORCH-T3905 | as Electron (M.ORCH-T4588) |
| 45 | Dashboard > User Management | `MainWindow.MainMenu.cs` | M.ORCH-T3745 | as Electron (M.ORCH-T4588) |
| 46 | Dashboard > Settings | `MainWindow.MainMenu.cs` | M.ORCH-T3748 | as Electron (M.ORCH-T4588) |
| 47 | Dashboard > Quick Save All, Quicksave shown CLI, Quick Load All | `MainWindow.MainMenu.cs` | M.ORCH-T4113 (Quicksave shown CLI), M.ORCH-T4082 (Quick Load All runs in Core, M.ORCH-T4112; the item calls it, M.ORCH-T4300) | as Electron (M.ORCH-T4588) |
| 48 | Dashboard > About | `MainWindow.MainMenu.cs` | M.ORCH-T3612 | OrchestratorWebShell native (M.ORCH-T4585), `app_build` |
| 49 | Projects > Open Project... | `MainWindow.MainMenu.cs`, cs `ShowOpenProjectWindow` | M.ORCH-T3742 | as Electron (M.ORCH-T4588) |
| 50 | Git > Commit and push projects... | `MainWindow.MainMenu.cs`, cs `OpenCommitProjects` | M.ORCH-T3744 | as Electron (M.ORCH-T4588) |
| 51 | Git > Refresh projects | `MainWindow.MainMenu.cs` | M.ORCH-T3742 | as Electron (M.ORCH-T4588) |
| 52 | Git > Commit + push all dirty projects... | `MainWindow.MainMenu.cs`, cs `ToolbarCommitAllButton_Click`, `CommitAllProjects` | M.ORCH-T3744 | as Electron (M.ORCH-T4588) |
| 53 | Settings > Vault | `MainWindow.MainMenu.cs` | M.ORCH-T3748, M.ORCH-T4283 | as Electron (M.ORCH-T4588) |
| 54 | Settings > Users... (one UsersWindow at a time) | `MainWindow.MainMenu.cs` `OpenUsers` | M.ORCH-T3745 | as Electron (M.ORCH-T4588) |
| 55 | Settings > Project settings | `MainWindow.MainMenu.cs` | M.ORCH-T4284 | as Electron (M.ORCH-T4588) |
| 56 | Settings > Provider submenu (checked provider Add opens on) | `MainWindow.MainMenu.cs` `ProviderMenu` | M.ORCH-T4284 | as Electron (M.ORCH-T4588) |
| 57 | Settings > Model submenu per provider, written to the Launcher command | `MainWindow.MainMenu.cs` `ModelMenu`, `ModelItem` | M.ORCH-T4284 | as Electron (M.ORCH-T4588) |
| 58 | Shells > Command Prompt (Admin), PowerShell (Admin) | `MainWindow.MainMenu.cs`, cs `OpenAdminShell` | M.ORCH-T3612 | OrchestratorWebShell native (M.ORCH-T4585), admin shell |
| 59 | CLI tab and tree-row menu: Rename..., Undock, Dock sessions, Move to login (and "no other signed-in login") | cs `ShowTerminalMenuAsync`, `AddDockItems`, `OnTerminalTabContextMenu` | M.ORCH-T3597, M.ORCH-T4870 | Rename..., Move to (with "No other signed-in login"), Undock and Dock sessions on the tab menu (`cmd.tab.undock`, `cmd.tab.dock`, `cmd.tab.undocked`) |
| 60 | CLI menu: Copy PID, Copy host PID | cs `AddCopyPidItems`, `CopyPid` | M.ORCH-T4869 | the tab menu, through `cmd.cli.pids`; every frontend shares the renderer |
| 61 | CLI menu: Change Color | `MainWindow.ChangeColor.cs` `PaneColorMenu`, `ColorMenu` | M.ORCH-T3748, M.ORCH-T4283 | as Electron (M.ORCH-T4588) |
| 62 | CLI menu: Pin to... (agents pinned to a target) | `MainWindow.PinTo.cs` `PinMenuAsync`, `ChangePinAsync` | none | deferred with the mesh (M.ORCH-T4873): pins live in the shared mesh database, and the mesh is on hold |
| 63 | CLI menu: Share with remote viewers, Mask secrets, Pause broadcast, Share all my sessions | cs `AddBroadcastItems` | M.ORCH-T3601 | as Electron (M.ORCH-T4588) |
| 64 | Login menu: Login, Log out, Lock or Unlock | cs `ShowLoginMenu` | M.ORCH-T3745, M.ORCH-T3773 | as Electron (M.ORCH-T4588) |
| 65 | Login menu: Open Project..., Commit and push projects..., Refresh projects, Discover projects..., Commit + push all dirty projects... | cs `ShowLoginMenu`, `OpenProjectMenuItem`, `DiscoverProjectsAsync` | M.ORCH-T3742, M.ORCH-T3744 | as Electron (M.ORCH-T4588) |
| 66 | Login menu: User Settings..., Change Color, Buy API credits | cs `ShowLoginMenu`; `MainWindow.ChangeColor.cs` `LoginColorMenu` | M.ORCH-T3745, M.ORCH-T3748, M.ORCH-T3746 | as Electron (M.ORCH-T4588) |

### Keyboard shortcuts

| # | Shortcut | Source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- |
| 67 | F5 refresh | xaml `InputBindings` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 68 | Esc (to the CLI while a terminal has focus, else closes modals) | xaml, cs `OnEscape` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 69 | Ctrl+Tab and Ctrl+Shift+Tab next and previous login tab | xaml | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 70 | Ctrl+Left and Ctrl+Right previous and next CLI | xaml | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 71 | Ctrl+J jump to waiting CLI | xaml | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 72 | Ctrl+Shift+N New CLI | cs `OnNewCliKey` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 73 | Ctrl+Shift+B pause or resume broadcast | cs `OnBroadcastKey` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 74 | F2 rename selected CLI tab | cs `OnRenameKey` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 75 | Ctrl+V and Shift+Insert paste (bracketed when the CLI asks) | `TerminalPaste.cs` | M.ORCH-T3601, M.ORCH-T3753 | clipboard reads (M.ORCH-T4590) |
| 76 | Ctrl+C and Ctrl+X copy or cut a selection, else go to the CLI | `TerminalCopy.cs` | M.ORCH-T3601, M.ORCH-T3753 | clipboard reads (M.ORCH-T4590) |
| 77 | Ctrl+Plus, Ctrl+Minus, Ctrl+0 zoom; Ctrl+mouse wheel | cs ctor `model.Zoom.Attach`, `MainWindow_PreviewMouseWheel` | M.ORCH-T3753 | page-only zoom (M.ORCH-T4590) |

State of the keys checked by reading Electron's code against these rows (M.ORCH-T4109; read, not run):

- Shortcuts help: the kit has no shortcuts overlay (M.COMP-T537). Until it does, Help > Keyboard shortcuts opens the kit's
  command palette (`shell.showCommands`, Ctrl+Shift+P), which lists each command with its accelerator.
- Row 68, Esc: matches. `isKeptChord` does not keep Esc, so a focused terminal sends it to the CLI; elsewhere the kit's dialogs close on it.
- Row 21, prompt queue: Alt+Up/Down, F2 and Delete are kit commands on the selected row while a queue's list has focus (`queueCommands.ts`,
  M.ORCH-T4175; the row's own key handler they replace never saw a key, the list holds the focus), and drag reorders. A right click
  or the Menu key opens Edit and Cancel; both match. F2, a double-click and the menu's Edit turn the row's text into a box: Enter
  sends it (`cmd.prompts.edit`, M.ORCH-T4169), Esc or leaving the box drops it, as `EndQueueEdit`. Unlike WPF, focus isn't put back
  on the row after an edit. F2 there does not reach Rename CLI tab, which applies on a CLI's page only.
- Row 23, compose box: Enter, Shift+Enter, Alt+V and an image-only Ctrl+V match (`PromptCompose.tsx`). The passthrough matches
  (M.ORCH-T4189, read, not run): while the draft has no text and no images and the one chosen CLI is a terminal this machine
  hosts, Enter, Esc, the arrows, Tab, Shift+Tab and Ctrl+C go to it through `cmd.term.key` (M.ORCH-T4188), the rule being
  `passthroughKey` in `compose.ts`. Unlike WPF, a key the CLI didn't take is not given back to the box (the box shows that it
  wasn't taken), a tab on another mesh node is not reached, and the keys are bound in the field's own key handler, not as kit
  commands, until the kit fires commands for keys without Ctrl, Alt or Meta inside a text field (M.COMP-T538).
- Rows 75 and 76, terminal: no drawn terminal is left (M.ORCH-T4890); a CliHost CLI shows through the two-lane bridge page
  (`BridgePage.tsx`). A paste of several lines goes through `pastePayload` (bracketed when the CLI asks, confirmed when each line
  would press Enter); Ctrl+C copies a selection and goes to the CLI with none.

### Window and tray behaviours

| # | Behaviour | Source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- |
| 78 | Tray icon: left or double click shows the window, tooltip says daemon running or down | `Tray.cs` | M.ORCH-T3613, M.ORCH-T4288 | tray menu and hide-to-tray (M.ORCH-T4531) |
| 79 | Tray menu: Daemon status label, Open Dashboard, Restart Daemon, Exit | `Tray.cs` | M.ORCH-T3613, M.ORCH-T4288 | tray menu and hide-to-tray (M.ORCH-T4531) |
| 80 | Minimize or close hides to the tray; Exit quits for real; an upgrade asks the dashboard to exit | `Tray.cs`, cs `OnClosing` | M.ORCH-T3613 | tray menu and hide-to-tray (M.ORCH-T4531) |
| 81 | Daemon restart error balloon | `Tray.cs` | M.ORCH-T3613, M.ORCH-T4877 | built: a failed `cmd.daemon.restart` publishes a shared "Couldn't restart the daemon" notice with why, shown by every frontend |
| 82 | Window title `v{X}` | cs `VersionedTitle` | M.ORCH-T3597, M.ORCH-T4299 (`MindAttic Orchestrator v{N} ({Platform})` in Electron, Tauri and MAUI) | title (M.ORCH-T4588, M.ORCH-T4611) |
| 83 | Single instance; second start hands its arguments over (`--quickload-all`, capture, replica, show worker, start repo) | cs `QuickLoadAllRequestedAsync`, `CaptureRequested`, `ReplicaRequested`, `StartRepoAsync`, `ShowAsync` | M.ORCH-T3750 | second launch hands over only a route or `orchestrator://` link (M.ORCH-T4601); `orchestrator quickload-all` with no WPF dashboard calls UiHost's `cmd.sessions.quickLoadAll` itself (UiHostDirect, M.ORCH-T4878); capture and replica are WPF-only and not applicable |
| 84 | Taskbar flash on a toast; toast announced to screen readers | cs `OnToastAdded`, `FlashWindowEx`, `Announce` | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 85 | Restore: reattach every CLI still in its own CliHost, reselect each person's last tab, restore all on start from a save state | cs `Loaded` handler, `HostTerminals`, `ListenForStatus` | M.ORCH-T3613; restore all at start in Core (M.ORCH-T4290), saved tabs reopen with `claude --resume` (M.ORCH-T4292); last-tab reselect not done (M.ORCH-T4302) | as Electron (M.ORCH-T4588) |
| 86 | Term-session resync every 45s while the status stream is down | cs `TermResyncInterval` | M.ORCH-T3622 | as Electron (M.ORCH-T4588) |
| 87 | Status stream handlers: status, figures, pushed state, agent state, ticket change, show worker | cs `OnStatus`, `OnFigures`, `OnPushedState`, `OnAgentState`, `OnTicketChange`, `OnShowWorker` | M.ORCH-T3622, M.ORCH-T3756 | as Electron (M.ORCH-T4588) |
| 88 | Refresh timer: no 5-second refresh while hidden or minimized, catches up on show | cs `Retime`, `RefreshInterval`, `OnShownOrHidden` | none | not applicable (M.ORCH-T4874): UiHost pushes each slice as it changes, so the renderer runs no refresh timer to slow while hidden |
| 89 | Focus stays on the shown CLI (window activate, tab pick, dialog close, toast, page click) | cs `PinTerminalFocus` | M.ORCH-T3601 | as Electron (M.ORCH-T4588) |
| 90 | Sidebar sizes to content; terminal row sizing | cs `SizeSidebarToContent`, `SizeTerminalRow` | M.ORCH-T3597 | as Electron (M.ORCH-T4588) |
| 91 | Phone layout on narrow windows and over Remote Desktop, fit to screen, display-settings change | `MainWindow.Compact.cs` | M.ORCH-T3597, M.ORCH-T3823 | as Electron (M.ORCH-T4588) |
| 92 | Desktop pin and virtual desktops | `DesktopPinPolicy` use in the window | M.ORCH-T3615, M.ORCH-T3754 | OrchestratorWebShell native (M.ORCH-T4585), desktop pin |
| 93 | Timelapse capture of the window | cs `CaptureRequested` | M.ORCH-T3755 | OrchestratorWebShell native (M.ORCH-T4585), timelapse |
| 94 | UI stall detector armed by real input (`stalls`) | cs ctor | none | not applicable (M.ORCH-T4874): a WPF dispatcher probe; the renderer's long tasks are measured by the stress harness (M.ORCH-T3762) |
| 95 | Theme and font follow the Vault setting live | cs ctor `ThemeChoice.Follow` | M.ORCH-T3748, M.ORCH-T4283 | as Electron (M.ORCH-T4588) |
| 96 | Presence (`StartPresence`), connected members chip | cs `Loaded` | M.ORCH-T3622 | as Electron (M.ORCH-T4588) |
| 97 | Automation peer that hides the window's own children from UI Automation | cs `QuietWindowPeer` | none | not applicable (M.ORCH-T4874): a WPF UI Automation workaround for its HWND children; the renderer is one DOM |

## Totals for the Main window section

97 rows; 10 have no Electron ticket yet (rows 38, 47, 55, 56, 57, 60, 62, 88, 94 and 97).

## View models and services (M.ORCH-T3861)

Source paths are under `src/MindAttic.Orchestrator.Wpf/`; `MVM.x` is `ViewModels/MainViewModel.x.cs` and `TVM` is `ViewModels/TerminalsViewModel.cs`. Kind is
command (an `ICommand` or host command), timer (a timer or timed refresh), service (a background watcher or loop) or logic (a rule or
action the view model runs). `none` means no ticket yet and one has to be filed; `WPF-only` means the behaviour is a WPF workaround that Electron does not need.
Most rules already live in Core's dashboard models (M.ORCH-T3679 to T3689, closed); the Electron ticket is the one that shows or runs it there.

### Commands

| # | Behaviour | Kind | WPF source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- | --- |
| 1 | Select a repo tile, Refresh, Clear search, Use ticket text in the prompt | command | `MainViewModel.cs` (`SelectCommand`, `RefreshCommand`, `ClearSearchCommand`, `UseTicketCommand`) | M.ORCH-T3749 | as Electron (M.ORCH-T4588) |
| 2 | Start a session in the selected repo, Open its folder | command | `MainViewModel.cs` (`StartCommand`, `StartSessionAsync`, `OpenFolderCommand`) | M.ORCH-T3609 | as Electron (M.ORCH-T4588) |
| 3 | Dismiss and open a toast (opens the CLI or repo it names) | command | `MainViewModel.cs` (`DismissToastCommand`, `OpenToastCommand`), MVM.Terminal | M.ORCH-T3604 | as Electron (M.ORCH-T4588); toasts are the kit's Windows toasts |
| 4 | Open in Tickets, Open Tickets app, Show roadmap | command | `MainViewModel.cs`, MVM.AppBus (`OpenInTickets`, `StartTickets`) | M.ORCH-T3905, M.ORCH-T3835 | as Electron (M.ORCH-T4588) |
| 5 | Show worker for a ticket (`ShowWorker`) and Show target (`ShowAsync`) | command | MVM.AppBus, MVM.Show | M.ORCH-T3750 | as Electron (M.ORCH-T4588) |
| 6 | Toggle the logins panel, Settings, Project settings | command | MVM.Phases (`ToggleLoginsCommand`, `OpenSettingsCommand`, `OpenProjectSettingsCommand`) | M.ORCH-T3748 | as Electron (M.ORCH-T4588) |
| 7 | Inbox toggle, close, copy action | command | MVM.Inbox | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 8 | Inbox row actions: approve, clear waiting, release, delegate, work now, approve and decline an addition | command | MVM.Inbox (`ActInboxAsync`) | M.ORCH-T3604, M.ORCH-T3899 | as Electron (M.ORCH-T4588) |
| 9 | Notifications bell toggle and close | command | MVM.Notifications | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 10 | Plans toggle, close, open plan, reveal plan | command | MVM.Plans, MVM.Commands | M.ORCH-T3606 | as Electron (M.ORCH-T4588) |
| 11 | Dispatch, release and finish an assigned ticket; show its details; remove its worktree | command | MVM.Phases (`Dispatch`, `Release`, `Finish`, `ShowDetails`), `QueueViewModels.cs` | M.ORCH-T3606 | as Electron (M.ORCH-T4588) |
| 12 | Jump to the next waiting CLI | command | MVM.Waiting (`JumpToWaitingCommand`) | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |
| 13 | Next and previous tab; select a tree child | command | MVM.Tabs, TVM (`NextCommand`, `PreviousCommand`) | M.ORCH-T3753, M.ORCH-T3722 | as Electron (M.ORCH-T4588) |
| 14 | Sign in a tab; Sign in all; Add login; Login and Log out of a login | command | MVM.Tabs (`SignInTabCommand`), MVM.Accounts, MVM.LoginCards, MVM.HostCommands | M.ORCH-T3745 | as Electron (M.ORCH-T4588) |
| 15 | User settings: open, save, cancel, reset limit | command | MVM.LoginCards | M.ORCH-T3745, M.ORCH-T3773 | as Electron (M.ORCH-T4588) |
| 16 | Lock and unlock a login | command | MVM.LoginCards (`ToggleLockCommand`) | M.ORCH-T3773 | as Electron (M.ORCH-T4588) |
| 17 | Delete a login (move its folder to a backup, remove its roster row) | command | MVM.LoginCards (`DeleteLoginCommand`) | M.ORCH-T3745 | as Electron (M.ORCH-T4588) |
| 18 | User management: save and delete a credential | command | MVM.UserManagement | M.ORCH-T3745 | as Electron (M.ORCH-T4588) |
| 19 | Rename a login; set a login's colour | command | MVM.HostCommands, MVM.WorkCommands, MVM.TaskColors | M.ORCH-T3748 | as Electron (M.ORCH-T4588) |
| 20 | Switch organization; set the org limit; set the billing destination | command | MVM.HostCommands, MVM.Orgs, MVM.Billing | M.ORCH-T3746, M.ORCH-T3773 | as Electron (M.ORCH-T4588) |
| 21 | New CLI, Open project, Refresh projects | command | MVM.WorkCommands, `NewCliViewModel.cs` | M.ORCH-T3609, M.ORCH-T3742 | as Electron (M.ORCH-T4588) |
| 22 | Close, rename and move a tab | command | MVM.WorkCommands, TVM (`CloseCommand`, `Rename`) | M.ORCH-T3725 | as Electron (M.ORCH-T4588) |
| 23 | Move a CLI to another account (targets, move, pending-move lock) | command | MVM.Move, `PendingMoves.cs` | M.ORCH-T3725, M.ORCH-T3691 | as Electron (M.ORCH-T4588) |
| 24 | Quicksave the shown CLI; Quick save all; Quick load all; Usage report | command | MVM.Save, MVM.HostCommands, MVM.Report | M.ORCH-T3891, M.ORCH-T3612 | as Electron (M.ORCH-T4588) |
| 25 | Commit all dirty projects | command | MVM.Tabs (`CommitAllProjectsAsync`) | M.ORCH-T3744 | as Electron (M.ORCH-T4588) |
| 26 | Prompt queue: move up, move down, cancel; compose and add with images | command | `PromptQueueViewModel.cs` | M.ORCH-T3605 | as Electron (M.ORCH-T4588) |
| 27 | Send a prompt to a repo's CLI from its tile | command | `RepoTileViewModel.cs` (`SendCommand`) | M.ORCH-T3749 | as Electron (M.ORCH-T4588) |
| 28 | Per-pane share, mask, pause; Pause all, Share all | command | TVM (`ToggleShareCommand`, `ToggleMaskCommand`, `TogglePauseCommand`, `PauseAllCommand`, `ShareAllCommand`) | M.ORCH-T4876 | pause and Pause all built (`cmd.broadcast.pause`, BroadcastBanner, Ctrl+Shift+B); share, mask and Share all deferred with the mesh, which they serve |
| 29 | Mesh sidebar actions: pop out, add on a peer, stop on a peer, open here, sign in on a peer | command | MVM.Mesh, `MeshSidebar.cs` | M.ORCH-T3722, M.ORCH-T3622, M.ORCH-T4129; peer CLIs mirrored as tabs in Core (M.ORCH-T4181) | as Electron (M.ORCH-T4588) |

### Timers, refreshes and background services

| # | Behaviour | Kind | WPF source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- | --- |
| 30 | The dashboard refresh pass (snapshot read off the UI thread, scoped per login, queued when one is running) and its apply in slices | timer | MVM (`RefreshPassAsync`, `ApplyAsync`), `UiSlices.cs` | M.ORCH-T3771, M.ORCH-T3772 | as Electron (M.ORCH-T4588) |
| 31 | Pushed state and figures from the stream, live five-hour and weekly numbers | service | MVM.Stream, MVM.State | M.ORCH-T3720, M.ORCH-T3900 | as Electron (M.ORCH-T4588) |
| 32 | Live-dialed intervals read from the Vault setting at each refresh | logic | `DashboardTimings.cs` | M.ORCH-T4874 | built in Core: every poll's interval is read from the settings after each pass (`BackgroundPoll`, `SideBarPollSeconds`, M.ORCH-T5539); a hidden window costs nothing since UiHost pushes |
| 33 | Mesh dashboard read every MeshDashboardReadSeconds, or SideBarPollSeconds when longer (logins, members, stats, resources, accounts) | timer | MVM.Mesh (`meshTimer`, `MeshTick`) | M.ORCH-T3756 | as Electron (M.ORCH-T4588) |
| 34 | Mesh UI replica follow: shared colours, tab order, expand state, hints, lost-edit and not-applied toasts | service | MVM.Mesh, MVM.TaskColors, MVM.Terminals, MVM.Expansion | M.ORCH-T3623, M.ORCH-T3756 | as Electron (M.ORCH-T4588) |
| 35 | Presence mark published every 5 s and read for the sidebar | timer | MVM.Presence (`presenceTimer`), MVM.PresenceSidebar | M.ORCH-T3873 | as Electron (M.ORCH-T4588) |
| 36 | Shared lock follow | service | MVM.LockSync | M.ORCH-T3873 | as Electron (M.ORCH-T4588) |
| 37 | Waiting-CLI scan every 300 ms and its 1 s watch; tab flag and notice | timer | MVM.Waiting (`waitingTimer`, `waitingWatch`) | M.ORCH-T3725, M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 38 | Tab clock: last-updated and stale-usage lines and token counts, once a minute | timer | MVM.TabStatus (`clockTimer`, `CountTabTokens`) | M.ORCH-T3681, M.ORCH-T3921 | as Electron (M.ORCH-T4588) |
| 39 | Tab status: light, activity, thinking word, counts, locked and disabled words, usage text | logic | MVM.TabStatus | M.ORCH-T3725, M.ORCH-T3681 | as Electron (M.ORCH-T4588) |
| 40 | Tabs mirror: the tab list written for other readers | service | MVM.TabsMirror | M.ORCH-T3778 | as Electron (M.ORCH-T4588) |
| 41 | Accounts, billing, orgs, agents, live activity, host stats and drives applied from each snapshot | logic | MVM.Accounts, MVM.Billing, MVM.Orgs, MVM.Agents, MVM.LiveActivity, MVM.HostStats | M.ORCH-T3739, M.ORCH-T3900 | as Electron (M.ORCH-T4588) |
| 42 | Assigned tickets, closed tickets, user queues and friendly ticket names | logic | MVM.Assigned | M.ORCH-T3606, M.ORCH-T3900 | as Electron (M.ORCH-T4588) |
| 43 | Notices: stale checkouts, machines waiting to join, cap, dismiss, mesh lines | logic | MVM.Notices | M.ORCH-T3604, M.ORCH-T3899 | as Electron (M.ORCH-T4588) |
| 44 | Shared toasts published and pruned across the mesh | logic | `SharedToasts.cs`, MVM (`PruneToasts`) | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 45 | Remote consent toasts from the consent client | logic | MVM.HostStats (`ShowConsentToasts`) | M.ORCH-T3604 | as Electron (M.ORCH-T4588) |
| 46 | Plans and phases read, phase fractions, roadmap | logic | MVM.Plans, MVM.Phases | M.ORCH-T3606, M.ORCH-T3900 | as Electron (M.ORCH-T4588) |
| 47 | Allocate tick each refresh and the allocate-paused line | service | MVM.Phases (`allocate.Tick`), MVM.HostStats | M.ORCH-T3773, M.ORCH-T3825, M.ORCH-T4286; `cmd.allocate.set` reaches the other mesh machines (M.ORCH-T4293) | as Electron (M.ORCH-T4588) |
| 48 | Disk and node admission gate before a session starts | logic | MVM (`StartSessionAsync`: `DiskGuard`, `NodeAdmission`) | M.ORCH-T3839, M.ORCH-T3877 | as Electron (M.ORCH-T4588) |
| 49 | Restore state captured on exit and reselected on start; restore-all on start | service | MVM.Restore, MVM.Save (`RestoreAllOnStartAsync`) | M.ORCH-T3613, M.ORCH-T4290 (restore all on start, in Core) | as Electron (M.ORCH-T4588) |
| 50 | Stop all timers on shutdown | logic | MVM.TimerShutdown | WPF-only | WPF-only |
| 51 | Idle parking: park each CLI idle past ParkIdleCliMinutes, one-shot timer to the soonest due | timer | `IdleParker.cs` | M.ORCH-T4871 | ChatHost parks a chat idle past ParkIdleCliMinutes (carried on the `flow.report` answer): its claude.exe ends, its page stays, its next message resumes it |
| 52 | Launcher respawn: a new Launcher opens when a login's last CLI tab closes | logic | `LauncherRespawn.cs`, `AfterChange.cs` | M.ORCH-T4872 | replaced: a login's page with no CLI shows Start a chat (folder and first message, `cmd.cli.new` as a chat); nothing opens unasked |
| 53 | UI-thread scheduler and after-notification posting | service | `WpfUiScheduler.cs`, `AfterChange.cs` | WPF-only (M.ORCH-T3762 covers budgets) | WPF-only |
| 54 | Repo tile and host row updates and per-second ticks | timer | `RepoTileViewModel.cs` (`Tick`, `Update`) | M.ORCH-T3749 | as Electron (M.ORCH-T4588) |
| 55 | Agent and state colours, accessible palette | logic | `Palette.cs` | M.ORCH-T3648 | as Electron (M.ORCH-T4588) |
| 56 | Esc closes the topmost panel; value converters | logic | `WindowCommands.cs` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) |

### Terminal view model (TerminalsViewModel.cs)

| # | Behaviour | Kind | WPF source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- | --- |
| 57 | Open a pane (local, hosted, mirrored), Undock, Close asked, Kill | logic | TVM (`Open`, `Undock`, `CloseAsked`, `Kill`) | M.ORCH-T3601, M.ORCH-T3692 | as Electron (M.ORCH-T4588) |
| 58 | Reattach and resync to CliHost sessions at start; orphan watch | service | TVM (`ReattachAsync`, `ResyncAsync`, `WatchForOrphan`) | M.ORCH-T3692 | as Electron (M.ORCH-T4588) |
| 59 | Session events and watcher events from CliHost | service | TVM (`OnTermSession`, `OnWatchers`) | M.ORCH-T3692 | as Electron (M.ORCH-T4588) |
| 60 | Typing window and not-sent timers | timer | TVM (`typingTimer`, `notSentTimer`) | M.ORCH-T3602 | as Electron (M.ORCH-T4588) |
| 61 | Presume-busy timer after input | timer | TVM (`presumeTimer`, `Presume`) | none | not applicable (M.ORCH-T4874): a chat's turn.start and turn.end say exactly when it works, and a terminal's badge comes from TermActivity |
| 62 | Prune ended tabs after EndedTabMinutes | timer | TVM (`PruneEnded`) | M.ORCH-T4871 | not needed: the tabs feed drops an exited session at its next pass, so no ended tab lingers |
| 63 | Publish timer for pane state at 300 ms | timer | TVM (`publishTimer`) | M.ORCH-T3720 | as Electron (M.ORCH-T4588) |
| 64 | Agent status, remote activity and pushed state applied to a pane | logic | TVM (`ApplyAgentStatus`, `ApplyRemoteActivity`, `ApplyPushedState`) | M.ORCH-T3725, M.ORCH-T3727 | as Electron (M.ORCH-T4588) |
| 65 | Rename, auto-name, recolour, order and login look | logic | TVM (`Rename`, `ConsiderAutoName`, `Recolor`, `SetOrder`, `ApplyLook`) | M.ORCH-T3725 | as Electron (M.ORCH-T4588) |
| 66 | Park and unpark a pane | logic | TVM (`MarkParked`, `Unpark`) | M.ORCH-T4871 | a parked chat keeps its page; sending to it is the unpark |
| 67 | Working sets per pane | logic | TVM (`ApplyWorkingSets`) | none | not applicable (M.ORCH-T4874): WPF trimmed its own panes' memory; chats are parked instead (M.ORCH-T4871) |
| 68 | Broadcast state read and applied to panes | logic | TVM (`ReadBroadcast`, `SetBroadcast`) | none | built in Core: BroadcastPause and the `broadcast` slice, shown by BroadcastBanner (M.ORCH-T4874 checked) |
| 69 | Prompt queue sync per session | logic | TVM (`SyncQueues`, `QueueOf`) | M.ORCH-T3605 | as Electron (M.ORCH-T4588) |
| 70 | Input, selection, bracketed paste and host mode follow | logic | TVM (`WriteInput`, `ReadSelection`, `SetLocalBracketed`, `FollowHostMode`) | M.ORCH-T3601, M.ORCH-T3602 | as Electron (M.ORCH-T4588) |

### Services

| # | Behaviour | Kind | WPF source | Electron ticket | WPF shell |
| --- | --- | --- | --- | --- | --- |
| 71 | Desktop pin: keep MindAttic windows on Desktop 1 (event hooks, scope policy) | service | `Services/DesktopPinWatcher.cs`, `Services/DesktopPinPolicy.cs` | M.ORCH-T3754 | OrchestratorWebShell native (M.ORCH-T4585) |
| 72 | Virtual desktop access | service | `Services/VirtualDesktops.cs` (in Core at `Desktop/VirtualDesktops.cs`, M.ORCH-T4065) | M.ORCH-T3754 | OrchestratorWebShell native (M.ORCH-T4585) |
| 73 | Timelapse frame capture on a timer, frames kept across restarts | timer | `Services/TimelapseCapture.cs` | M.ORCH-T3755 | OrchestratorWebShell native (M.ORCH-T4585) |
| 74 | Timelapse GIF stitching | service | `Services/TimelapseGif.cs` | M.ORCH-T3755 | OrchestratorWebShell native (M.ORCH-T4585) |
| 75 | Render fault logging with GPU memory and commit charge | service | `Services/RenderFaults.cs` | none | not applicable (M.ORCH-T4874): WPF render thread faults; a renderer crash is reloaded and logged by Electron main (M.ORCH-T3717) |
| 76 | Restart into session restore after the render thread fails | service | `Services/RenderRestart.cs` | M.ORCH-T3717 | as Electron (M.ORCH-T4588) |

### Totals for the view models and services section

76 rows. Rows with no Electron ticket yet: 10 (rows 28, 32, 51, 52, 61, 62, 66, 67, 68, 75); a ticket for each is for M.ORCH-T3832 to file.

## Windows, terminal and viewer (M.ORCH-T3859)

Source paths are under `src/MindAttic.Orchestrator.Wpf/` unless they start with `Term.Wpf/` or `TermViewer/`. The last two columns stay empty for M.ORCH-T3765. `none` means no ticket yet; M.ORCH-T3832 files it.

| # | WPF item | Source | Electron ticket | WPF shell | Checked on SnowCrash | Checked on Omni |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Chart height: share of frame, floor, cap, phone-layout floor yields | `TerminalChartHeight.cs` | M.ORCH-T3730 | as Electron (M.ORCH-T4588) | | |
| 2 | Clip native terminal HWND to its scroll view | `TerminalClip.cs` | none (xterm is DOM, no HWND; note on M.ORCH-T3729) | not applicable | | |
| 3 | Ctrl+C copies selection else interrupts CLI; Ctrl+X cuts | `TerminalCopy.cs` | M.ORCH-T3729 | as Electron (M.ORCH-T4588) | | |
| 4 | Go to tab: raise a Launcher host's Windows Terminal window and its tab (UIA) | `TerminalFocus.cs` | none | not applicable: no CLI runs in a Windows Terminal Launcher host under the new frontends; CLIs are chats (M.ORCH-T4853) | | |
| 5 | Ctrl+V and Shift+Insert paste, CR newlines, bracketed paste, mode tracked | `TerminalPaste.cs`, `Term.Wpf/RelayInput.cs` | M.ORCH-T3729 | as Electron (M.ORCH-T4588) | | |
| 6 | Multi-line paste confirm | `TerminalPaste.cs` | M.ORCH-T3729 | as Electron (M.ORCH-T4588) | | |
| 7 | Navigation keys (arrows, Home, End, Page) reach the CLI, not the page scroller | `TerminalKeyboard.cs` | M.ORCH-T3729 | as Electron (M.ORCH-T4588) | | |
| 8 | Esc and window key bindings stand aside while a terminal holds focus | `TerminalKeyboard.cs` (`GateBindings`, `HoldsFocus`) | M.ORCH-T3753 | as Electron (M.ORCH-T4588) | | |
| 9 | Ctrl+Left/Right switch CLI tabs, Ctrl+J next waiting CLI, kept chords (Ctrl+Tab, F5) | `TerminalKeyboard.cs` | M.ORCH-T3753 | as Electron (M.ORCH-T4588) | | |
| 10 | Win32 focus detection inside the renderer HWND | `TerminalKeyboard.cs` | none (DOM focus) | not applicable | | |
| 11 | Mouse wheel scrolls the terminal under the cursor, no click first | `TerminalMouse.cs` | M.ORCH-T3729 | as Electron (M.ORCH-T4588) | | |
| 12 | Terminal view swaps hosted relay for in-process fallback; disposes HWNDs | `TerminalView.cs`, `Term.Wpf/TerminalWindows.cs` | M.ORCH-T3731 | terminal over the term relay (M.ORCH-T4585) | | |
| 13 | Login drag onto another login (Ctrl+drag) switches to it | `LoginDragDrop.cs` | M.ORCH-T3726 | as Electron (M.ORCH-T4588) | | |
| 14 | Login reorder drag with drop line, shared order across mesh | `LoginReorderDrag.cs` | M.ORCH-T3726 | as Electron (M.ORCH-T4588) | | |
| 15 | Session restore: continuous state file, crash dump, offer reopen, `claude --resume` | `SessionRestore.cs` | M.ORCH-T3752 | as Electron (M.ORCH-T4588) | | |
| 16 | Ticket IDs in text link to Tickets Desktop | `TicketText.cs` | M.ORCH-T3750, M.ORCH-T3946 | OrchestratorWebShell native (M.ORCH-T4585), open via `carry_out` | | |
| 17 | Tickets button opens or raises Tickets Desktop | `TicketsApp.cs` | M.ORCH-T3835 | OrchestratorWebShell native (M.ORCH-T4585), open via `carry_out` | | |
| 18 | Opener: reveal in Explorer, open file, runnable files open in editor, diff in VS Code | `Opener.cs` | none | OrchestratorWebShell native (M.ORCH-T4585), open and reveal via `carry_out` | | |
| 19 | Dashboard font Segoe UI or bundled Outfit, live swap | `FontChoice.cs` | M.ORCH-T3748 | as Electron (M.ORCH-T4588) | | |
| 20 | Light or dark theme, saved, live | `ThemeChoice.cs` | M.ORCH-T3748 | as Electron (M.ORCH-T4588) | | |
| 21 | Change Color on login and CLI tabs | `MainWindow.ChangeColor.cs` | M.ORCH-T3748, M.ORCH-T4283 | as Electron (M.ORCH-T4588) | | |
| 22 | CLI windows: window mode opens a CLI in its own viewer window | `CliWindows.cs` | M.ORCH-T3730, M.ORCH-T3833 | own window (M.ORCH-T4600, M.ORCH-T4609) | | |
| 23 | Dashboard window (repo tiles, queue, audit), single instance | `DashboardWindow.cs` | M.ORCH-T3749 | as Electron (M.ORCH-T4588) | | |
| 24 | Notices window: full status messages, Copy all, approve/refuse joining machines | `NoticesWindow.cs` | M.ORCH-T3732 | as Electron (M.ORCH-T4588) | | |
| 25 | Users window: lock/unlock, delete with confirm | `UsersWindow.cs` | M.ORCH-T3745 | as Electron (M.ORCH-T4588) | | |
| 26 | New CLI window: machine, login, repo, opening prompt, peer refusal | `NewCliWindow.cs` | M.ORCH-T3741 | as Electron (M.ORCH-T4588) | | |
| 27 | Open Project window: ticked tree, filter, provider and model, a project's right-click Commit... | `OpenProjectWindow.cs` | M.ORCH-T3742, M.ORCH-T4222 | as Electron (M.ORCH-T4588) | | |
| 28 | Discover Projects window | `DiscoverProjectsWindow.cs` | M.ORCH-T3742 | as Electron (M.ORCH-T4588) | | |
| 29 | Build Workspace window: clone with log and progress | `BuildWorkspaceWindow.cs` | M.ORCH-T3743, M.ORCH-T4294 | as Electron (M.ORCH-T4588) | | |
| 30 | Welcome window: tools, GitHub, workspace, Claude sign-in steps | `WelcomeWindow.cs` | M.ORCH-T3743, M.ORCH-T4294 | as Electron (M.ORCH-T4588) | | |
| 31 | Commit project window | `CommitProjectWindow.cs` | M.ORCH-T3744, M.ORCH-T4222 | as Electron (M.ORCH-T4588) | | |
| 32 | Commit and push projects window, Pick changed | `CommitProjectsWindow.cs` | M.ORCH-T3744 | as Electron (M.ORCH-T4588) | | |
| 33 | Commit + push all window | `CommitAllWindow.cs` | M.ORCH-T3744 | as Electron (M.ORCH-T4588) | | |
| 34 | Team Wall window: paged grid of read-only terminals, offline gateways, pause when minimized | `TeamWallWindow.cs` | M.ORCH-T3738 (not built at v1101) | built: panel/wall; tiles on screen only are watched (cmd.wall.watch), and a hidden wall watches nothing | | |
| 35 | Team Wall tile: font fit, click to type or open larger | `TeamWallTile.cs` | M.ORCH-T3738 | as Electron (M.ORCH-T4588) | | |
| 36 | Tray: hide on close, daemon state tooltip, Exit | `Tray.cs` | M.ORCH-T3751, M.ORCH-T4288 | tray menu and hide-to-tray (M.ORCH-T4531) | | |
| 37 | Term.Wpf: headless screen model, text view, frame (libghostty) | `Term.Wpf/TermScreen.cs`, `ScreenFrame.cs`, `TerminalTextView.cs`, `ScreenTerminal.cs`, `IScreenSink.cs` | M.ORCH-T3729 | terminal over the term relay (M.ORCH-T4585) | | |
| 38 | Term.Wpf: selection (drag, word, line, scrollback), mouse reports with Shift | `Term.Wpf/TerminalSelection.cs` | M.ORCH-T3729 | terminal over the term relay (M.ORCH-T4585) | | |
| 39 | Term.Wpf: key input as win32-input-mode, focus reports, query replies | `Term.Wpf/TerminalKeyInput.cs` | M.ORCH-T3729 | terminal over the term relay (M.ORCH-T4585) | | |
| 40 | Term.Wpf: render pacing, scrollbar, grid sizing | `Term.Wpf/TerminalScreenHost.cs`, `TerminalScrollbar.cs` | M.ORCH-T3729 | terminal over the term relay (M.ORCH-T4585) | | |
| 41 | Term.Wpf: mirror font fit | `Term.Wpf/MirrorFontFit.cs` | M.ORCH-T3730 | terminal over the term relay (M.ORCH-T4585) | | |
| 42 | Term.Wpf: pending input held while stream is down | `Term.Wpf/PendingInput.cs` | none | terminal over the term relay (M.ORCH-T4585) | | |
| 43 | Term.Wpf: relay connection, reconnect, viewer roles, relay tap | `Term.Wpf/RelayConnection.cs`, `RelayTerminal.cs`, `RelayTap.cs` | M.ORCH-T3729, M.ORCH-T3731 | terminal over the term relay (M.ORCH-T4585) | | |
| 44 | Term.Wpf: UI stall probe | `Term.Wpf/UiStallProbe*.cs` | none | terminal over the term relay (M.ORCH-T4585) | | |
| 45 | TermViewer: fallback viewer exits when dashboard is up or session held | `TermViewer/Program.cs` | M.ORCH-T3833 | own window (M.ORCH-T4600, M.ORCH-T4609) | | |
| 46 | TermViewer: viewer window, keys, paste, copy, End CLI, folds back when dashboard is up | `TermViewer/ViewerWindow.cs` | M.ORCH-T3833 | own window (M.ORCH-T4600, M.ORCH-T4609) | | |
| 47 | TermViewer: remote pop-out through a teammate's gateway, watch-only unless interact | `TermViewer/RemoteViewer.cs` | M.ORCH-T3833 | own window (M.ORCH-T4600, M.ORCH-T4609) | | |

### Totals for the windows, terminal and viewer section

47 rows. Rows with no Electron ticket yet: 6.
