using MindAttic.Components.Wpf.Controls;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// A row's connector on its login's spine, as Electron's sidebarNodes.ts: <see cref="Tee"/> for every child but the last,
/// <see cref="Last"/> (the "L" elbow, never a tee) for the last. Machines and logins sit off the spine: <see cref="None"/>.
/// </summary>
public enum SidebarElbow
{
    None,
    Tee,
    Last,
}

public enum SidebarRowKind
{
    Machine,
    Login,
    Cli,
}

/// <summary>What one sidebar row shows (M.ORCH-T4373), worked out from the sidebar slice off the UI thread.</summary>
public sealed record SidebarItem(
    string Key,
    SidebarRowKind Kind,
    string Label,
    MaStatus Light,
    string LightLabel,
    SidebarElbow Elbow,
    bool Expanded,
    bool Dim,
    bool Enabled,
    string? Note,
    string? Tip,
    SidebarMachine Machine,
    SidebarLogin? Login,
    SidebarCli? Cli,
    IReadOnlyList<SidebarItem> Children);

/// <summary>A tree node's <c>Tag</c>: the row's <see cref="SidebarItem"/>, replaced as the slice changes, and whether it is the routed CLI.</summary>
public sealed class SidebarRow(SidebarItem item) : ObservableObject
{
    private SidebarItem _item = item;
    private bool _isSelected;

    public SidebarItem Item
    {
        get => _item;
        set => Set(ref _item, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

/// <summary>
/// The sidebar slice as rows (M.ORCH-T4373), as Electron's sidebarNodes.ts: each machine, its logins and under each its
/// CLIs. The General Prompt's place, "+ Add" and the Agents node are not built here yet.
/// </summary>
public static class SidebarNodes
{
    public static string MachineKey(SidebarMachine machine) => $"m|{machine.NodeId}";

    public static string LoginKey(SidebarMachine machine, SidebarLogin login) => $"l|{machine.NodeId}|{login.Email}";

    public static string CliKey(SidebarMachine machine, SidebarCli cli) => $"c|{machine.NodeId}|{cli.TabId}";

    /// <summary>The connector of spine child <paramref name="index"/> of <paramref name="count"/>: only the last one is the "L".</summary>
    public static SidebarElbow ElbowOf(int index, int count) => index == count - 1 ? SidebarElbow.Last : SidebarElbow.Tee;

    /// <summary>cmd.mesh.openPeerTab's params for another machine's CLI: its gateway is the machine's node id, its tab id "gateway/session".</summary>
    public static CmdMeshOpenPeerTabParams PeerCliParams(SidebarMachine machine, SidebarCli cli)
    {
        var prefix = $"{machine.NodeId}/";
        return new(machine.NodeId, cli.TabId.StartsWith(prefix, StringComparison.Ordinal) ? cli.TabId[prefix.Length..] : cli.TabId);
    }

    /// <summary>The id of the tab another machine's CLI opens as here: "gateway/session".</summary>
    public static string PeerTabId(SidebarMachine machine, SidebarCli cli)
    {
        var peer = PeerCliParams(machine, cli);
        return $"{peer.Gateway}/{peer.SessionId}";
    }

    /// <summary>The tree's rows: none before the slice arrives.</summary>
    public static IReadOnlyList<SidebarItem> Of(SidebarSlice? slice) =>
        slice is null ? [] : [.. slice.Machines.Select(Machine)];

    private static SidebarItem Machine(SidebarMachine machine)
    {
        var note = machine.Problem ?? machine.Note ?? machine.Mirror;
        var (light, word) = machine switch
        {
            { Problem: not null } => (MaStatus.Bad, machine.Problem),
            { Online: false } => (MaStatus.Other, "Offline"),
            _ => (MaStatus.Good, "Online"),
        };
        return new(
            MachineKey(machine), SidebarRowKind.Machine, machine.Name, light, word, SidebarElbow.None, machine.Expanded,
            Dim: !machine.Online || machine.Problem is not null, Enabled: true,
            Note: string.Join("  ", new[] { machine.IsThis ? "this PC" : null, note }.Where(part => part is { Length: > 0 })),
            Tip: note, machine, null, null,
            [.. machine.Logins.Select(login => Login(machine, login))]);
    }

    private static SidebarItem Login(SidebarMachine machine, SidebarLogin login)
    {
        // Locked and off take the slice's word for it, as LoginCard.tsx's badges; its tip is the word and what the login said.
        var status = login.StatusWord is { Length: > 0 } said ? said : null;
        var (light, word) = login switch
        {
            { Locked: true } => (MaStatus.Bad, status ?? "Locked"),
            { Off: true } => (MaStatus.Other, status ?? "Off"),
            { SignedInThere: false } => (MaStatus.Warning, "Signed out"),
            _ => (MaStatus.Good, "Signed in"),
        };
        var tip = string.Join(" · ", new[] { status, login.Said }.Where(part => part is { Length: > 0 }));
        return new(
            LoginKey(machine, login), SidebarRowKind.Login, login.Name, light, word, SidebarElbow.None, login.Expanded,
            Dim: false, Enabled: true, Note: null, Tip: tip.Length > 0 ? tip : null, machine, login, null,
            [.. login.Clis.Select((cli, index) => Cli(machine, login, cli, ElbowOf(index, login.Clis.Count)))]);
    }

    private static SidebarItem Cli(SidebarMachine machine, SidebarLogin login, SidebarCli cli, SidebarElbow elbow)
    {
        // The words are Electron's tab status badges (theme\variants.ts); a CLI with no state says what it is.
        var (light, word) = cli.Status switch
        {
            TabState2.Busy => (MaStatus.Good, "Working"),
            TabState2.Goal => (MaStatus.Good, "Working toward a goal"),
            TabState2.Asking => (MaStatus.Warning, "Waiting on you"),
            TabState2.Idle => (MaStatus.Other, "Idle"),
            TabState2.Locked => (MaStatus.Bad, "Locked"),
            TabState2.Disabled => (MaStatus.Other, "Disabled"),
            _ => (MaStatus.Other, cli.Kind == TabKind2.Chat ? "Chat" : "Terminal"),
        };
        return new(
            CliKey(machine, cli), SidebarRowKind.Cli, cli.Title, light, word, elbow, Expanded: false,
            Dim: false, Enabled: cli.Status != TabState2.Disabled, Note: null,
            Tip: machine.IsThis ? null : $"Open {cli.Title} on {machine.Name} here", machine, login, cli, []);
    }
}
