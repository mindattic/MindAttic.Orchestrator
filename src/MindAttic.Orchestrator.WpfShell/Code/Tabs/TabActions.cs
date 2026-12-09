using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Shell.Commands;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Code.Tabs;

/// <summary>
/// What a CLI tab does besides opening (M.ORCH-T4473), as Electron's tabs\LoginTabs.tsx, app\keymap.tsx and
/// terminal\TerminalPage.tsx: close behind Close CLI? (cmd.tab.close), Rename tab (cmd.tab.rename), Change Color
/// (cmd.tab.setColour) and Restart session (cmd.tab.restart). Every call goes out on a pool thread; one refused or failed
/// says so in a warning. The shell has no own-window CLI, so the menu offers no Open in own window.
/// </summary>
public static class TabActions
{
    /// <summary>What a CLI tab's Change Color does (PaneColorMenu's tip).</summary>
    public const string ColourTip = "This CLI's own colour: its tab and its Task List rows";

    /// <summary>What Restart session does, as Electron's TerminalPage.tsx.</summary>
    public const string RestartTip = "Restart this CLI on the same login, resuming the same session at its next idle point";

    /// <summary>Change Color's swatches, as Core's LoginLook.Swatches names them.</summary>
    public static readonly IReadOnlyList<(string Name, string Hex)> Swatches =
    [
        ("Green", "#2E7D32"), ("Blue", "#1565C0"), ("Pink", "#AD1457"), ("Orange", "#EF6C00"), ("Purple", "#6A1B9A"), ("Teal", "#00838F"),
        ("Red", "#C62828"), ("Olive", "#558B2F"), ("Amber", "#F9A825"), ("Indigo", "#283593"), ("Brown", "#5D4037"), ("Slate", "#455A64"),
    ];

    /// <summary>A CLI's Change Color choices, as tabStrip.ts's tabColourChoices: each swatch, the one in force checked, then its login's colour again.</summary>
    public static IReadOnlyList<(string Label, string? Colour, bool Checked)> ColourChoices(string? current)
    {
        var now = current?.ToUpperInvariant();
        var picked = Swatches.Any(swatch => swatch.Hex == now);
        return
        [
            .. Swatches.Select(swatch => ($"{swatch.Name} ({swatch.Hex})", (string?)swatch.Hex, swatch.Hex == now)),
            ("Follow its login's colour", null, !picked),
        ];
    }

    /// <summary>The tab menu's items, as WPF's CLI tab menu: Rename..., Change Color and Restart session.</summary>
    public static IEnumerable<Control> MenuItems(FrameworkElement from, TabEntry tab)
    {
        var itemStyle = (Style)from.FindResource("MaDropdownMenuItem");
        var rename = new MenuItem { Header = "Rename...", InputGestureText = "F2", Style = itemStyle };
        rename.Click += (_, _) => Rename(from, tab);
        yield return rename;

        var colour = new MenuItem { Header = "Change Color", ToolTip = ColourTip, Style = itemStyle };
        foreach (var (label, hex, picked) in ColourChoices(tab.Color))
        {
            var choice = new MenuItem { Header = label, IsCheckable = true, IsChecked = picked, Style = itemStyle };
            choice.Click += (_, _) => Send(from, OrchestratorMethodNames.CmdTabSetColour, new CmdTabSetColourParams(tab.Id, hex), $"Couldn't change {tab.Title}'s colour.");
            colour.Items.Add(choice);
        }
        yield return colour;

        var restart = new MenuItem { Header = "Restart session", ToolTip = RestartTip, Style = itemStyle };
        restart.Click += (_, _) => Restart(from, tab);
        yield return restart;
    }

    /// <summary>The tab's close button: Close CLI? first.</summary>
    public static void AskClose(FrameworkElement from, TabEntry tab) =>
        OpenModal(from, "Close CLI?", "CloseCliModal", close => new CloseCliModal(tab, close));

    /// <summary>F2, a double click on the name or the menu's Rename...: the Rename tab modal.</summary>
    public static void Rename(FrameworkElement from, TabEntry tab) =>
        OpenModal(from, "Rename tab", "RenameTabModal", close => new RenameTabModal(tab, close));

    /// <summary>Restart session, behind Restart session? as Electron's TerminalPage.tsx.</summary>
    public static void Restart(FrameworkElement from, TabEntry tab)
    {
        var ok = MaMessageBox.Show(OwnerOf(from), $"Restart {tab.Title}? It ends at its next idle point and resumes the same session on the same login.",
            "Restart session?", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok == MessageBoxResult.OK)
            Send(from, OrchestratorMethodNames.CmdTabRestart, new CmdTabRestartParams(tab.Id), $"{tab.Title} couldn't be restarted; the log says why.");
    }

    /// <summary>Sends <paramref name="method"/> on a pool thread; when it is refused or fails, a warning says <paramref name="failed"/>.</summary>
    public static void Send(FrameworkElement from, string method, object parameters, string failed)
    {
        var app = (App)Application.Current;
        var client = app.Host.Client;
        _ = Task.Run(async () =>
        {
            bool done;
            try
            {
                done = await client.CallAsync<bool>(method, parameters).ConfigureAwait(false);
            }
            catch (Exception)
            {
                done = false;
            }
            if (done) return;
            await app.Dispatcher.InvokeAsync(() => MaMessageBox.Show(OwnerOf(from), failed, "CLI tab", MessageBoxButton.OK, MessageBoxImage.Warning));
        });
    }

    private static Window OwnerOf(FrameworkElement from) => Window.GetWindow(from) ?? Application.Current.MainWindow;

    /// <summary>Shows <paramref name="content"/> in the kit's MaModal over the whole window, dropped again once it closes.</summary>
    private static void OpenModal(FrameworkElement from, string title, string automationId, Func<Action, FrameworkElement> content)
    {
        if (OwnerOf(from).Content is not Grid root) return;
        var modal = new MaModal { Title = title, DialogWidth = 400 };
        AutomationProperties.SetAutomationId(modal, automationId);
        Grid.SetRowSpan(modal, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(modal, Math.Max(1, root.ColumnDefinitions.Count));
        modal.Content = content(modal.RequestClose);
        modal.Closed += (_, _) => root.Children.Remove(modal);
        root.Children.Add(modal);
        modal.IsOpen = true;
    }
}

/// <summary>Registers F2, Rename CLI tab..., on the CLI whose page shows.</summary>
public sealed class TabActionsModule : IShellModule
{
    private SliceViewModel<TabsSlice>? _tabs;

    public void Register(ShellRegistry registry) =>
        registry.Command(new ShellCommand("orchestrator.cli.rename", "Rename CLI tab...", () => RenameShown(registry), "F2", () => CliShown(registry)));

    /// <summary>Whether a CLI's page shows; the tabs slice is watched from the first time one does, so F2 finds its name.</summary>
    private bool CliShown(ShellRegistry registry)
    {
        var app = (App)Application.Current;
        if (app.Navigator.Shown is not OrchestratorRoute.Cli) return false;
        _tabs ??= new SliceViewModel<TabsSlice>(registry.Host.Client, OrchestratorStatePaths.Tabs, app.Dispatcher);
        return true;
    }

    private void RenameShown(ShellRegistry registry)
    {
        var app = (App)Application.Current;
        if (!CliShown(registry) || app.Navigator.Shown is not OrchestratorRoute.Cli cli) return;
        var tab = TabStrip.LoginOfTab(_tabs?.Value, cli.TabId)?.Tabs.FirstOrDefault(entry => entry.Id == cli.TabId);
        if (tab is not null && app.MainWindow is { } window) TabActions.Rename(window, tab);
    }
}
