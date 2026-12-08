# WPF to Electron parity

One row for each thing the WPF dashboard does, with the file it lives in and the Electron ticket that replaces it (`none` where no
ticket covers it yet). Owner direction 2026-12-07: WPF is frozen and Electron reaches parity (M.ORCH-T3807, M.ORCH-T3765, M.ORCH-T3832).
The sections below are written by separate tickets; each adds only its own section.

## Main window (M.ORCH-T3863)

Source paths are under `src/MindAttic.Orchestrator.Wpf/`. `xaml` = `MainWindow.xaml`, `cs` = `MainWindow.xaml.cs`; other partials are named
in full. Electron ticket names are all `M.ORCH-T`; `none` means no ticket yet and one has to be filed.

### Panels and named regions (MainWindow.xaml)

| # | WPF thing | Source | Electron ticket |
| --- | --- | --- | --- |
| 1 | Root grid, compact/phone layout switch, `PhonePickers`, `DrawerButton` (sidebar drawer) | xaml `Root`, `MainWindow.Compact.cs` (`WantsCompact`, `ApplyCompact`, `FitToScreen`) | M.ORCH-T3597, M.ORCH-T3823 |
| 2 | `MainMenuBar` (Dashboard, Projects, Git, Settings, Shells) | xaml, `MainWindow.MainMenu.cs` `MainMenu_Click` | M.ORCH-T3612 |
| 3 | `Sidebar` with `TopRow` panel group | xaml `Sidebar`, `TopRow` | M.ORCH-T3597 |
| 4 | Sidebar panel order and collapsed state kept, shared across mesh nodes | `MainWindow.SidebarPanels.cs` (`AttachSidebarPanels`, `SaveSidebarLayout`, `SharedPanelOrder`) | M.ORCH-T3623 |
| 5 | `OrgStrip` organization pills | xaml `OrgStrip` | M.ORCH-T3746 |
| 6 | `LoginTabStrip` / `LoginTabScroller` flat login tabs with status icon, idle, busy, thinking-count, asking, locked and disabled badges | xaml `LoginTabItem`, `Tab*Badge` | M.ORCH-T3597 |
| 7 | `LoginTabMoreButton` and `LoginTabAddButton` ("+ Add") | xaml, cs `LoginTabMoreButton_Click`, `AddTabButton_Click` | M.ORCH-T3597, M.ORCH-T3742 |
| 8 | `LoginTree` machines > logins > CLIs tree: header, chevron, status icon, locked badge, more button, General Prompt placeholder | xaml `LoginTree*`, cs `LoginTreeHeader_*`, `LoginTreeChevron_*` | M.ORCH-T3597 |
| 9 | Tree child rows (CLI panes) with tooltips, `TreePaneRow`, `TreePaneMoreButton`, `LoginTreeAddLeaf`, `LoginTreeAgents` | xaml, cs `LoginTreeChild_*`, `TreePaneMoreButton_Click`, `LoginTreeAddLeaf_MouseLeftButtonDown` | M.ORCH-T3597 |
| 10 | Tree drag and drop: reorder a CLI, drop onto another login to move it, drop line adorner, Ctrl+drag to switch login | cs `LoginTreeChildRow_*`, `LoginTree_Drop`, `TransferAsync`, `ReorderWithPlaceholder`, `DropLineAdorner`; `LoginDragDrop`, `LoginReorderDrag` | M.ORCH-T3597 |
| 11 | `HostStatsBars` (disks, RAM calm/warn/bad text, `ResourceMessages`) | xaml `HostStatsBars`, `Ram*Text`, `ResourceMessages` | M.ORCH-T3607, M.ORCH-T3839 |
| 12 | `MeshMachineGroups` other nodes' sections, `MeshCliRow` (click opens), `MeshAddLeaf` | xaml, cs `ShowPeerRepoWindow` | M.ORCH-T3597, M.ORCH-T3622 |
| 13 | `TerminalsPanel`, `TerminalsEmptyHint`, `OrgEmptyPanel` | xaml, cs `UpdateTerminalsCover` | M.ORCH-T3601 |
| 14 | `TerminalTabStrip` (`TerminalTabs`, scroll left/right, bring selected into view, reorder, sizing) | xaml, cs `SizeTerminalTabs`, `TerminalTabScroll*_Click`, `TerminalTabs_Reordered` | M.ORCH-T3597 |
| 15 | Terminal tab parts: status icon, idle/busy/goal/asking badges, launcher icon, queue count, name marquee, shared and watched glyphs, close and more buttons, moving spinner | xaml `TerminalTab*`, `TerminalCloseButton`, `TerminalMoreButton`, `TerminalMovingSpinner` | M.ORCH-T3597 |
| 16 | Tab rename by double-click on the name (inline edit) | cs `TerminalTabName_MouseLeftButtonDown`, `TerminalTabNameEdit_*`, `EndTerminalTabRename` | M.ORCH-T3597 |
| 17 | `WaitingButton` (jump to CLI waiting on you) | xaml, `JumpToWaitingCommand` | M.ORCH-T3603 |
| 18 | `BroadcastBanner` with pause, pause-all and text | xaml `Broadcast*` | M.ORCH-T3601 |
| 19 | `AgentsBody` and `TerminalFrame`, `TerminalPanesHost` (hosted CLI view, clipping, focus pinning) | xaml, cs `PinTerminalFocus`, `KeepsFocus`; `TerminalClip`, `TerminalKeyboard`, `TerminalMouse` | M.ORCH-T3601, M.ORCH-T3602 |
| 20 | `PromptQueuePanel` (header toggle, list, item text, by-whom, inline edit) | xaml `PromptQueue*`, `MainWindow.PromptQueue.cs` | M.ORCH-T3605 |
| 21 | Prompt queue: Alt+Up/Down reorder, F2 edit, Delete cancel, drag reorder, double-click edit, context menu Edit and Cancel | `MainWindow.PromptQueue.cs` `PromptQueueList_*`, `BeginQueueEdit`, `EndQueueEdit` | M.ORCH-T3605, M.ORCH-T3753 |
| 22 | `PromptCompose` box (text, pasted images, message line) | xaml `PromptCompose*`, `MainWindow.PromptCompose.cs` | M.ORCH-T3605 |
| 23 | Compose box keys: Enter sends, Alt+V or Ctrl+V pastes a clipboard image, Esc/arrows/Tab/Ctrl+C pass through to the CLI | `MainWindow.PromptCompose.cs` `PromptComposeText_PreviewKeyDown`, `Passthrough` | M.ORCH-T3605, M.ORCH-T3753 |
| 24 | `TerminalUsageChart` | xaml | M.ORCH-T3607 |
| 25 | `StatusBar`: `HostStatus`, `ConnectedMembersChip`/`Text`, `NoticesButton`, `Announcer` (screen-reader live text) | xaml, cs `NoticesButton_Click`, `Announce` | M.ORCH-T3597, M.ORCH-T3604 |
| 26 | `TouchBar` for phone: `PhoneStatus`, `SayRow` (`MicButton`, `SayBox`, `SayButton`), `TouchKeysPanel` | xaml, `MainWindow.Compact.cs` `TouchKey_Click`, `MicButton_Click`, `Say`, `Sequence` | M.ORCH-T3597 |
| 27 | `Loader` cover with `LoaderSpinner` | xaml | M.ORCH-T3597 |
| 28 | Team Wall button and window | `MainWindow.TeamWall.cs` `TeamWallButton_Click`, `ActivityOf` | M.ORCH-T3607 |
| 29 | Pop out (interactive, watch only) of a CLI into a viewer window | cs `AddPopOutItems` | M.ORCH-T3833, M.ORCH-T3866 |

