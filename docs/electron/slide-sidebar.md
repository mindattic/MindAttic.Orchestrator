# The slide-in sidebar

After a deploy, work through [slide-sidebar-live-check.md](slide-sidebar-live-check.md) once.

SideBar's everyday face (story M.ORCH-T5110). Every CLI is its own process, a CliHost, with its own Windows Terminal window.
SideBar is a separate process that only switches between them. It waits off screen. You call it in, pick a CLI, and it gets out
of the way, so the screen stays free for the three or so CLIs you are working in. Any other CLI is under two seconds away.


### Changes of 2026-12-15 (owner's first live look)

- One click on a CLI row brings that CLI forward with the keyboard in its typing box, also when the row was already selected.
- Every CLI row has an × (chats too), always shown; a person's card counts every CLI listed under them, chats included.
- The always-disabled **General Prompt** stand-in row is gone.
- Idle duplicate chat rows clean themselves up: a chat over the same Claude session as another open chat is closed (archived, reopenable) after "Stale chat clean-up (seconds)", 120 by default (M.ORCH-T5146, docs/SERVICES.md "Open chats"). A CLI the crash fallback turned back into a chat reuses its session's open chat, so such twins should not appear in the first place (M.ORCH-T5151).
- An idle chat lists under "CLIs" only while it is in use: one with nothing sent or done in it for "Close an unused chat after (minutes)", 30 by default, is closed (archived, reopenable), such as one a save-state restore or the crash fallback reopened and nobody touched since. Running and waiting chats always list (M.ORCH-T5215, docs/SERVICES.md "Open chats").
- Right-click menus on rows and person cards open at the pointer (the OS menu). Shift+F10 and the Menu key open the
  highlighted row's menu the same way, at the row. The kit's `<ContextMenu native>` reaches Main's menu host through
  `window.mindattic` (the preload's `@mindattic/electron-bridge/preload` import; createApp's `menus: {}` makes the host).
  On Windows, Electron draws the menu as a Chromium menu window of SideBar's own process (class `Chrome_WidgetWin_1`, no
  title, a second one per open submenu), not a Win32 `#32768` menu. It doesn't take focus, so the sidebar stays in while it
  is open, and Escape closes only the menu (M.ORCH-T5223).
- Every icon is a rounded box, never a circle.
- The slide-in and the cover's fade are instant by default and share one speed (`slideMs` in slide.json, 0 = instant); the
  settings cog's **Slide & fade in** slider makes both slower.

## Using it

