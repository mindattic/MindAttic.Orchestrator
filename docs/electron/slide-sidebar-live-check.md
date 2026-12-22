# Slide-in sidebar: live check after deploy

Everything from v97 to v128 was built and type-checked but never run live. Work through this list once after the next
deploy, then run `/test`. Each line is one thing to see happen; a miss gets a fix ticket under M.ORCH-T5110.

## Getting in and out

- [ ] The hotkey (Ctrl+Alt+Space) slides the sidebar in and out; a click outside puts it away.
- [ ] Escape with nothing open puts it away.
- [ ] Escape in the Reply box, in Stop's confirm, in a right-click menu and while capturing a hotkey only closes that. The
      sidebar stays in.
- [ ] Slide-in settings: change the hotkey, and it works at once. Give the next-waiting hotkey the same keys (any case): a
      warning appears and the old keys keep working.
- [ ] A hotkey another app holds (Ctrl+Alt+Space on the owner's PC today): at start a Windows notification says so once,
      and a banner at the top of the sidebar says "Ctrl+Alt+Space is taken by another app, so the slide-in hotkey isn't
      working." and that the left edge still works. **Change** opens Slide-in settings capturing that hotkey; **Use
      Ctrl+Alt+`** (the first free fallback) binds it, and the banner goes away (M.ORCH-T5220).
- [ ] The cover toggle in the tray menu turns the dimmed backdrop on and off.

## Seeing who needs you

- [ ] A CLI asking a question shows **Yes**/**No**, a wait time ("asking 3m") that turns warm past the Warm after setting,
      and counts on its person's card, on this PC's row and in the tray tooltip.
- [ ] Ctrl+Alt+N brings the longest-waiting CLI forward, then the next. With none waiting it shows "Nothing is waiting on
      you".
- [ ] Two CLIs starting to wait together give one notification; another pair later gives a second one.
- [ ] Snooze › 15 minutes: no notification, no glow, not counted, skipped by Ctrl+Alt+N; **Wake** undoes it.
- [ ] A busy CLI with an unchanged screen past Stuck after shows **stuck?**; setting Stuck after to Off clears it.

## Acting on a CLI

- [ ] Hover a row: its last lines appear under a header (name, person, wait, ticket) and update every few seconds;
      moving away or sliding the sidebar out stops it.
- [ ] Yes/No and Reply… type into the right CLI; a reply with a pasted Escape or Ctrl+C arrives as plain text.
- [ ] Right-click menu: Bring forward, Focus alone, Hide/Show, Rename, Restart, Pause/Resume /allocate, Copy its last
      lines, Hand off to, Colour tag, Pin, Snooze, Stop. Stop shows a Reopen toast that brings it back.
- [ ] The row and person menus are OS menus at the pointer (Windows-styled, they can spill past the sidebar's edge), and
      Shift+F10 or the Menu key on a highlighted row opens the same menu at the row. The sidebar stays in while one is open.
- [ ] Hand off to lists people with their week used, least used first, and the CLI moves once idle.
- [ ] Delete on a highlighted tree row stops that CLI (with its confirm).
- [ ] Person menu › Message its CLIs… queues the text to each idle one.
- [ ] Person menu › Show only this person lists just their CLIs (by person and by repo); the strip's Show everyone undoes
      it, and it survives a restart.

## Finding and arranging

- [ ] Find (type in the sidebar) matches a title, person, ticket or what a CLI is doing; Ctrl+Y/Ctrl+N answer the
      highlighted one; Tab moves to the tree.
- [ ] The sidebar shows Arrange as one square, with no grid in the sidebar.
- [ ] With 6 unpinned CLIs, pressing the square and dragging 3 right and 2 down opens the picker over everything, past the
      sidebar's right edge. It only highlights 6x1, 3x2, 2x3 or 1x6 (5 CLIs: 3 cells over 2), grows with the pointer, shows
      "3 x 2 · 6 CLIs" under the cells, and lays all 6 CLIs out on release. Letting go far outside the cells arranges nothing.
- [ ] A press without a drag leaves the picker open. Hover and click lay out the same. Enter on the focused square opens it;
      arrows step between the shapes and Enter applies. It never grows past 12 x 6, or past the screen's edge.
- [ ] Escape, or a click on the sidebar, closes the picker and the sidebar stays in. A click on a CLI's window closes both.
      With the cover on, the picker shows above the cover.
- [ ] **Waiting** lays out only the CLIs waiting on you.
- [ ] With two CLIs pinned and their windows side by side on the left half, Arrange 3x1 leaves them untouched and lays three
      narrow windows over the right half.
- [ ] After an arrangement, bringing forward a CLI whose window is closed puts it in the last cell and minimises the window
      that was there; the pinned windows don't move.
- [ ] Group CLIs by repo, Dense rows and waiting first change the tree as described.

## Remembering

- [ ] **Recent** shows each row's repo; new rows are marked after it's closed and reopened ("Recent (6, 2 new)").
- [ ] Pins, colours and snoozes survive a SideBar restart; Reset sidebar preferences clears them and leaves the hotkeys.
- [ ] A remote machine going offline doesn't wipe the pins of its CLIs.

## Settings cog

- [ ] The cog sits in the sidebar's upper right beside Find and opens Settings; Escape closes it and leaves the sidebar in.
- [ ] Every section and setting shows with its value, default and help; Find a setting narrows them.
- [ ] A switch, a choice, a number and a text setting each save; a number out of range shows the engine's reason under it;
      Reset brings the default back.
- [ ] Slide & fade in reads Instant at 0 (the default: slide and overlay appear at once); a higher value slows both.
- [ ] Open in Vault app opens MindAttic.Vault.Desktop (or says it isn't installed).
