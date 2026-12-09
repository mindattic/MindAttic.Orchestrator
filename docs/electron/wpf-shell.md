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

## Kit gaps

Where the kit lacks a control the shell uses the stock WPF control with the kit's brushes and styles. New ones go under
`WpfShell\KitGaps\`; each has a row here, so the kit can take them over later.

| Gap | Where | What stands in |
| --- | --- | --- |
| Status bar item | `Shell\HostInfoModule.cs` | A stock `TextBlock` in the `MaMuted` brush |
| Status bar text (the connection state) | `MainWindow.xaml` (`ConnectionStatus`) | A stock `TextBlock` in the window's `MaText` foreground |
| Empty state (a title over a muted description, centred), Electron's `EmptyState` | `KitGaps\EmptyState.cs` | Two stock `TextBlock`s in the `MaHeading` and `MaMutedText` styles |
