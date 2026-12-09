# The WPF shell

`src\MindAttic.Orchestrator.WpfShell` is the fourth frontend beside Electron, Tauri and MAUI (epic M.ORCH-T4333, AGENTS.md):
a thin native WPF window that finds or starts UiHost, shows contract state slices, sends `cmd.*` commands and takes its
controls from the WPF kit, NuGet `MindAttic.Components.Wpf`. It references only `MindAttic.Orchestrator.Client`. The
Electron renderer is its reference for what each page shows.

## Routes

`Shell\Navigator.cs` holds the window's current `OrchestratorRoute` (no route is Home), its back and forward history and
the page a modal panel was opened over. `Shell\PageHost.cs` shows the page a module registered for that route's kind
(`ShellRegistry.Page`), `Code\HomePage.xaml` for Home, and the route's path where no module has a page yet. The Code area's
page stays alive while the Tickets or Flow area shows. `Shell\AreaTabs.xaml` is the Code, Tickets and Flow strip (Ctrl+1, 2,
3). The exe opens on a route or `orchestrator://` link given as its first argument.

`Shell\PanelPage.xaml` is the page of `code/panel/{name}`: the panel a module registered under that name
(`ShellRegistry.Panel`), the panel's title from `OrchestratorPanels` until a module has it, and "No such panel" for a name
no panel has. The modal panels (inbox, notifications, plans, users, people, orgs) do not replace the page:
`Shell\ModalPanelHost.cs`, last in the window's root grid, shows the same `PanelPage` in the kit's `MaModal` over the page
that was shown, and Esc, the close button or the backdrop goes back to it through `Navigator.ClosePanel`.

## Status bar and connection

`Shell\StatusBar.xaml` lays out the status items the modules registered (`ShellRegistry.StatusItem` with a `StatusSide`
and an order, as `align` and `order` in Electron's `app\statusItems.ts`): the start side's items, the connected members
(`hostStats`, "Connected: a, b", absent when nobody is), the connection text, then the end side's items, host.info at
order 30. `StatusBar.Announce` puts a line in a polite live region for screen readers; losing the connection and getting
it back are announced. `Shell\ConnectionBanner.xaml` is the strip over the top of the page while the connection is
Reconnecting or Down, gone when it returns. `HostConnection` gives no attempt count, retry time or retry, so unlike
Electron's banner it has no countdown and no Retry button.

## Theme and font

`Settings\PreferencesSync.cs` follows the `preferences` slice as Electron's `app\PreferencesSync.tsx` does: its Theme
(Light or Dark) goes through the kit's `MaTheme.Set`, and its Font (Segoe UI or Outfit, bundled under `Fonts\`) is the
Application resource `OrchestratorFontFamily`, which every window, context menu and tooltip takes its FontFamily from. A
theme switched or font picked in the shell goes to Core as `cmd.settings.set` Theme or Font unless the settings already
hold it; following the slice sends nothing back. The kit has no System theme, so unlike Electron the shell always takes
the setting. `Settings\VariantsPage.xaml` is `code/variants`, Electron's Variants page: the tab-status badges, the task-state
colours and the mesh node colours (`Settings\Variants.cs`).

## Kit gaps

Where the kit lacks a control the shell uses the stock WPF control with the kit's brushes and styles. New ones go under
`WpfShell\KitGaps\`; each has a row here, so the kit can take them over later.

| Gap | Where | What stands in |
| --- | --- | --- |
| Status bar item | `Shell\HostInfoModule.cs` | A stock `TextBlock` in the `MaMuted` brush |
| Status bar text (the connection state) | `Shell\StatusBar.xaml` (`ConnectionStatus`) | A stock `TextBlock` in the window's `MaText` foreground |
| Status bar with a start and an end side (the kit has only the `MaStatusBar` border style) | `Shell\StatusBar.xaml` | A `Grid` of two stock `StackPanel`s in a `MaStatusBar` border |
| Live region (a line announced to screen readers) | `Shell\StatusBar.xaml` (`LiveRegion`) | An unseen stock `TextBlock` with `AutomationProperties.LiveSetting` |
| Connection banner, Electron's `ConnectionBanner` | `Shell\ConnectionBanner.xaml` | A stock `Border` in `MaSurface` with a `MaWarn` or `MaBad` edge, the kit's `MaSpinner` beside a stock `TextBlock` |
| Empty state (a title over a muted description, centred), Electron's `EmptyState` | `KitGaps\EmptyState.cs` | Two stock `TextBlock`s in the `MaHeading` and `MaMutedText` styles |
| Splitter (a dragged edge), Electron's `Splitter` | `KitGaps\EdgeSplitter.cs`, `Code\Sidebar\CodeSidebar.xaml` | A stock `Thumb` drawn as a 1px rule in the `MaChromeBorder` brush on a 5px grip |
| Tree row content (`MaTreeItem` draws only its node's name) | `Code\Sidebar\SidebarTree.xaml` | The kit's `MaTreeItem` template again, with an `MaStatusLight`, a muted note and the login spine's connector (tee, or the "L" for a login's last child) beside the name; the `MaTree` template again with no sideways scrolling, so a long name is cut in the sidebar's width |
| Menu bar (the kit has dropdown rows, `MaDropdownMenuItem`, and no bar) | `Shell\MenuBar.xaml` | A stock `Menu`; its top-level items take a template in the `MaText`, `MaHover`, `MaChrome` and `MaChromeBorder` brushes, its rows `MaDropdownMenuItem` and `MaSeparator` |
| Ticket tree row, Electron's `TicketRow` (`MaTreeItem` draws only its node's name) | `Tickets\TicketsArea.xaml`, `Tickets\TicketRow.xaml` | The kit's `MaTreeItem` template again holding a `TicketRow`, with an arrow on every group, loaded or not: the level's letter in a stock `Border` in `MaBad`, `MaWarn`, `MaAccent` or `MaGood`, the id in `MaMutedText`, the status and state in `MaBadge`, progress in a stock `ProgressBar` in the `MaProgressBar` style; the `MaTree` template again with no sideways scrolling |
| Working badge (a badge that opens something), Electron's `WorkingBadge`; the routed ticket's mark (the kit's tree never selects a group) | `Tickets\WorkingBadge.xaml`, `Tickets\TicketsArea.xaml` | A stock `Button` templated as a badge edged in the login's colour (`MaMuted` with none), a stock `Ellipse` dot, the title in `MaText` and the node in `MaMuted`; the routed row's border in `MaAccent` over `MaHover` |
| Select and Combo (a drop-down pick; `MaPicker` is the person picker), Electron's `Select`, `Combo` | `KitGaps\KitCombo.cs` | A stock `ComboBox` in the `MaText`, `MaSurface` and `MaFieldBorder` brushes, editable for Combo |
| Radio group and form rows, Electron's `RadioGroup`, `FormRow` | `Dialogs\NewCliDialog.xaml` | Stock `RadioButton`s in the `MaText` brush; a stock `Grid` of label and control rows with `MaMutedText` hints |
| Colour swatch and tab-status badge kinds (Electron's `orch-variants__swatch` and registered Badge variants) | `Settings\VariantsPage.xaml.cs` | A stock 14px `Border` filled with the kit brush or the node's colour; an `MaBadge` in the status's brush holding an `MaSpinner` (Glyph for busy, Infinity for goal), "?", "zzz" or the lock glyph |
| A tab's close button (`MaTabItem` has none), Electron's `TabStrip` `closable` | `Code\Tabs\LoginTabs.xaml.cs` | A stock `Button` in the `MaToolButton` style holding "✕", as the tab's `TrailingContent` after its queue count |
