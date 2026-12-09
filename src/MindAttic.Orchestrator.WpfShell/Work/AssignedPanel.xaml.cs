using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shared;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Work;

/// <summary>
/// panel/assigned (M.ORCH-T4496), as Electron's work\AssignedPanel.tsx over the assigned slice: each person who can take work
/// with their room, a login picker when the slice has more than one login, then that login's Assigned, Unassigned, Active,
/// Pending, Closed and Won't do lists as tabs, each ticket's id a link to tickets/{id}.
/// </summary>
public partial class AssignedPanel : UserControl, IDisposable
{
    /// <summary>A login's work lists as Electron's work.ts workLists names them, in its order.</summary>
    private static readonly (string Label, Func<LoginAssigned, IReadOnlyList<WorkTicket>> Of)[] WorkLists =
    [
        ("Assigned", work => work.Assigned),
        ("Unassigned", work => work.Unassigned),
        ("Active", work => work.Active),
        ("Pending", work => work.Pending),
        ("Closed", work => work.Closed),
        ("Won't do", work => work.WontDo),
    ];

    private readonly SliceViewModel<AssignedSlice> _assigned;
    private readonly List<(MaTabItem Tab, StackPanel Rows)> _tabs = [];
    private string? _wanted;
    private bool _filling;

    public AssignedPanel()
    {
        InitializeComponent();
        foreach (var (label, _) in WorkLists)
        {
            var rows = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var tab = new MaTabItem { Header = label, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows } };
            Lists.Items.Add(tab);
            _tabs.Add((tab, rows));
        }
        Lists.SelectedIndex = 0;
        _assigned = new SliceViewModel<AssignedSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Assigned, Dispatcher);
        _assigned.PropertyChanged += (_, _) => Show();
    }

    /// <summary>The login's work in the slice (any case); null when the slice has none for it.</summary>
    public static LoginAssigned? WorkOf(AssignedSlice? slice, string? login) =>
        login is null ? null : slice?.Logins.FirstOrDefault(entry => string.Equals(entry.Login, login, StringComparison.OrdinalIgnoreCase));

    /// <summary>The login the panel shows: <paramref name="wanted"/> while the slice has it, else the first.</summary>
    public static string? ShownLogin(AssignedSlice? slice, string? wanted) => WorkOf(slice, wanted)?.Login ?? slice?.Logins.FirstOrDefault()?.Login;

    /// <summary>"+2 · feature · Summary": the priority only when it isn't empty, as work.ts's ticketLine.</summary>
    public static string TicketLine(WorkTicket ticket) =>
        string.Join(" · ", new[] { ticket.Priority, ticket.Type, string.IsNullOrEmpty(ticket.Name) ? ticket.Summary : ticket.Name }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>Who works it, what it waits on, its status, as work.ts's ticketNote.</summary>
    public static string TicketNote(WorkTicket ticket) =>
        string.Join(" · ", new[] { ticket.Assignee, ticket.Waiting, ticket.Status }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>A person's room as a badge kind: room to work is good, out of room warns, not signed in is plain.</summary>
    public static string RoomKind(PersonRoom room) => room switch
    {
        PersonRoom.HasRoom => "good",
        PersonRoom.OutOfRoom => "warn",
        _ => "neutral",
    };

    public void Dispose() => _assigned.Dispose();

    private void OnLogin(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Login.Value is not { } login) return;
        _wanted = login;
        Show();
    }

    private void Show()
    {
        if (_assigned.Value is not { } slice) return;
        Connecting.Visibility = Visibility.Collapsed;
        View.Visibility = Visibility.Visible;

        People.Children.Clear();
        People.Visibility = slice.People.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var person in slice.People) People.Children.Add(Person(person));

        var shown = ShownLogin(slice, _wanted);
        Login.Visibility = slice.Logins.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _filling = true;
        try
        {
            Login.SetOptions(slice.Logins.Select(entry => (entry.Login, entry.Login, (string?)null)), shown);
        }
        finally
        {
            _filling = false;
        }

        var work = WorkOf(slice, shown);
        NoWork.Visibility = work is null ? Visibility.Visible : Visibility.Collapsed;
        Lists.Visibility = work is null ? Visibility.Collapsed : Visibility.Visible;
        if (work is null) return;
        for (var i = 0; i < WorkLists.Length; i++)
        {
            var tickets = WorkLists[i].Of(work);
            var (tab, rows) = _tabs[i];
            tab.Header = WorkRow.Label(WorkLists[i].Label, tickets.Count);
            rows.Children.Clear();
            if (tickets.Count == 0) rows.Children.Add(WorkRow.Empty("Nothing here."));
            foreach (var ticket in tickets) rows.Children.Add(Row(ticket));
        }
    }

    private static FrameworkElement Person(PersonEntry person)
    {
        var cells = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 4), ToolTip = person.OutOfRoom };
        cells.Children.Add(new TextBlock { Text = person.Name, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrEmpty(person.Trailing))
        {
            var trailing = WorkRow.Note(person.Trailing);
            trailing.Margin = new Thickness(8, 0, 0, 0);
            cells.Children.Add(trailing);
        }
        var room = WorkRow.Badge(person.RoomLabel, RoomKind(person.Room));
        room.Margin = new Thickness(8, 0, 0, 0);
        cells.Children.Add(room);
        AutomationProperties.SetName(cells, $"{person.Name}: {person.RoomLabel}");
        return cells;
    }

    private static FrameworkElement Row(WorkTicket ticket)
    {
        var row = WorkRow.Create(new TicketLink(ticket.Id), WorkRow.Repo(ticket.Repo), WorkRow.Line(TicketLine(ticket)), WorkRow.Note(TicketNote(ticket)));
        AutomationProperties.SetAutomationId(row, "WorkTicket");
        AutomationProperties.SetName(row, $"{ticket.Id} {ticket.Repo} {TicketLine(ticket)}");
        return row;
    }
}

/// <summary>Registers the Assigned work and Agents panels under their names in OrchestratorPanels.</summary>
public sealed class WorkModule : IShellModule
{
    public void Register(ShellRegistry registry)
    {
        registry.Panel("assigned", () => new AssignedPanel());
        registry.Panel("agents", () => new AgentsPanel());
    }
}