### Modals in MainWindow.xaml

| # | Modal | Source | Electron ticket |
| --- | --- | --- | --- |
| 30 | `LoginsModal` "User Management": add login, sign in all, usage report, mesh logins grid, billing line, credentials list | xaml `LoginsModal`, `OrgToolbar`, `UserCredentialsList` | M.ORCH-T3745, M.ORCH-T3746 |
| 31 | `UserSettingsModal`: email, rename and prefix, 5-hour and weekly limits | xaml `UserSettingsModal`, `LimitSection`, `RenameSection` | M.ORCH-T3745, M.ORCH-T3773 |
| 32 | `RenameTabModal` (Save, Cancel, Reset, Enter and Esc) | xaml, cs `OpenRenameTab`, `RenameTab*_Click`, `RenameTabBox_KeyDown` | M.ORCH-T3597 |
| 33 | `CloseCliModal` "Close CLI?" (confirm, cancel; Esc cancels) | xaml, cs `ConfirmCloseTerminal`, `CloseCliModalFor` | M.ORCH-T3597 |
| 34 | `InboxModal` (empty state, list, actions) | xaml `InboxModal` | M.ORCH-T3604 |
| 35 | `PlansModal` and Roadmap | xaml `PlansModal`, Dashboard menu Plans and Roadmap | M.ORCH-T3606 |
| 36 | `NotificationsModal` | xaml `NotificationsModal` | M.ORCH-T3604 |
| 37 | About message box (version, Debug or Release) | `MainWindow.MainMenu.cs` `ShowAbout`, `AboutText`, `VersionedTitle` | M.ORCH-T3612 |
| 38 | Quick Save All and Quick Load All confirm and elapsed-time report | cs `RunQuickAllAsync` | none |

### Menus