| To | Do |
|---|---|
| Bring the sidebar in | Rest the pointer on the leftmost pixel column of the leftmost screen for 0.5 s, or press the hotkey (Ctrl+Alt+Space by default) |
| Put it away | Press Escape, press the hotkey again, or click anywhere outside it. An Escape in a dialog, menu or the hotkey capture only closes that |
| See what's waiting on you | Just bring the sidebar in. **Find** at the top lists every CLI waiting on you, across all people, with what it asks |
| Jump to a CLI by name | Start typing part of its repo, its person's name, its ticket or what it's doing, then press Enter. The arrows move the highlight; with nothing typed, 1–9 pick from the waiting list. Each result shows its wait and ticket; pinned CLIs list right after the waiting ones |
| Answer from Find | With a waiting CLI highlighted, **Ctrl+Y** answers Yes and **Ctrl+N** answers No. **Tab** moves into the tree |
| Glance at what a CLI is doing | Rest the pointer on its row (or highlight it in Find). Its last eight screen lines show at the sidebar's foot under its name, person, wait and ticket, and read again every 3 s while you stay |
| Go to whoever has waited longest | Press the next-waiting hotkey (Ctrl+Alt+N by default), with or without the sidebar in. Each press brings the next CLI waiting on you forward, longest wait first, round again. With nothing waiting it says so in a quiet notification |
| See how long a CLI has waited | Its row shows the wait ("12m"); from 10 minutes (a setting) it turns warm. Each person's card and this PC's row say how many wait on you |
| Keep a CLI at the top | Right-click its row › **Pin to the top**. A pin shows before its name; **Unpin** takes it off. A pinned CLI's window also stays where it is when you Arrange, and a CLI brought forward never takes its place |
| Mark a CLI with a colour | Right-click its row › **Colour tag** › a colour; a dot shows before its name. **None** takes it off |
| Filter in Find | Type `is:idle`, `is:busy`, `is:waiting` or `is:pinned` for a state and `@amy` for a person, with or without other words (`@bo is:idle sidebar`). A misspelt `is:` matches nothing |
| Look at one person's work | Right-click their card › **Show only this person**. A strip at the top says whose CLIs show; **Show everyone** brings the rest back. It's remembered (`orch.onlyLogin`) |
| Quiet a CLI for a while | Right-click its row › **Snooze** › 15 minutes, 30 minutes, 1 hour or until 8:00 tomorrow. No notification, no glow, and the next-waiting hotkey skips it; **Wake** ends it early |
| Answer a CLI's question without opening it | Its row shows **Yes** and **No** while it asks. Yes presses Enter (the highlighted first choice), No presses Escape. Nothing is sent if it has stopped asking |
| Reply to a CLI | Right-click its row › **Reply...**, type one line, **Send**. It's typed in with Enter at once, while the CLI is asking or idle (never while it's working) |
| Tell all of someone's CLIs the same thing | Their person row's menu › **Message its CLIs…**. The message is queued on each and sent as soon as that CLI is idle (e.g. "quicksave") |
| Pause a CLI's /allocate | Right-click its row › **Pause /allocate** (its subagents finish, then it stops taking tickets); **Resume /allocate** starts it again. Shown only for a CLI the unattended page lists |
| See who is working on what | Slide-in settings › **Group CLIs by repo**. Each repo gets a heading with its CLI count, and each row names its person. **+ Add** and people with no CLI are in the person view |
| See which ticket a CLI is on | A small chip on its row (e.g. **T5129**): the newest ticket its notifications named. Click it to open the ticket |
| See what a CLI is doing | Its row's tooltip, and the top of the hover preview, give the live activity summary when one is published for it |
| See what finished lately | **Recent** at the sidebar's foot lists the newest ticket events and CLIs that went quiet, with its repo and how long ago; what came since you last opened it is marked, and the count says how many ("Recent (6, 2 new)"). Click one to bring its CLI forward (or open its ticket) |
| Spot a hung CLI | A busy CLI whose screen hasn't changed for 15 minutes (a setting; it can be turned off) shows **stuck?** after its name. Right-click › **Restart (looks stuck)** restarts it on the same login, resuming the same session |
| Hand a CLI to someone else | Right-click its row › **Hand off to** › a person (or drag its row onto theirs). It moves to their login once it's idle; locked logins aren't offered. People are listed with their week used ("Amy · wk 42%"), most room first |
| Drag a row to reorder or hand it off | Press its row and move at least 8 px with the button held (the sidebar's `dragThreshold` setting, 2 to 30 px). A press that moves less is a click, so it selects the row and doesn't drag. A copy of the row follows the pointer and a line or outline shows where it lands. Escape cancels the drag |
| Copy what a CLI last printed | Right-click its row › **Copy its last lines** |
| Work the tree from the keyboard | Click into the tree (or Tab from Find); the arrows move, Home and End jump, Enter brings the highlighted CLI forward, Delete asks to stop it |
| Bring a CLI to the front | Click its row. Its window opens if it had none, and keeps its own screen, place and size; one a pinned sidebar covers moves into the screen beside it |
| Start a CLI for someone | Use **+ Add** under that person. The CLI starts on their login, and its window opens and comes forward |
| Work on one CLI alone | **Shift+Enter** in Find, or right-click its row › **Focus on this alone**. It comes forward and every other CLI window is minimised |
| Stop a CLI | Click the **×** on its row and confirm. The CLI stops and its terminal tab closes. For a minute its toast offers **Reopen**, which starts it again in the same repo on the same login |
| Lay CLI windows out | Press the **Arrange** square and drag, then let go: the picker opens over everything and offers only shapes with one cell for each unpinned CLI, snapping to the one nearest the pointer. Its label says "3 x 2 · 6 CLIs". A press without a drag (or Enter on the square) leaves it open for a click; arrows step between the shapes, Enter applies, Escape or a click elsewhere cancels. **Waiting** lays out just the CLIs waiting on you. Pinned CLIs are left where they are and the grid fills the screen they leave free |
| Change any setting | Click the **cog** in the sidebar's upper right, beside Find. Every Vault setting is listed by section with its value, default and help; type in **Find a setting** to narrow it. A switch, number, choice or text box saves as you change it (a number or text when you leave it or press Enter); a value the engine refuses says why under the row, and **Reset** puts the default back. **Slide-in** at the top sets the slide speed and the overlay fade (ms). **Sidebar** under it sets when a wait turns warm and when a busy CLI counts as stuck. **Open in Vault app** opens MindAttic.Vault.Desktop. Escape closes it |
| Keep a set of CLIs for later | **Layouts › Save** keeps the CLIs whose windows are open. Its button later reopens and arranges them |

### Find

Find takes the keyboard every time the sidebar slides in, so you can type at once. With nothing typed it lists the CLIs
waiting on you (status *asking*), in tree order, each with its person and the question it's asking. Typing narrows every CLI
on this PC to those whose repo or person contains each word you typed, in any case, with those waiting on you first. It lists
up to nine. Enter, or a click, brings that CLI's window forward, and the sidebar slides away.

A CLI waiting on you glows, both here and in the tree. With reduced motion set in Windows, the glow holds still instead of
pulsing.

Find, the glow and the waiting list are the Legion panel's top three picks of twenty proposed improvements
(docs/research/SIDEBAR_IMPROVEMENTS_VOTE.md).

### Notifications

When one of this PC's CLIs starts waiting on you, Windows shows a notification naming the CLI, its person and what it asks.
Clicking it brings that CLI's window forward, with no need to slide the sidebar in. It fires once per CLI each time it
starts waiting, and never for what was already waiting when SideBar started. Several CLIs starting to wait at once give one
notification naming them; clicking it brings the first forward. A snoozed CLI gives none. To turn them off, set localStorage
`orch.waitingNotifications` to `off`.

### The tree

**SnowCrash** (this PC) is one collapsible container. Its chevron folds everything below it to one line. Inside it are three
panes, and each one folds by its own chevron (M.ORCH-T5414):

- **Users**: each person (login) with their weekly (Σ) and 5-hour (λ) bars beside their name, and under them one row per
  running CLI, then **+ Add**. With **Group by repo** on, this pane lists the repos instead.
- **Resources**: this PC's drives and RAM.
- **Pacing**: everyone's cutoff chart, each on its own under a header with that person's name (M.ORCH-T5415). The API key has
  no usage window, so it has no chart. After the people, this PC's section has a line for each other provider that reports
  its own limits (Codex): its name and its weekly and 5-hour bars, the cap its CLIs hold at in each tip (M.ORCH-T5626).

Every pane starts open. A pane you fold stays folded after a restart; the folded panes are kept in the renderer's
localStorage as `orch.closedPanes`.

Another machine (Omni, a peer) gets its own section once its mesh link has come up (M.ORCH-T5478). While the link is lost the
whole section greys, its header says why, and its CLI rows go, so nothing there looks live or takes keys; they come back on the
first mesh read after the link does. A PC with no peer, or one whose peer hasn't answered since UiHost started, shows this PC
alone. UiHost tells the renderer with `SidebarMachine.linked` (it came up) and `online` (it is up); the rules are in
docs/MESH_ARCHITECTURE.md, "A peer's section and its link".

A machine row can carry one warning line, in the warn colour (M.ORCH-T5206):

- On a peer's row, while its link stays slow: "Slow link to Omni: 412 ms (over 300 ms)", with "; ProtonVPN is off" added
  when Proton's tunnel is down on this PC. It clears when the link recovers.
- On this PC's row, while a VPN has shrunk the Tailscale adapter under what QUIC needs: "VPN lowered the network packet
  size to 1200, so links use the slower fallback", with a **Copy fix** button that copies
  `netsh interface ipv4 set subinterface Tailscale mtu=1280 store=persistent` (run it as administrator).

Each new problem also gives one Windows notification, never repeated while it lasts. The threshold is the Vault setting
**Slow link warning (ms)** (`MeshSlowLinkWarnMs`, default 300, a slider in the settings cog). The rules are in
docs/MESH_ARCHITECTURE.md, "Slow-link warning".

### Arrange

The sidebar shows one small square (M.ORCH-T5216). Pressing it opens the picker on its own layer: a separate window over
everything, the sidebar and the cover included, not held inside the sidebar's width. Its first cell sits just below the square.
The picker works like a rich-text editor's table picker (Confluence, Word), but it only picks shapes with exactly one cell
for each CLI it will place, pinned ones left out (M.ORCH-T5537). When they don't fill the last row, the open space is left at
the end, at the lower right (M.ORCH-T5538). Six CLIs can go 6x1, 3x2, 2x3 or 1x6; five can go 5x1, 3 over 2, 2 over 2 over 1, or 1x5. The highlight
starts on the squarest shape and snaps to the one nearest the pointer. The cells grow with the pointer, one more column and
one more row than it or the highlight, as far as any shape reaches. Shapes go up to 12 x 6, the most the engine lays out, or
less when the screen's work area runs out right of or below the square. No shape makes a window smaller than it can go
(M.ORCH-T5538): 466 px wide, about Windows Terminal's own minimum, and 200 px tall, both Vault settings ("Arrange: narrowest
window" and "shortest window"). They are measured in the area the grid would really fill, so a pinned sidebar and pinned CLIs
count (`cmd.cli.room`). The engine holds every arrangement to the same limits, saved layouts included. With more CLIs than that holds, they are the shapes
for as many as fit. The label under the cells follows the highlight's last column. It says the shape and how many CLIs it
places: "3 x 2 · 6 CLIs", "3 x 2 · 5 CLIs" with one cell left open, or "72 of 80 CLIs" when not all fit. Pinning or unpinning the sidebar lays
the last shape out again, as the nearest one for the CLIs there are then.

- **Drag:** press the square, move, let go. Letting go over a cell lays out the highlighted shape. Letting go well outside the cells
  cancels.
- **Press without a drag:** the picker stays open and takes the keyboard. Hover moves the highlight and a click applies it.
- **Keyboard:** Enter or Space on the square opens it. Right and Up step to the next wider shape, Left and Down to the next
  taller, Home and End jump to the tallest and the widest, Enter applies, Escape cancels.
- **Cancel:** Escape or a click anywhere else closes it. Neither slides the sidebar away, though a click outside SideBar
  still puts the sidebar away as usual.

The cells are 20 px on a 24 px pitch (the WCAG 2.5.8 spacing exception). Each cell is named by its place ("Column 3, row 2"). The grid
is a `grid` with `aria-multiselectable`, and the keyboard's cell carries a focus ring. The picker window is titled
"Arrange CLI windows", so UI Automation finds it. Applying lays this machine's CLI windows out in that many columns and
rows over the screen the pointer is on. CLIs whose windows are already open go first, then the rest in tree order, up to as many as the grid holds. Each cell is worked out
from the screen's work area (`left + i × width / cols`). The cells therefore fill the area exactly and differ by a pixel at
most. Each window is grown by its invisible resize border so the visible edges meet. On a 5120×1392 work area, 3x2 gives
cells of 1706 or 1707 by 696 pixels. Every window stays its own process; drag one away and it simply leaves the grid.

Pinned CLIs are left out of the arrangement (M.ORCH-T5144). Their windows stay where they are, and the grid fills the largest
rectangle of the screen's work area that no open pinned window overlaps. Every such rectangle has its edges on the screen's
or a pinned window's edges, so those are all that are tried. With two pinned windows side by side over the left half of a
3840-wide screen, 3x1 lays three windows 640 wide over the right half. When the pinned windows leave less than a tenth of that
screen free, the largest free rectangle of another screen is used. When every screen is covered, the grid goes over them.

SideBar remembers the last arrangement: which CLI sits in which cell (M.ORCH-T5143). Bringing forward a CLI whose window isn't
on screen (closed or minimised, and not in a cell already) puts it in a cell held by an unpinned window, and that window is
minimised. A cell whose window has gone is taken first; otherwise the cell given away longest ago, so a fresh arrangement
gives up its last cell first and later ones go round in turn. A pinned CLI keeps its own place, and with no arrangement yet
the CLI comes forward where it is, as before.

### Saved layouts

**Save** keeps the CLIs whose windows are open (none open: every running CLI), each as its person and repo, together with the
grid you last arranged with. If that grid is too small, it uses one that fits them all. The layout is named after its repos,
for example "SideBar, Docs, Prose". Up to eight are kept, newest first, and saving one with the same name replaces it.

A layout's button reuses the running CLIs of the same person and repo, open windows first, and starts any that are missing
the way **+ Add** would. It waits up to 20 seconds for those to appear, then arranges them all in the saved order. **×**
forgets a layout. Layouts live in the renderer's localStorage (`orch.layouts`).

## Settings

Kept in `%LOCALAPPDATA%\MindAttic\SideBar\slide.json`. A change is picked up within a second, with no restart.

```json
{
  "cover": false,
  "hotkey": "Control+Alt+Space"
}
```

The easiest way to change them is **Slide-in settings** at the sidebar's foot. **Change** then press the keys you want
(Ctrl, Alt or Win with a key, or an F-key on its own), **Off** to turn the hotkey off, and the **Dim the desktop** checkbox.
The tray has the cover checkbox too, and the file can still be edited by hand.

| Setting | Default | What it does | Where to change it |
|---|---|---|---|
| `cover` | `false` | A translucent, click-blocking cover over the desktop while the sidebar is in | Slide-in settings, or Tray › **Dim the desktop behind the sidebar** |
| `nextHotkey` | `Control+Alt+N` | The global hotkey that brings forward the next CLI waiting on you. `""` turns it off | Slide-in settings › **Next waiting** |
| `hotkey` | `Control+Alt+Space` | The global hotkey that slides the sidebar in or away, as an [Electron accelerator](https://www.electronjs.org/docs/latest/api/accelerator). `""` turns it off | Slide-in settings › **Change** / **Off**, or Tray › **Slide-in hotkey: … (edit…)** opens the file |
| `slideMs` | `0` | How long the slide and the cover's fade take, in ms; 0 is instant | Settings cog › **Slide & fade in** |

Moving the slider also writes `"slideMsChosen": true` (M.ORCH-T5221). Older builds wrote their defaults (`slideMs: 150`,
`fadeMs: 120`) into the file, so without that marker a saved `slideMs` of 150 reads as unset (today's 0); `fadeMs` is ignored
and dropped at the next write.

If another app already holds a hotkey (or it isn't a key combination), SideBar keeps running without it and tells you
(M.ORCH-T5220): a Windows notification once per change, and a banner at the top of the sidebar for as long as it lasts,
such as "Ctrl+Alt+Space is taken by another app, so the slide-in hotkey isn't working. Resting the pointer on a screen's
left edge still slides the sidebar in." **Change** opens Slide-in settings capturing that hotkey. **Use …** saves the first
free key of ``Control+Alt+` ``, `Control+Alt+H`, `Control+Alt+J`, `Control+Shift+Space`, `Control+Alt+S` (Main tries each
with a register and unregister); SideBar never rebinds your choice on its own. A change to taken keys keeps the old keys
bound, and the banner says so. The banner goes once the keys slide.json names bind. The UI tests read the hotkeys from
slide.json when `SIDEBAR_UI_HOTKEY` / `SIDEBAR_UI_NEXT_HOTKEY` are unset (`tests/ui/sidebar.py`).

**List CLIs waiting on you first** (after any pinned ones), **Dense rows** (fit more CLIs), **Group CLIs by repo**, **Warm
after** (5, 10, 15 or 30 minutes), **Stuck after** (off, 10, 15, 30 or 60 minutes) and **Reset sidebar preferences** are in
Slide-in settings too. Pins, snoozes and colours of a CLI gone for an hour, while every machine is online, are dropped on their
own. The waiting counts (person cards, this PC's row, the tray) leave out snoozed CLIs.
They, the pins and the snoozes are this window's own, in localStorage (`orch.waitingFirst`, `orch.dense`, `orch.pinned`,
`orch.snoozed`, `orch.groupBy`, `orch.cliColours`, `orch.warmMinutes`, `orch.stuckMinutes`), not in `slide.json`.

## Shuttered for now

These are packed away, not deleted. Each comes back with one switch:

| What | Bring it back with |
|---|---|
| The full SideBar window (tabs, title bar, status bar, Tickets, Flow) | Start SideBar with `MINDATTIC_SIDEBAR_FULL_WINDOW=1` |
| The phone (compact) layout | localStorage `orch.phoneLayout` = `on` |
| The WPF fallback viewers ("lifeboats") | The daemon's `ShowFallbackViewers` (off) |

## How it's built

| Part | Where |
|---|---|
| Slide, cover, hotkey, Escape, put-away on blur | `src/MindAttic.SideBar.Electron/src/main/slide.ts`; Escape asks the page `escapeTakenScript()` (`shared/slide.ts`) before sliding away |
| A hotkey that won't bind | `main/slide.ts` (`noteHotkey`: the probe, the notification, the page global); `shared/hotkeyTrouble.ts` (text, fallbacks, page script, tested in `test/hotkeyTrouble.test.ts`); `HotkeyBanner.tsx`; `SlideSettingsPanel.tsx` takes the banner's Change |
| `slide.json` read, write and watch | `src/main/slideSettings.ts` (tested in `test/slideSettings.test.ts`) |
| Geometry (`edgeDisplay`, `slideBounds`) and the settings' shape | `src/shared/slide.ts` (tested in `test/slide.test.ts`) |
| Slide-in settings | `SlideSettingsPanel.tsx`; keys to hotkey `acceleratorOf` in `shared/slide.ts` (tested); Main's `orchestrator:slide-settings-get`/`-set` in `main/index.ts`, through the preload (tested in `test/native.test.ts`) |
| Tray items | `src/shared/tray.ts`, `src/main/tray.ts` |
| Tree only (`html.orch-slide`) | `src/renderer/theme/orchestrator.css` |
| Tree rows, Resources, × | `src/renderer/sidebar/sidebarNodes.ts` (tested in `test/sidebarNodes.test.ts`), `SidebarTree.tsx`, `rows/LeafRow.tsx` |
| Find | `src/renderer/sidebar/CliFinder.tsx`, `finder.ts` (matching and keys, `finderKeyAction`, tested in `test/finder.test.ts`); Main fires `orch-slide-in` on each reveal |
| Notifications | `src/renderer/sidebar/WaitingNotifier.tsx`, `newlyWaiting` and `waitingNotices` in `finder.ts` (tested); the `notifications` permission in `main/index.ts` |
| Arrange strip | `src/renderer/sidebar/ArrangeStrip.tsx` (the square `ArrangeButton`, with **Waiting**), `arrangeGrid.css`, `arrange.ts` (keys, label and order; the shapes are `gridShapes` in `src/shared/arrangePicker.ts`; tested in `test/arrange.test.ts`) |
| Arrange picker's layer | `src/main/arrangePicker.ts`: a frameless, transparent, always-on-top window owned by the sidebar, at the square, sized with the grid and held to the work area. During a drag the sidebar keeps the pointer, so Main reads it and hands it to the picker. `src/renderer/sidebar/ArrangePicker.tsx` is the page, loaded on the `#/arrange-picker` route (`main.tsx`). Sizes, cap, clamp and channels are in `src/shared/arrangePicker.ts` (tested in `test/arrange.test.ts`). The open square is an escape taker (`shared/slide.ts`), and the sidebar's blur rule ignores a window it owns |
| Tray waiting count | `NextWaiting.tsx` reports `waitingCountOf` over `trayWaiting` (`TRAY_WAITING_CHANNEL`); `main/tray.ts` changes the tooltip in place (`trayToolTip`, tested in `test/tray.test.ts`) |
| Saved layouts | `SavedLayouts` in `ArrangeStrip.tsx`, `layouts.ts` (tested in `test/layouts.test.ts`) |
| Hover preview | `CliPreview.tsx`, `hoverPreview.ts` (tested), `cmd.cli.peek` in `CliWindows.cs` (`PeekLines`, tested in `CliPeekTests`), reading through `WallModel.ReadHostAsync`, a one-shot that never joins the CLI's viewers |
| Waits, next waiting, pins, snooze, waiting first, dense rows | `waitClock.ts` (tested in `test/waitClock.test.ts`), `NextWaiting.tsx`, `cliPrefs.ts` (tested in `test/cliPrefs.test.ts`), the ordering in `sidebarNodes.ts` (tested); Main's second hotkey fires `orch-next-waiting` (`main/slide.ts`) |
| Yes, No and Reply | `AnswerButtons` and `useReply` in `rows/LeafRow.tsx`; `cmd.cli.answer` and `cmd.cli.reply` in `CliWindows.Input.cs`, which type through `CliAnswer` and refuse a CLI that no longer asks the question shown (answer) or left the state the reply was written for (tested in `CliInputTests` and `CliAnswerTests`) |
| Ticket chip, what it's doing, Recent | `TicketChip` in `rows/LeafRow.tsx`, `CliPreview.tsx`, `DoneFeed.tsx`; `cliActivity.ts` (tested in `test/cliActivity.test.ts`), from the `notifications` and `activity` slices |
| Stuck warning | `StuckWatcher.tsx` reads each busy CLI's screen once a minute (`cmd.cli.peek`); `stuckWatch.ts` (tested in `test/stuckWatch.test.ts`); Restart is `cmd.tab.restart` |
| Hand off | `handOffTargets` in `tabs/drops.ts` (tested in `test/drops.test.ts`), through the same `cmd.tab.move` a drag uses |
| Group by repo | `repoGroupNodes`, `repoGroupKeys` in `sidebarNodes.ts` (tested); `SidebarTree.tsx` keeps the groups open unless closed |
| Message its CLIs | `useMessageClis` in `LoginMenu.tsx`, through the prompt queue (`cmd.prompts.queue`) |
| Focus mode | `focusMode.ts` (renderer), `cmd.cli.solo` in `CliWindows.cs` (`Solo`, tested in `CliSoloCommandTests`) |
| Focus, + Add's window, Arrange in UiHost | `src/MindAttic.SideBar.Core/Ui/Dashboard/CliWindows.cs` (`cmd.cli.focus`, `cmd.cli.tile`; grid maths tested in `CliWindowsGridTests`), `CliWindows.Layout.cs` (the free area beside pinned windows and the slot a CLI brought forward takes, tested in `CliWindowsPinTests`; the renderer sends its pins with `withPins` in `cliPrefs.ts`, on every `cmd.cli.focus` and `cmd.cli.tile`), `NewCli.cs` (`OpenWindow`) |
| Settings cog | `src/renderer/sidebar/SettingsCog.tsx` (the cog, the panel, the Slide-in sliders through the native bridge's `slideSettings`/`setSlideSettings`), `settingsList.ts` (grouping, search and the value check, tested in `test/settingsList.test.ts`), `theme/settingsCog.css`; `cmd.settings.list` is `SettingChange.List` in `Core/Ui/Dashboard/WorkCommands.cs` (tested in `DashboardWorkCommandsTests`), saved through `cmd.settings.set` |
| Stop | `cmd.tab.close`, which the daemon carries out (`engine.cli.stop`); `orchestrator attach` exits 0 once the session is gone, so Windows Terminal closes the tab (`SessionGoneAsync`; it and the engine defaults, lifeboats off and new CLIs headless unless + Add asks, are tested in `SlideSwitcherDefaultsTests`) |

What the slide-in does is logged, one line per event, to `%LOCALAPPDATA%\MindAttic\SideBar\slide.log`.

Tickets: M.ORCH-T5117 (slide-in), M.ORCH-T5121 (Find and the glow), M.ORCH-T5123 (notifications), M.ORCH-T5124 (saved layouts), M.ORCH-T5125 (focus mode), M.ORCH-T5127 (hover preview), M.ORCH-T5128 (Slide-in settings), M.ORCH-T5129 (round two: waits, next waiting, pins, snooze, waiting first, dense rows), M.ORCH-T5118 (Arrange), M.ORCH-T5132 (table-size picker), M.ORCH-T5216 (the picker on its own layer), M.ORCH-T5119 (cover switch), M.ORCH-T5120 (hotkey), M.ORCH-T5115
(tiling), M.ORCH-T5116 (× and lifeboats), M.ORCH-T5111 (click to front).

The tests are written to be run with `/test`; none runs on its own.
