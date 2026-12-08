using System.Collections.ObjectModel;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.People;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One org in the switcher above the person tabs (M.ORCH-T655): its name, who's in it, and how many of its people's
/// repos need you, so one waiting in another org is seen.</summary>
public sealed class OrgViewModel(Organization org) : ObservableObject
{
    private OrgRow row = OrgRow.Of(org, "", 0);

    /// <summary>The org's id, as <c>orchestrator orgs</c> names it.</summary>
    public string Id => row.Id;
    /// <summary>The org's display name on its pill.</summary>
    public string Name => row.Name;
    /// <summary>Who's in it, as the switcher describes the org.</summary>
    public string Summary => row.Summary;
    /// <summary>How many of its people's repos need you, empty at none (the pill shows no badge).</summary>
    public string Badge => row.Badge;
    /// <summary>The pill's tooltip: its name, who's in it and how many need you.</summary>
    public string Tip => row.Tip;

    /// <summary>Takes the org's latest record, summary and waiting count; raises every property only when one
    /// changed.</summary>
    public void Update(Organization next, string nextSummary, int nextWaiting)
    {
        var nextRow = OrgRow.Of(next, nextSummary, nextWaiting);
        if (nextRow == row) return;
        row = nextRow;
        Raise(string.Empty);
    }
}

/// <summary>
/// Organizations above people (M.ORCH-T655): the dashboard's org switcher, above the person tabs, shown once there's a second
/// org (<c>orchestrator orgs add</c>). Each org owns people, each person their logins; the person tabs are the shown org's
/// (<see cref="OrgTabs"/>), each tab's snapshot is its org's (<see cref="OrgScope"/>: only its members' CLIs, agents and pace,
/// the Accounts view only its logins), and the queue lists every unclaimed ticket but only the org's own claims. A switch
/// changes which tabs the strip lists and which tab the window shows, as a tab switch does (M.ORCH-T654): only what's on
/// screen is rebuilt, whatever the org's size. With one org nothing changes: no switcher, every tab, the whole queue.
/// </summary>
public sealed partial class MainViewModel
{
    private OrgsModel? orgsModel;
    private readonly ObservableCollection<OrgViewModel> orgItems = [];
    private readonly ObservableCollection<MainViewModel> orgTabs = [];

    private IReadOnlyDictionary<string, (string Summary, int Waiting)> orgPills = new Dictionary<string, (string, int)>();

    /// <summary>The Core model of the orgs and the one shown (M.ORCH-T3689); the global tab's is the dashboard's, which UiHost
    /// publishes (M.ORCH-T3772).</summary>
    private OrgsModel OrgsState => IsGlobalTab ? dashboard.Orgs : orgsModel ??= new OrgsModel(store);
    private OrgDirectory orgs => OrgsState.Directory;
    private string selectedOrgId => OrgsState.SelectedId;

    /// <summary>Every org, the default one first; the same list in every tab.</summary>
    public ObservableCollection<OrgViewModel> Orgs => Root.orgItems;

    /// <summary>The switcher shows once there's a second org.</summary>
    public bool HasOrgs => Root.orgs.HasOrgs;

    /// <summary>The org shown; the same in every tab.</summary>
    public OrgViewModel? SelectedOrg
    {
        get => Root.orgItems.FirstOrDefault(o => o.Id == Root.selectedOrgId);
        // Ctrl+click on the selected pill deselects it, writing null: it stays on the one it was.
        set { if (value is not null) RunCommand(SwitchOrgCommand.Name, new SwitchOrgCommand(value.Id)); }
    }

    /// <summary>The shown org's person tabs, the ones the strip lists (with one org, every tab).</summary>
    public ObservableCollection<MainViewModel> OrgTabs => Root.orgTabs;

    /// <summary>The org this tab's person is in.</summary>
    public string OrgId => Root.orgs.OrgOfTab(tab);

    /// <summary>An org with no Claude login yet (only another LLM's, or nobody): the window says so instead of a person's tab.</summary>
    public bool IsOrgEmpty => HasOrgs && OrgTabs.Count == 0;

    /// <summary>What the window says for an org with no Claude login yet, with the command that adds one; empty with no org
    /// selected.</summary>
    public string OrgEmptyText => SelectedOrg is { } o
        ? $"{o.Name} has no Claude login yet ({o.Summary}). Add one with: orchestrator orgs member {o.Id} \"<person>\" <email>"
        : "";

    /// <summary>Takes the orgs read with the snapshot: the switcher's pills, and the org shown (the one chosen last time, kept
    /// across restarts; the default org once the one shown is removed).</summary>
    private void ApplyOrgs(OrgDirectory next)
    {
        var hasOrgsChanged = OrgsState.Apply(next);
        orgItems.SyncBy(next.Orgs, o => o.Id, v => v.Id, o => new OrgViewModel(o), (_, _) => { });
        if (hasOrgsChanged) foreach (var t in loginTabs) t.Raise(nameof(HasOrgs));
    }

    /// <summary>Each org's pill: its people and logins, and how many of its tabs need you.</summary>
    private void UpdateOrgPills()
    {
        var pills = new Dictionary<string, (string Summary, int Waiting)>();
        foreach (var o in orgItems)
        {
            var tabs = loginTabs.Where(t => t.IsPersonTab && orgs.InOrg(o.Id, t.tab)).ToList();
            var pill = pills[o.Id] = (OrgScope.Summary(orgs, o.Id, tabs.Count), tabs.Sum(t => t.WaitingCount));
            o.Update(orgs.Find(o.Id) ?? Organization.Default, pill.Summary, pill.Waiting);
        }
        orgPills = pills;
        PublishOrgs();
    }