| # | Menu item | Source | Electron ticket |
| --- | --- | --- | --- |
| 39 | Dashboard > New CLI... (Ctrl+Shift+N) | `MainWindow.MainMenu.cs`, cs `ShowNewCliWindow`, `OnNewCliKey` | M.ORCH-T3609 |
| 40 | Dashboard > Team Wall | `MainWindow.MainMenu.cs` | M.ORCH-T3607 |
| 41 | Dashboard > Inbox (with count) | `MainWindow.MainMenu.cs` | M.ORCH-T3604 |
| 42 | Dashboard > Notifications (with count) | `MainWindow.MainMenu.cs` | M.ORCH-T3604 |
| 43 | Dashboard > Plans, and the Roadmap item | `MainWindow.MainMenu.cs` | M.ORCH-T3606 |
| 44 | Dashboard > Open Tickets | `MainWindow.MainMenu.cs` `OpenTicketsAppCommand` | M.ORCH-T3905 |
| 45 | Dashboard > User Management | `MainWindow.MainMenu.cs` | M.ORCH-T3745 |
| 46 | Dashboard > Settings | `MainWindow.MainMenu.cs` | M.ORCH-T3748 |
| 47 | Dashboard > Quick Save All, Quicksave shown CLI, Quick Load All | `MainWindow.MainMenu.cs` | none |
| 48 | Dashboard > About | `MainWindow.MainMenu.cs` | M.ORCH-T3612 |
| 49 | Projects > Open Project... | `MainWindow.MainMenu.cs`, cs `ShowOpenProjectWindow` | M.ORCH-T3742 |
| 50 | Git > Commit and push projects... | `MainWindow.MainMenu.cs`, cs `OpenCommitProjects` | M.ORCH-T3744 |
| 51 | Git > Refresh projects | `MainWindow.MainMenu.cs` | M.ORCH-T3742 |
| 52 | Git > Commit + push all dirty projects... | `MainWindow.MainMenu.cs`, cs `ToolbarCommitAllButton_Click`, `CommitAllProjects` | M.ORCH-T3744 |
| 53 | Settings > Vault | `MainWindow.MainMenu.cs` | M.ORCH-T3748 |
| 54 | Settings > Users... (one UsersWindow at a time) | `MainWindow.MainMenu.cs` `OpenUsers` | M.ORCH-T3745 |
| 55 | Settings > Project settings | `MainWindow.MainMenu.cs` | none |
| 56 | Settings > Provider submenu (checked provider Add opens on) | `MainWindow.MainMenu.cs` `ProviderMenu` | none |
| 57 | Settings > Model submenu per provider, written to the Launcher command | `MainWindow.MainMenu.cs` `ModelMenu`, `ModelItem` | none |
| 58 | Shells > Command Prompt (Admin), PowerShell (Admin) | `MainWindow.MainMenu.cs`, cs `OpenAdminShell` | M.ORCH-T3612 |
| 59 | CLI tab and tree-row menu: Rename..., Undock, Dock sessions, Move to login (and "no other signed-in login") | cs `ShowTerminalMenuAsync`, `AddDockItems`, `OnTerminalTabContextMenu` | M.ORCH-T3597 |
| 60 | CLI menu: Copy PID, Copy host PID | cs `AddCopyPidItems`, `CopyPid` | none |
| 61 | CLI menu: Change Color | `MainWindow.ChangeColor.cs` `PaneColorMenu`, `ColorMenu` | M.ORCH-T3748 |
| 62 | CLI menu: Pin to... (agents pinned to a target) | `MainWindow.PinTo.cs` `PinMenuAsync`, `ChangePinAsync` | none |
| 63 | CLI menu: Share with remote viewers, Mask secrets, Pause broadcast, Share all my sessions | cs `AddBroadcastItems` | M.ORCH-T3601 |
| 64 | Login menu: Login, Log out, Lock or Unlock | cs `ShowLoginMenu` | M.ORCH-T3745, M.ORCH-T3773 |
| 65 | Login menu: Open Project..., Commit and push projects..., Refresh projects, Discover projects..., Commit + push all dirty projects... | cs `ShowLoginMenu`, `OpenProjectMenuItem`, `DiscoverProjectsAsync` | M.ORCH-T3742, M.ORCH-T3744 |
| 66 | Login menu: User Settings..., Change Color, Buy API credits | cs `ShowLoginMenu`; `MainWindow.ChangeColor.cs` `LoginColorMenu` | M.ORCH-T3745, M.ORCH-T3748, M.ORCH-T3746 |

### Keyboard shortcuts

