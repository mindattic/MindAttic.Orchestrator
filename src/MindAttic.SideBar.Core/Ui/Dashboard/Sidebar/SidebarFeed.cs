using System.Collections.Concurrent;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// The sidebar built in Core (M.ORCH-T4021), so UiHost publishes it with no WPF: this machine's section from the shown org's logins
/// (their cards from <see cref="DashboardModel.Logins"/>, in its order, and their CLI tabs from <see cref="DashboardModel.Tabs"/>),
/// rebuilt whenever either changes; UiHost runs one over its model. This machine is keyed by its mesh machine, else its own name.
/// Every other mesh machine's section (M.ORCH-T4030) comes from each <see cref="DashboardModel.MeshFeed"/> read, with this
/// machine's node colour, the shared expansion and the remote start and stop answers, and stands as its mesh link does
/// (<see cref="MeshLinkWatch.Answers"/>, M.ORCH-T5478).
/// </summary>
public sealed class SidebarFeed(DashboardModel model) : IDisposable
{
    private readonly Lazy<(string Machine, string Name)> here = new(() =>
    {
        var name = MeshMembers.HereDisplayName();
        return (MeshConfig.Load()?.Machine ?? name, name);
    });
    private readonly MeshLinkWatch links = new(model.Store.LoadSettings);
    /// <summary>The machines that answered over the mesh since this feed started, whose sections show (greyed while lost).</summary>
    private readonly ConcurrentDictionary<string, bool> linked = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Which machines are a member's own, and whose (M.ORCH-T5006).</summary>
    private readonly RosterStore roster = new(RosterStore.DefaultFile);
    private int started;
    private int expansionFollowed;

    /// <summary>Builds the sidebar now and again on every change to the login cards or the CLI tabs, every mesh read and, in a mesh,
    /// every change to a <c>sidebar/</c> row of the shared UI replica (M.ORCH-T4092).</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.Logins.Changed += OnLoginsChanged;
        model.Tabs.Changed += Build;
        model.MeshFeed.Passed += OnMeshRead;
        model.MeshFeed.WentDown += Build;
        links.Changed += OnLinksChanged;
        ParkedClis.Changed += OnLinksChanged;
        links.Start();
        Build();
    }

    private void OnLoginsChanged(object? sender, EventArgs e) => Build();

    private void OnLinksChanged() => model.Scheduler.Post(Build);

    private void OnMeshRead(MeshDashboardRead read) => Build();

    private void OnRowChanged(object? sender, MeshUiReplica.Change change)
    {
        if (change.Key.StartsWith(MeshUiKeys.Sidebar, StringComparison.Ordinal) || change.Key.StartsWith(MeshUiKeys.Chats, StringComparison.Ordinal))
            model.Scheduler.Post(Build);
    }

    /// <summary>Puts this machine's section into <see cref="DashboardModel.Sidebar"/> from the cards and tabs as they are now.</summary>
    public void Build()
    {
        try
        {
            var (machine, name) = here.Value;
            var orgs = model.Orgs;
            var cards = model.Logins.Logins
                .Where(c => (ApiKeyPerson.Is(c.Email) ? Organization.DefaultId : orgs.Directory.OrgOfClaude(c.Email)) == orgs.SelectedId)
                .ToList();
            var slice = model.Tabs.Slice();
            var tabs = new TabsSlice([.. cards.Select(c => slice.Logins.FirstOrDefault(l => l.Login.Equals(c.Email, StringComparison.OrdinalIgnoreCase))
                ?? new LoginTabs(c.Email, []))], slice.PendingMoves);
            var mesh = model.MeshFeed.Last;
            if (mesh is not null) machine = mesh.Machine;
            var expansion = model.MeshExpansion;
            if ((expansion is not null || mesh is not null) && Interlocked.Exchange(ref expansionFollowed, 1) == 0) model.MeshUi.Replica.Changed += OnRowChanged;
            IReadOnlyList<MeshChats.Entry> peerChats = mesh is null ? [] : MeshChats.Others(model.MeshUi.Replica.Rows, machine, mesh.Members);
            string? TitleOf(string login) => model.Logins.Logins.FirstOrDefault(c => c.Email.Equals(login, StringComparison.OrdinalIgnoreCase))?.DisplayName;
            var colour = mesh is null ? null
                : MeshNodeColours.Assign(mesh.Members.Append(machine).Concat(mesh.Rows.Select(r => r.Machine)), mesh.NodeColours).GetValueOrDefault(machine);
            var read = mesh?.Sidebar(name);
            if (read is not null)
            {
                read = read with { Sources = SidebarRules.StillReached(read.Sources, m => links.Answers(m, mesh!.ReadUtc, model.MeshFeed.DownSince is null)) };
                foreach (var up in read.Sources.Where(s => s.Online)) linked[up.Gateway] = true;
            }
            IReadOnlyList<SidebarMachine> remotes = mesh is null || read is null ? []
                : [.. SidebarModel.Read(read, TitleOf, expansion).Select(m => SidebarModel.Remote(m, TitleOf, expansion,
                    model.MeshFeed.Said, SidebarRules.Mirror(mesh.ReadUtc, DateTime.UtcNow, mesh.MirrorStaleSeconds),
                    peerChats.FirstOrDefault(e => e.Machine.Equals(m.Machine, StringComparison.OrdinalIgnoreCase))?.Chats)
                    with { Link = links.SlowLine(m.Machine, m.Name), Linked = linked.ContainsKey(m.Machine) })
                    .Select(m => roster.Roster?.KeeperOf(m.NodeId, DateTimeOffset.UtcNow) is { } keeper ? m with { Keeper = keeper, Lending = KeptNode.Lending(m.NodeId) } : m)];
            var mtu = links.MtuLine;
            var self = SidebarModel.Here(machine, name, colour, tabs, cards, expansion, ParkedClis.All());
            if (self is not null && mtu is not null) self = self with { Link = mtu, LinkFix = MeshLinkWarning.MtuFix };
            if (self is not null && KeptNode.Here() is { Keeper: { } mine }) self = self with { Keeper = mine, Lending = KeptNode.Lending(machine) };
            lock (model.Sidebar) model.Sidebar.Update(self, remotes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The sidebar couldn't be built");
        }
    }

    /// <summary>Stops following the cards and tabs.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.Logins.Changed -= OnLoginsChanged;
        model.Tabs.Changed -= Build;
        model.MeshFeed.Passed -= OnMeshRead;
        model.MeshFeed.WentDown -= Build;
        links.Changed -= OnLinksChanged;
        ParkedClis.Changed -= OnLinksChanged;
        links.Dispose();
        if (Volatile.Read(ref expansionFollowed) == 1) model.MeshUi.Replica.Changed -= OnRowChanged;
    }
}