    /// <summary>Sets the orgs slice from the pills as last worked out.</summary>
    private void PublishOrgs() => OrgsState.Publish(o => orgPills.TryGetValue(o.Id, out var pill) ? pill : ("", 0));

    private void SelectOrg(string id)
    {
        if (!OrgsState.Select(id)) return;
        PublishOrgs();
        SyncOrgTabs();
        // The org's own queue rows, kept current by every plan: handed to the window as they are, nothing planned again.
        Proposals.ReorderTo([.. Queue.Where(q => q.IsNext)]);
        foreach (var t in loginTabs)
            foreach (var name in new[] { nameof(Queue), nameof(QueueCount) })
                t.Raise(name);
    }

    /// <summary>Lists the shown org's tabs in the strip and shows one of them: the tab on screen while it's the org's, else the
    /// org's first.</summary>
    private void SyncOrgTabs()
    {
        var wanted = ArrangedHere(loginTabs.Where(t => orgs.InOrg(selectedOrgId, t.tab)).ToList());
        // Move the selection off a tab leaving the strip before it's removed from the bound collection: a still-selected item
        // removed from a Selector-bound collection is the crash of M.ORCH-T859 (M.ORCH-T869).
        if (!wanted.Contains(SelectedTab) && wanted.Count > 0) Select(wanted[0]);
        if (!wanted.Contains(SelectedTab) && orgTabs.Contains(SelectedTab))
        {
            // No tab of the new org to move to (an org with no Claude login, M.ORCH-T1019): the strip lets go of the selected
            // tab instead, before it's removed, and the window keeps showing it.
            stripCleared = true;
            foreach (var t in loginTabs) t.Raise(nameof(StripSelection));
            try { orgTabs.ReorderTo(wanted); }
            finally
            {
                stripCleared = false;
                foreach (var t in loginTabs) t.Raise(nameof(StripSelection));
            }
        }
        else orgTabs.ReorderTo(wanted);
        foreach (var t in loginTabs)
        {
            t.Raise(nameof(SelectedOrg)); t.Raise(nameof(HasLoginTabs)); t.Raise(nameof(IsOrgEmpty)); t.Raise(nameof(OrgEmptyText));
        }
    }

    // -- Login order shared by the mesh (M.ORCH-T3172) --
    // A login dragged up or down within its machine's group writes sidebar/login-order/{machine}|{login} (MeshSidebar.MoveLogin), and
    // every node lays that machine's logins out by it: other machines' groups through MeshSidebar.Remotes, this machine's own login
    // nodes (the strip and the tree, both bound to OrgTabs) here.

    /// <summary><paramref name="tabs"/> (this machine's login tabs as listed by default) laid out by the shared login order, the same
    /// <see cref="TabOrder.Arrange"/> rule <see cref="MeshSidebar.ArrangeLogins"/> lays other machines' groups out by; unchanged
    /// outside a mesh. The global login's tab goes by that login's email (<see cref="MeshLogin"/>, M.ORCH-T3552), as every other node
    /// lists it.</summary>
    private List<MainViewModel> ArrangedHere(List<MainViewModel> tabs)
    {
        if (Root.meshMachineRead is not { } here) return tabs;
        var global = Root.workspace?.GlobalEmail;
        var expansion = MeshExpansion;
        if (!Root.followsLoginOrder)
        {
            // A login moved on another node re-lays this machine's own login nodes out too, once its rows reach this replica.
            Root.followsLoginOrder = true;
            expansion.LoginOrderChanged += (_, machine) => OnUiThread(() => Root.FollowLoginOrder(machine));
        }
        return [.. TabOrder.Arrange(tabs, t => t.MeshLogin is { Length: > 0 } email ? email : null, login => expansion.LoginOrder(here, login, global))];
    }

    private bool followsLoginOrder;

    /// <summary>Re-lists this machine's login nodes when the shared order of <paramref name="machine"/>'s logins moved and that is this
    /// machine; nothing when they already sit that way.</summary>
    private void FollowLoginOrder(string machine)
    {
        if (meshMachineRead is not { } here || !here.Equals(machine, StringComparison.OrdinalIgnoreCase) || orgTabs.Count < 2) return;
        if (!ArrangedHere([.. orgTabs]).SequenceEqual(orgTabs)) SyncOrgTabs();
    }

    /// <summary>Shares a drag of <paramref name="moved"/> among <paramref name="machine"/>'s logins (null: this machine's), now listed as
    /// <paramref name="logins"/> (M.ORCH-T3172): writes its order keys (<see cref="MeshSidebar.MoveLogin"/>) and lays the group out
    /// again here at once, as every other node does when the rows reach it. Nothing outside a mesh, where there is no shared order.</summary>
    internal void MoveSidebarLogin(string? machine, IReadOnlyList<string> logins, string moved)
    {
        var self = Root;
        if (self.meshMachineRead is not { } here || moved.Length == 0) return;
        var group = machine ?? here;
        var mine = group.Equals(here, StringComparison.OrdinalIgnoreCase);
        MeshSidebar.MoveLogin(group, logins, moved, MeshExpansion, mine ? self.workspace?.GlobalEmail : null);
        if (mine) self.SyncOrgTabs();
        else self.ApplyMeshSidebar();
    }
}
