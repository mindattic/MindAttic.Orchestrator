# SideBar UI and regression tests (real input)

These tests drive the **deployed** SideBar Electron app (`MindAttic.SideBar.Electron.exe`, sidebar window
`MindAttic SideBar v<N> (Electron)`) with genuine mouse and keyboard input, through
[Auto.WindowsNav](https://github.com/mindattic/Auto.WindowsNav): Win32 SendInput at physical screen coordinates, elements
found over UI Automation by the renderer's aria-labels, window state read through Win32 (`GetForegroundWindow`, window
rects). Nothing is synthetic: the global hotkey, the left-edge dwell, the native right-click menus and focus changes all
happen as they do for a person.

**They take over the mouse and keyboard.** Run them only when nobody is using the machine. To stop a run, slam the mouse
into any screen corner or hold **Pause**.

## Setup (once)

```powershell
pip install pytest
pip install -e D:\Projects\MindAttic\Auto.WindowsNav
```

SideBar's renderer must expose its accessibility tree over UIA. Electron does that only once accessibility is on: SideBar's main
process has to call `app.setAccessibilitySupportEnabled(true)` (or SideBar is started with `--force-renderer-accessibility`).
Without it the session fixture fails at once with that message.

## Running

```powershell
cd D:\Projects\MindAttic\MindAttic.SideBar
python -m pytest tests/ui -v                        # the safe set: nothing is moved, stopped or answered
python -m pytest tests/ui -v --run-disruptive       # also arranges, hides, focuses alone (windows restored after)
$env:SIDEBAR_UI_THROWAWAY_CLI = "<row title of a CLI you started for this run>"
python -m pytest tests/ui -v --run-destructive      # also answers, replies to and finally stops that throwaway CLI
$env:SIDEBAR_UI_THROWAWAY_REPO = "<roster name of a repo nobody works in, e.g. MindAttic.Scratch>"
python -m pytest tests/ui/test_open_cli.py -v --run-destructive  # opens a CLI for it with + Add, then stops it
```

`SIDEBAR_UI_THROWAWAY_REPO` must not have a CLI running when the run starts (the test skips if it does, so the new one can be
told apart). Each destructive test skips with a message when its variable is unset.

`--run-slow` is reserved for tests that wait minutes (none yet). Failures save a full-desktop screenshot to `tests/ui/shots/`.

Settings (environment): `SIDEBAR_UI_HOTKEY` (default `ctrl+alt+space`), `SIDEBAR_UI_NEXT_HOTKEY` (`ctrl+alt+n`),
`SIDEBAR_UI_PROCESS`, `SIDEBAR_UI_SIDEBAR_TITLE` (regex), `SIDEBAR_UI_SLIDE_TIMEOUT` (s), `SIDEBAR_UI_DWELL_S` (0.5),
`SIDEBAR_UI_SHOTS`, `SIDEBAR_UI_OPEN_TIMEOUT` (s, 60: a new CLI's row and window), `SIDEBAR_UI_STOP_TIMEOUT` (s, 20); Auto.WindowsNav's `AUTOWINNAV_STEP_DELAY`, `AUTOWINNAV_CLICK_HOLD`, `AUTOWINNAV_KEY_DELAY`.

## Rules every test keeps

- It starts and ends with the sidebar away, every menu closed and no key or button held (the `sidebar` fixture).
- It puts back what it changes: pins, snoozes, colours, checkboxes, selects, hotkeys, saved layouts it added, the
  clipboard, and (disruptive tests) every terminal window's place, size and minimised state.
- It never stops, answers or replies to a CLI it didn't start: Stop is only ever confirmed then **Cancel**led, except
  on `SIDEBAR_UI_THROWAWAY_CLI` under `--run-destructive`. The throwaway is stopped by the last destructive test in
  `test_rows.py`. The one CLI a test opens itself (`SIDEBAR_UI_THROWAWAY_REPO`, `test_open_cli.py`) is told apart from the
  rest by comparing rows and terminal windows with the before-state, and only it is stopped.
- A test that needs something the machine doesn't have (two CLIs, a waiting CLI, a chat row) skips and says why.

## What is covered

| File | Covers |
|---|---|
| `test_slide.py` | hotkey in/out and repeated toggling, left-edge dwell (and a brief touch not counting), Escape, click outside, click inside keeps it, wheel, foreground, Find takes the keyboard |
| `test_escape_layers.py` | Escape in the row menu, a submenu, Stop's confirm, Reply, Rename, hotkey capture and the settings cog closes only that |
| `test_cover.py` | cover full-screen from its first frame, fades in, lifts after, click on it reaches nothing beneath, Escape, off means none |
| `test_rows.py` | one click brings the CLI's window forward with keyboard focus, again on an already-selected row, two rows two windows, × on every row (chats too), × and Delete open Stop's confirm and Cancel keeps it, tree arrows/Enter, window marks, hover preview, Stop + Reopen (throwaway) |
| `test_context_menu.py` | menu at the pointer (within 40 px), its items, closes on click elsewhere, Bring forward, Hide/Show, Focus alone, Pin/Unpin ordering, two pins, every Snooze length + Wake, every colour + None, Copy its last lines, Reply/Rename/Stop cancelled, Hand off order, /allocate item, person menu, Show only this person / Show everyone, Message its CLIs |
| `test_find_and_answers.py` | typing narrows, no match, every `is:` filter, misspelt `is:`, `@person`, arrows, Enter, click, Tab into the tree, 1-9, Shift+Enter, Yes/No pairing; Yes/No buttons, Ctrl+Y/N and Reply on the throwaway |
| `test_arrange.py` | only shapes that fit the unpinned CLIs, label sum equals the CLIs placed, arrows step between shapes, cap at 12x6, Waiting disabled; drag 3x2 and click 2x1 lay windows out in the exact grid of the work area, arrows + Enter, Waiting, a pinned window stays put; saved layouts save/forget/reopen |
| `test_slide_settings.py` | every control present, capture + Escape, capture ignores a plain letter, a new hotkey works at once (restored), duplicate refusal both ways with the old keys still working, cover toggle, dense rows shrink the row pitch, group by repo, waiting first, every Warm/Stuck choice, Reset (destructive) |
| `test_cog_tray_recent.py` | cog upper right beside Find, Close settings, Find a setting narrows, sliders in ms, Reset per setting, tray tooltip text, Recent header count and row click, the next-waiting hotkey, panel collapse/expand |
| `test_a11y.py` | WCAG 2.2 AA (docs/research/WCAG_2_2_AA_SIDEBAR.md): Tab from Find reaches every control and each shows focus, text fields by their border colour with no ring outside, 24 px targets and the picker's 24 px pitch, every control named, button height equals the Find box's, Shift+F10 and the Menu key open a row's menu |
| `test_open_cli.py` | + Add under the first person opens Open Project with the Filter focused, Escape closes it and nothing starts; typing narrows from the first character, ticking the throwaway repo and Add gives a new row under that person and a new terminal window, its row brings that window forward, × then Stop ends only it (throwaway repo) |
| `test_drag_threshold.py` | a click with a 2 px wobble is a click (row and panel handle), a real panel drag reorders and is put back, a row drag onto nothing changes nothing |

## Located by coordinates, not names

The renderer gives most controls an accessible name. These have none and are found relative to a named neighbour:

- **A CLI row itself**: clicked at the row's text, in the band of its × (`Stop <title>`), a quarter of the way across.
- **A person card**: just above the first CLI row before that person's **+ Add**.
- **Colour swatches and hand-off people** are native menu items, found by their text.
