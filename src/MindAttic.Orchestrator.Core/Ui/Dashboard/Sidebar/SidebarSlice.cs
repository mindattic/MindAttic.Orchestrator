using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

/// <summary>One CLI under a login in the sidebar: its tab id (a local tab's id, a peer CLI's session key), its label, its status
/// (null while unknown) and what it hosts.</summary>
public sealed record SidebarCli(string TabId, string Title, TabState? Status, TabKind Kind);

/// <summary>One login under a machine (M.ORCH-T3683): its email and the name it shows, whether it is signed in on that machine and so
/// draws bars (never the API key's, whose row shows money), whether "+ Add" is enabled or dimmed, its lock and off icons
/// (<see cref="StatusWord"/> says them in words), whether its CLIs show, and the last remote start's or stop's answer.</summary>
public sealed record SidebarLogin(
    string Email,
    string Name,
    bool SignedInThere,
    bool ShowBars,
    bool CanAdd,
    bool AddDimmed,
    bool Locked,
    bool Off,
    bool Expanded,
    IReadOnlyList<SidebarCli> Clis,
    string StatusWord = "",
    string? Said = null);

/// <summary>One machine's section (M.ORCH-T3683): its name and key, whether it is this node, whether its gateway answers (always for
/// this node), its logins in order, why it is greyed (<see cref="Problem"/>) or what it only explains (<see cref="Note"/>), its
/// presence colour, whether it is expanded, and the stale-copy label (<see cref="Mirror"/>).</summary>
public sealed record SidebarMachine(
    string Name,
    string NodeId,
    bool IsThis,
    bool Online,
    IReadOnlyList<SidebarLogin> Logins,
    string? Problem = null,
    string? Note = null,
    string? Colour = null,
    bool Expanded = true,
    string? Mirror = null);

/// <summary>The sidebar slice (M.ORCH-T3683): machines > logins > CLIs, this node first.</summary>
public sealed record SidebarSlice(IReadOnlyList<SidebarMachine> Machines)
{
    public static SidebarSlice Empty { get; } = new([]);
}
