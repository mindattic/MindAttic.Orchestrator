using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>One CLI under a login in the sidebar: its tab id (a local tab's id, a peer CLI's session key), its label, its status
/// (null while unknown), what it hosts and the engine it runs (<see cref="Provider"/>, M.ORCH-T5620: null for Claude).</summary>
public sealed record SidebarCli(string TabId, string Title, TabState? Status, TabKind Kind, string? AskingText = null, string? HeldText = null, string? AskingId = null,
    string? Provider = null);

/// <summary>One login under a machine (M.ORCH-T3683): its email and the name it shows, whether it is signed in on that machine and so
/// draws bars (never the API key's, whose row shows money), whether "+ Add" is enabled or dimmed, its lock and off icons
/// (<see cref="StatusWord"/> says them in words), whether its CLIs show, the last remote start's or stop's answer, and the plan its
/// sign-in names (<see cref="Plan"/>, M.ORCH-T5329: this node's card's billing, another node's published <c>mesh_logins</c> plan), which
/// the Resources' account kinds read.</summary>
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
    string? Said = null,
    string? Plan = null);

/// <summary>One machine's section (M.ORCH-T3683): its name and key, whether it is this node, whether its gateway answers (always for
/// this node), its logins in order, why it is greyed (<see cref="Problem"/>) or what it only explains (<see cref="Note"/>), its
/// presence colour, whether it is expanded, the stale-copy label (<see cref="Mirror"/>), and the slow-link or packet-size warning
/// (<see cref="Link"/>, M.ORCH-T5206) with the command that fixes it, when one does (<see cref="LinkFix"/>), and, on another machine,
/// whether its link has come up since UiHost started (<see cref="Linked"/>, M.ORCH-T5478): only then does its section show, unless it is a member's
/// own machine, which always shows with the member who keeps it (<see cref="Keeper"/>, null for the owner's) and whether they lend a
/// login (<see cref="Lending"/>, null with no keeper; M.ORCH-T5006).</summary>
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
    string? Mirror = null,
    string? Link = null,
    string? LinkFix = null,
    bool Linked = false,
    string? Keeper = null,
    bool? Lending = null);

/// <summary>The sidebar slice (M.ORCH-T3683): machines > logins > CLIs, this node first.</summary>
public sealed record SidebarSlice(IReadOnlyList<SidebarMachine> Machines)
{
    public static SidebarSlice Empty { get; } = new([]);
}
