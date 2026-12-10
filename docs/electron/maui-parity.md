# MAUI parity map

> **Retired (M.ORCH-T4596).** Since 2026-12-09 (M.ORCH-T4578) the MAUI app shows the same React renderer as Electron, so
> there are no MAUI pages to build and this per-page map is history. What the app is now: [maui.md](maui.md). Parity of
> the four frontends (Electron, Tauri, the WPF shell, [wpf-shell.md](wpf-shell.md), and the MAUI app) is checked side by
> side under M.ORCH-T4584. The text below is kept as it was on 2026-12-08.

One row for each area of the Electron renderer (`src/MindAttic.Orchestrator.Electron/src/renderer`): the Electron kit
controls it uses, the MAUI kit component the MAUI app needs in their place, the slices and `cmd.*` methods it calls, and
the task under feature M.ORCH-T3927 that builds it. `no task yet` means no ticket covers it; one has to be filed.
Direction: owner 2026-12-07 (M.ORCH-T3807): three frontends on one .NET backend, all fully working, all tested, then
compared. What the MAUI app is and is not: [maui.md](maui.md) (M.ORCH-T4196). The WPF to Electron list is
[parity.md](parity.md).

**State today (v1101): no page is built.** `src/MindAttic.Orchestrator.Maui` and `src/MindAttic.Orchestrator.Blazor` are a
scaffold: the window opens, finds or starts UiHost, sets its title from UiHost's version and writes
`%LOCALAPPDATA%\MindAttic\Orchestrator\maui.log` (M.ORCH-T4329). The root component renders nothing, so no slice is
subscribed or received (M.ORCH-T4331). Every page waits on the kit `MindAttic.Components.Maui` (M.COMP-T503), which is
not built. Every MAUI column below is a plan, read from the tickets of 2026-12-08. No test suite has been run on this
work. M.COMP-T503 names these kit parts: layout shell, tabs, terminal view, chat view, charts, markdown, tree, and a
UiHost protocol client. It names no component by class, so the MAUI kit column gives the part, and the section
[For the MindAttic.Components window](#for-the-mindatticcomponents-window) lists every control that no named part covers.

The MAUI app holds no dashboard logic. A page shows a slice and does what a `cmd.*` method does, as in Electron.

The two last columns are empty on purpose: they are filled in by the live check on SnowCrash and Omni, as in parity.md.

## Rows by renderer area

Folder names are those of the renderer. Electron controls are from `@mindattic/electron-react` and
`@mindattic/electron-shell`, read from each folder's imports. Story tasks: Code area M.ORCH-T4141, Tickets M.ORCH-T4142,
Flow M.ORCH-T4143, settings and dialogs M.ORCH-T4144, windows, tray and shortcuts M.ORCH-T4145.

| # | Area (folder) | Electron kit controls | MAUI kit component | Slices and cmd methods | MAUI task | SnowCrash | Omni |
|---|---|---|---|---|---|---|---|
| 1 | app: routes, areas, menus, key map, deep links, status items, preferences | `defineApp`, `navigateTo`, `runCommand`, `toast`, `prompt`, `useSetting`, `useThemeChoice`, menu and status item contributions | layout shell | `broadcast`, `host.info`, `projects`, `tabs`, `waiting`; `cmd.broadcast.pause`, `cmd.daemon.restart`, `cmd.exe`, `cmd.roadmap.show`, `cmd.sessions.quickSaveAll`, `cmd.sessions.quicksaveShown`, `cmd.settings.set`, `cmd.tab.rename`, `cmd.tickets.app` | M.ORCH-T4206 (frame), M.ORCH-T4236 (settings, preferences); main menu, shortcuts and deep links: no task yet (story M.ORCH-T4145) | | |
| 2 | sidebar: Code tree, login cards, login menu, org strip, usage bar, mesh rows, peer add | `TreeView`, `TreeNode`, `Badge`, `Button`, `Chip`, `ContextMenu`, `Menu`, `MenuItem`, `IconButton`, `Modal`, `ProgressBar`, `SidebarNav`, `Textbox`, `Tooltip`, `confirm`, `toast` | tree, layout shell | `agents`, `charts`, `logins`, `orgs`, `presence`, `repos`, `sidebar`, `tabs`; `cmd.login.setColour`, `cmd.mesh.startOnPeer`, `cmd.mesh.stopOnPeer`, `cmd.orgs.switch`, `cmd.projects.refresh`, `cmd.sidebar.setExpanded` | M.ORCH-T4207 (tree), M.ORCH-T4216 (cards, menu, org strip), M.ORCH-T4218 (mesh sections, peer add), M.ORCH-T4214 (usage readout) | | |
| 3 | tabs: login tabs, CLI tab strip, tab label, broadcast banner, drag and drop | `TabStrip`, `TabItem`, `Button`, `Spinner`, `DropPosition`, `TAB_DRAG_TYPE`, `confirm`, `toast` | tabs | `broadcast`, `presence`, `tabs`; `cmd.broadcast.pause`, `cmd.tab.close`, `cmd.tab.move`, `cmd.tabs.reorder` | M.ORCH-T4206 (tab list), M.ORCH-T4217 (badges, rename, close, reorder, move, banner) | | |
| 4 | terminal: CLI page, usage strip, focus, `/term` connection | `Terminal`, `TerminalSession` (rich), `Chart` (rich), `Badge`, `Button`, `confirm`, `toast`, `usePlatform` | terminal view (xterm.js through JS interop), charts | `charts`; `cmd.tab.restart`; UiHost `/term` binary socket | M.ORCH-T4208 (live pane), M.ORCH-T4210 (type, paste, resize), M.ORCH-T4224 (usage chart) | | |
| 5 | chat: Claude chat page | none in the renderer today: Electron has no chat page folder yet, only `chat` references in `prompts/compose.ts`, `dialogs/newCli.ts` and `sidebar/rows/LeafRow.tsx` | chat view, markdown | ChatHost `chat.create`, `chat.list`, `chat.send`, `chat.subscribe`, `chat.history`, `chat.respond` and the rest of `/chat` ([architecture.md](architecture.md) section 5) | M.ORCH-T4212 (client), M.ORCH-T4213 (pane), M.ORCH-T4226 (tool and thinking cards), M.ORCH-T4230 (asks, composer) | | |
| 6 | prompts: queue panel, compose box | `ListView`, `ListRowState`, `TextArea`, `Checkbox`, `Button`, `IconButton`, `ContextMenu`, `Tooltip`, `EmptyState`, command contribution | layout shell (list, text area; named by no part) | `prompts`, `tabs`, `waiting`; `cmd.prompts.deliverNow`, `cmd.prompts.image`, `cmd.prompts.queue`, `cmd.prompts.remove`, `cmd.prompts.reorder` | M.ORCH-T4219 | | |
| 7 | notices: notices panel, inbox, notifications, toast bridge, bell | `ListView`, `Modal`, `Button`, `Select`, `StatusBarItem`, `TitleBarMenu`, `toast`, `ToastAction`, `NotificationBell` (rich) | layout shell (modal, toast, status bar; named by no part) | `assigned`, `inbox`, `notices`, `notifications`, `tabs`, `waiting`; `cmd.inbox.act`, `cmd.notices.dismiss`, `cmd.notifications.markRead`, `cmd.queue.release`, `cmd.queue.start` | M.ORCH-T4220 | | |
| 8 | work: assigned panel, agents panel, repo tiles | `Tabs`, `Card`, `Badge`, `Button`, `Select`, `Textbox`, `EmptyState` | tabs, layout shell | `agents`, `assigned`, `repos`; `cmd.queue.release`, `cmd.queue.start` | M.ORCH-T4221 | | |
| 9 | plans: plans modal, phases view | `Modal`, `Card`, `ProgressBar`, `Badge`, `Button`, `EmptyState`, `navigateTo` | layout shell | `phases`, `plans`; `cmd.plans.close`, `cmd.plans.open`, `cmd.plans.reveal`, `cmd.roadmap.show` | M.ORCH-T4223 | | |
| 10 | live: live activity, host stats | `Card`, `Badge`, `IconButton`, `ProgressBar`, `EmptyState`, `Sparkline` (rich) | charts | `activity`, `hostStats` | M.ORCH-T4224 | | |
| 11 | pacing: pacing and allocation panel | `Toggle`, `Button`, `Badge`, `EmptyState`, settings contribution, `toast` | layout shell | `unattended`; `cmd.orgs.allow`, `cmd.orgs.disallow`, `cmd.settings.set`, `cmd.unattended.pauseAll`, `cmd.unattended.resumeAll`, `cmd.users.lock` | M.ORCH-T4225 | | |
| 12 | people: users window, user settings, user management, organizations and billing | `Modal`, `FormRow`, `Textbox`, `Radio`, `RadioGroup`, `Button`, `Badge`, `confirm`, `navigateTo` | layout shell | `billing`, `charts`, `orgs`, `users`; `cmd.billing.set`, `cmd.orgs.limit`, `cmd.orgs.switch`, `cmd.report.usage`, `cmd.users.addLogin`, `cmd.users.delete`, `cmd.users.deleteCredential`, `cmd.users.lock`, `cmd.users.rename`, `cmd.users.saveCredential`, `cmd.users.signIn`, `cmd.users.signOut` | no task yet (story M.ORCH-T4144) | | |
| 13 | dialogs: new CLI, open project, discover projects, commit project, commit projects, commit all, welcome, build workspace | `Modal`, `Button`, `Card`, `Checkbox`, `Combo`, `FormRow`, `Radio`, `RadioGroup`, `Select`, `Textbox`, `TextArea`, `ProgressBar`, `TreeView`, `TreeNode`, `Badge`, `openFile`, `toast` | tree, layout shell | `logins`, `projects`, `repos`, `sidebar`; `cmd.cli.new`, `cmd.cli.providers`, `cmd.commit.all`, `cmd.commit.changes`, `cmd.commit.run`, `cmd.commit.start`, `cmd.project.open`, `cmd.projects.add`, `cmd.projects.discover`, `cmd.projects.refresh` | no task yet (story M.ORCH-T4144) | | |
| 14 | dashboard: dashboard window, audit panel | `Tabs`, `Badge`, `Button`, `EmptyState` | tabs | `assigned`, `audit`, `repos`; `cmd.audit.run` | no task yet (story M.ORCH-T4145, dashboard windows) | | |
| 15 | tickets: Tickets area (tree, map, filters, working badge, ticket row) | `TreeView`, `TreeNode`, `Badge`, `Button`, `Checkbox`, `Radio`, `RadioGroup`, `Select`, `Textbox`, `ProgressBar`, `EmptyState`, `PageProps` | tree, layout shell | `ticketTree`, `logins`, `sidebar`; `cmd.tickets.collapse`, `cmd.tickets.expand`, `cmd.tickets.reveal` | M.ORCH-T4231 (tree), M.ORCH-T4232 (map, filters, working badge), M.ORCH-T4233 (detail pane) | | |
| 16 | flow: Flow area | `EmptyState` only: Electron's Flow page says "The flow graph isn't in this app yet." until M.ORCH-T3967 lands (M.ORCH-T4327) | charts, layout shell | the flow slices of [flow.md](flow.md); none are read by the renderer yet | M.ORCH-T4234 (graph, strip), M.ORCH-T4235 (table, detail drawer) | | |
| 17 | shell: top tabs, phone layout, presence reporter, timelapse recorder, desktop pinner, zoom, shown terminal | `AreaTabs`, `Button`, `IconButton`, `Portal`, `Textbox`, `useRoute` | layout shell, tabs | `hostStats`, `layout`, `notices`, `repos`, `tabs`; `cmd.desktop.pin`, `cmd.layout.compact`, `cmd.presence.report`, `cmd.timelapse.due`, `cmd.timelapse.frame` | M.ORCH-T4206 (area tabs); phone layout, presence, timelapse, desktop pin: no task yet (story M.ORCH-T4145) | | |
| 18 | pages: home, login, CLI, panel, variants | `EmptyState`, `Badge`, `PageProps` | layout shell | `host.info`, `tabs` | M.ORCH-T4206 (routes); no task yet for the panel and variants pages | | |
| 19 | shared and native: ticket links, host instructions, native bridge | none from the kit; `native/` is Electron's preload bridge (ShellApi, [frontends.md](frontends.md)) | none: the MAUI host answers ShellApi in .NET | `cmd.tickets.app` for ticket links | no task yet (story M.ORCH-T4145) | | |
| 20 | theme: tokens and variants | `useThemeChoice` | tokens (`MindAttic.Components.Tokens`) | none; the variant is a shared preference | M.ORCH-T4236 | | |

## Routes

The route table is `app/pages.ts` and `app/areas.ts`, with `shared/deeplink.ts` for `orchestrator://` links. The areas are
Code (`CmdOrCtrl+1`, kept mounted so terminals stay attached), Tickets (`CmdOrCtrl+2`) and Flow (`CmdOrCtrl+3`).

| Area | Route | Page | Folder (row) | MAUI task |
|---|---|---|---|---|
| Code | `/code` | Home | pages (18) | M.ORCH-T4206 |
| Code | `/code/login/:email` | login page with login tabs | pages (18), tabs (3) | M.ORCH-T4206, M.ORCH-T4217 |
| Code | `/code/cli/:tabId` | CLI page with login tabs: terminal for a `terminal` tab | terminal (4), tabs (3) | M.ORCH-T4208 |
| Code | `/code/panel/:name` | one dashboard panel (names below) | pages (18) and the panel's own folder | by panel, below |
| Code | `/code/variants` | theme variants | pages (18), theme (20) | no task yet |
| Tickets | `/tickets`, `/tickets/:id` | Tickets area | tickets (15) | M.ORCH-T4231 to T4233 |
| Flow | `/flow` | Flow area | flow (16) | M.ORCH-T4234, T4235 |

Panel names (`panels` in `app/areas.ts`) and the row each belongs to: `inbox`, `notifications` (7); `plans`, `phases` (9);
`prompts` (6); `assigned`, `agents`, `repos` (8); `activity`, `hostStats` (10); `users`, `people`, `orgs` (12);
`dashboard` (14); `pacing` (11).

## For the MindAttic.Components window

These are Electron kit controls the renderer uses. `MindAttic.Components.Maui` (M.COMP-T503) names no MAUI counterpart for
them yet, so each is a request for a Razor component. This repo changes nothing in MindAttic.Components; a page waits for
its control, and the missing ones are recorded here and in a note on M.COMP-T503.

| Group | Electron controls | Used in rows |
|---|---|---|
| Inputs | `Button`, `IconButton`, `Textbox`, `TextArea`, `Checkbox`, `Radio`, `RadioGroup`, `Select`, `Combo`, `Toggle`, `FormRow` | 2, 3, 6, 7, 8, 11, 12, 13, 15, 17 |
| Display | `Badge`, `Chip`, `Card`, `ProgressBar`, `Spinner`, `EmptyState`, `Tooltip` | 2 to 4, 8 to 16, 18 |
| Menus | `Menu`, `MenuItem`, `ContextMenu`, `SidebarNav`, `TitleBarMenu`, `StatusBarItem` | 2, 6, 7 |
| Overlays and feedback | `Modal`, `Portal`, `toast`, `ToastAction`, `confirm`, `prompt`, `NotificationBell` | 1 to 3, 7, 9, 12, 13 |
| Lists | `ListView`, `ListRowState` (the tree and tab strip are named parts) | 6, 7 |
| Tab drag and drop | `DropPosition`, `TAB_DRAG_TYPE` | 3 |
| Small charts | `Sparkline` (charts is a named part; the sparkline is not) | 10 |
| Native pickers | `openFile`, `usePlatform` | 4, 13 |
| App contributions | `defineApp`, command, menu, status item and settings contributions, `useSetting`, `useThemeChoice`, `useRoute`, `navigateTo`, `runCommand`, `AreaTabs` | 1, 11, 17, 20 |

The named parts (layout shell, tabs, terminal view, chat view, charts, markdown, tree) still need their controls checked
against the rows above when the kit gets its first components.

## Not in this map

- The chat page, the Flow graph and the MAUI-only pieces (the Blazor typed client, M.ORCH-T4204; hosts found and started,
  M.ORCH-T4203; the slice end-to-end test, M.ORCH-T4215) have no Electron renderer folder to list. They are in the rows
  above only where an Electron area matches.
- The install, `run.ps1` and mesh-deploy tasks (M.ORCH-T4186, T4191, T4193) are not a renderer area.
- Which areas the MAUI app can show on a node is the same as Electron's, except that MAUI has no Linux desktop target
  ([maui.md](maui.md)).
