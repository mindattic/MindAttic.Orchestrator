using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shared;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Work;

/// <summary>
/// panel/repos (M.ORCH-T4497), as Electron's work\RepoTiles.tsx over the repos slice: a search by name or headline, every
/// repo as the kit's MaAccentTile (its bar in its state's tone, its name, subtitle, tokens today, state and open tickets), a
/// pick selecting a tile and showing its headline (picked again, it is let go), then the queue in rank order, each row's id a
/// link to tickets/{id} with Start (cmd.queue.start) and Release (cmd.queue.release), their answer said over the rows.
/// </summary>
public partial class RepoTiles : UserControl, IDisposable
{
    private readonly OrchestratorClient _client;
    private readonly SliceViewModel<ReposSlice> _repos;
    private string? _chosen;
    private string? _busy;

    public RepoTiles()
    {
        InitializeComponent();
        _client = ((App)Application.Current).Host.Client;
        _repos = new SliceViewModel<ReposSlice>(_client, OrchestratorStatePaths.Repos, Dispatcher);
        _repos.PropertyChanged += (_, _) => Show();
    }

    /// <summary>A tile's tone brush by its state, as work.ts's repoTone: working good, waiting warns, dormant with tickets accent.</summary>
    public static string ToneBrush(RepoTileEntry tile) => tile.State switch
    {
        RepoState.Working => "MaGood",
        RepoState.Waiting => "MaWarn",
        _ => tile.OpenTickets > 0 ? "MaAccent" : "MaControlBorder",
    };

    /// <summary>"3 open": a tile's open tickets, empty at none.</summary>
    public static string OpenText(long count) => count > 0 ? $"{count:N0} open" : "";

    /// <summary>Repos whose name or headline holds <paramref name="search"/> (any case); every repo for a blank search.</summary>
    public static IReadOnlyList<RepoTileEntry> FilterRepos(IReadOnlyList<RepoTileEntry> repos, string search)
    {
        var term = search.Trim();
        return term.Length == 0
            ? repos
            : [.. repos.Where(repo => repo.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || repo.Headline.Contains(term, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>The queue in rank order, the scheduler's next first among equals.</summary>
    public static IEnumerable<QueueRowEntry> QueueInOrder(IReadOnlyList<QueueRowEntry> queue) =>
        queue.OrderBy(row => row.Rank).ThenByDescending(row => row.IsNext);

    public void Dispose() => _repos.Dispose();

    private void OnSearch(object sender, TextChangedEventArgs e) => Show();

    private void Show()
    {
        if (_repos.Value is not { } slice) return;
        Connecting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;

        var tiles = FilterRepos(slice.Repos, Search.Text);
        NoTiles.Text = slice.Repos.Count == 0 ? "No repos yet." : "No repo matches.";
        NoTiles.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tiles.Items.Clear();
        foreach (var tile in tiles) Tiles.Items.Add(Tile(tile));

        var detail = slice.Repos.FirstOrDefault(repo => repo.Name == _chosen);
        Headline.Text = detail?.Headline ?? "";
        Headline.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;

        Queue.Children.Clear();
        if (slice.Queue.Count == 0) Queue.Children.Add(WorkRow.Empty("The queue is empty."));
        foreach (var row in QueueInOrder(slice.Queue)) Queue.Children.Add(QueueRow(row));
    }

    private MaAccentTile Tile(RepoTileEntry tile)
    {
        var head = new DockPanel();
        var tokens = WorkRow.Note(tile.TokensText);
        DockPanel.SetDock(tokens, Dock.Right);
        head.Children.Add(tokens);
        head.Children.Add(new TextBlock { Text = tile.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

        var subtitle = new TextBlock { Text = tile.Subtitle, TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.SetResourceReference(StyleProperty, "MaTileSubtitle");

        var state = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        state.Children.Add(new TextBlock { Text = tile.StateLabel, Margin = new Thickness(0, 0, 8, 0) });
        state.Children.Add(WorkRow.Note(OpenText(tile.OpenTickets)));

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(subtitle);
        body.Children.Add(state);

        var selected = tile.Name == _chosen;
        var button = new MaAccentTile
        {
            Content = body,
            Height = double.NaN,
            MinHeight = 64,
            Margin = new Thickness(0),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = tile.Path,
        };
        button.SetResourceReference(MaAccentTile.AccentProperty, ToneBrush(tile));
        MaTile.SetIsSelected(button, selected);
        AutomationProperties.SetName(button, $"{tile.Name}: {tile.StateLabel}{(tile.OpenTickets > 0 ? $", {OpenText(tile.OpenTickets)}" : "")}");
        AutomationProperties.SetAutomationId(button, "RepoTile");
        button.Click += (_, _) =>
        {
            _chosen = selected ? null : tile.Name;
            Show();
        };
        return button;
    }

    private FrameworkElement QueueRow(QueueRowEntry row)
    {
        var rank = WorkRow.Note(row.Rank.ToString("N0"));
        rank.MinWidth = 24;
        rank.TextAlignment = TextAlignment.Right;
        var busy = _busy == row.Id;
        var cells = WorkRow.Create(
            rank,
            new TicketLink(row.Id),
            WorkRow.Repo(row.Repo),
            row.IsNext ? WorkRow.Badge("Next", "info") : null,
            WorkRow.Line(row.Reason),
            WorkRow.Note(row.Status),
            Act("Start", "Open a CLI on it in its repo's own checkout on main", !row.IsAssigned && !busy, () => Send(row.Id, start: true)),
            Act("Release", "Hand its claim back to the queue", row.IsAssigned && !busy, () => Send(row.Id, start: false)));
        if (row.IsAssigned) cells.Opacity = 0.55;
        if (row.Reason.Length > 0) cells.ToolTip = row.Reason;
        AutomationProperties.SetAutomationId(cells, "QueueRow");
        return cells;
    }

    private static MaButton Act(string text, string tip, bool enabled, Action click)
    {
        var button = new MaButton { Content = text, ToolTip = tip, IsEnabled = enabled, Padding = new Thickness(10, 3, 10, 3) };
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Sends Start or Release off the UI thread and says its answer, or why it failed, over the rows.</summary>
    private async void Send(string id, bool start)
    {
        _busy = id;
        Say(start ? $"Starting {id}…" : "");
        Show();
        string said;
        try
        {
            var result = start
                ? await _client.CallAsync<QueueActResult>(OrchestratorMethodNames.CmdQueueStart, new CmdQueueStartParams(id)).ConfigureAwait(true)
                : await _client.CallAsync<QueueActResult>(OrchestratorMethodNames.CmdQueueRelease, new CmdQueueReleaseParams(id)).ConfigureAwait(true);
            said = result?.Message ?? "";
        }
        catch (Exception error)
        {
            said = error.Message;
        }
        _busy = null;
        Say(said);
        Show();
    }

    private void Say(string text)
    {
        Message.Text = text;
        Message.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>Registers the Repos panel under its name in OrchestratorPanels.</summary>
public sealed class ReposModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("repos", () => new RepoTiles());
}