| # | Shortcut | Source | Electron ticket |
| --- | --- | --- | --- |
| 67 | F5 refresh | xaml `InputBindings` | M.ORCH-T3753 |
| 68 | Esc (to the CLI while a terminal has focus, else closes modals) | xaml, cs `OnEscape` | M.ORCH-T3753 |
| 69 | Ctrl+Tab and Ctrl+Shift+Tab next and previous login tab | xaml | M.ORCH-T3753 |
| 70 | Ctrl+Left and Ctrl+Right previous and next CLI | xaml | M.ORCH-T3753 |
| 71 | Ctrl+J jump to waiting CLI | xaml | M.ORCH-T3753 |
| 72 | Ctrl+Shift+N New CLI | cs `OnNewCliKey` | M.ORCH-T3753 |
| 73 | Ctrl+Shift+B pause or resume broadcast | cs `OnBroadcastKey` | M.ORCH-T3753 |
| 74 | F2 rename selected CLI tab | cs `OnRenameKey` | M.ORCH-T3753 |
| 75 | Ctrl+V and Shift+Insert paste (bracketed when the CLI asks) | `TerminalPaste.cs` | M.ORCH-T3601, M.ORCH-T3753 |
| 76 | Ctrl+C and Ctrl+X copy or cut a selection, else go to the CLI | `TerminalCopy.cs` | M.ORCH-T3601, M.ORCH-T3753 |
| 77 | Ctrl+Plus, Ctrl+Minus, Ctrl+0 zoom; Ctrl+mouse wheel | cs ctor `model.Zoom.Attach`, `MainWindow_PreviewMouseWheel` | M.ORCH-T3753 |

### Window and tray behaviours

| # | Behaviour | Source | Electron ticket |
| --- | --- | --- | --- |
| 78 | Tray icon: left or double click shows the window, tooltip says daemon running or down | `Tray.cs` | M.ORCH-T3613 |
| 79 | Tray menu: Daemon status label, Open Dashboard, Restart Daemon, Exit | `Tray.cs` | M.ORCH-T3613 |
| 80 | Minimize or close hides to the tray; Exit quits for real; an upgrade asks the dashboard to exit | `Tray.cs`, cs `OnClosing` | M.ORCH-T3613 |
| 81 | Daemon restart error balloon | `Tray.cs` | M.ORCH-T3613 |
| 82 | Window title `v{X}` | cs `VersionedTitle` | M.ORCH-T3597 |
| 83 | Single instance; second start hands its arguments over (`--quickload-all`, capture, replica, show worker, start repo) | cs `QuickLoadAllRequestedAsync`, `CaptureRequested`, `ReplicaRequested`, `StartRepoAsync`, `ShowAsync` | M.ORCH-T3750 |
| 84 | Taskbar flash on a toast; toast announced to screen readers | cs `OnToastAdded`, `FlashWindowEx`, `Announce` | M.ORCH-T3604 |
| 85 | Restore: reattach every CLI still in its own TermHost, reselect each person's last tab, restore all on start from a save state | cs `Loaded` handler, `HostTerminals`, `ListenForStatus` | M.ORCH-T3613 |
| 86 | Term-session resync every 45s while the status stream is down | cs `TermResyncInterval` | M.ORCH-T3622 |
| 87 | Status stream handlers: status, figures, pushed state, agent state, ticket change, show worker | cs `OnStatus`, `OnFigures`, `OnPushedState`, `OnAgentState`, `OnTicketChange`, `OnShowWorker` | M.ORCH-T3622, M.ORCH-T3756 |
| 88 | Refresh timer: no 5-second refresh while hidden or minimized, catches up on show | cs `Retime`, `RefreshInterval`, `OnShownOrHidden` | none |
| 89 | Focus stays on the shown CLI (window activate, tab pick, dialog close, toast, page click) | cs `PinTerminalFocus` | M.ORCH-T3601 |
| 90 | Sidebar sizes to content; terminal row sizing | cs `SizeSidebarToContent`, `SizeTerminalRow` | M.ORCH-T3597 |
| 91 | Phone layout on narrow windows and over Remote Desktop, fit to screen, display-settings change | `MainWindow.Compact.cs` | M.ORCH-T3597, M.ORCH-T3823 |
| 92 | Desktop pin and virtual desktops | `DesktopPinPolicy` use in the window | M.ORCH-T3615, M.ORCH-T3754 |
| 93 | Timelapse capture of the window | cs `CaptureRequested` | M.ORCH-T3755 |
| 94 | UI stall detector armed by real input (`stalls`) | cs ctor | none |
| 95 | Theme and font follow the Vault setting live | cs ctor `ThemeChoice.Follow` | M.ORCH-T3748 |
| 96 | Presence (`StartPresence`), connected members chip | cs `Loaded` | M.ORCH-T3622 |
| 97 | Automation peer that hides the window's own children from UI Automation | cs `QuietWindowPeer` | none |

## Totals for the Main window section

97 rows; 10 have no Electron ticket yet (rows 38, 47, 55, 56, 57, 60, 62, 88, 94 and 97).
