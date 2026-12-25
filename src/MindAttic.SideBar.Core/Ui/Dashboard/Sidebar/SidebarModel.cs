using System.Text.Json;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using LoginCard = MindAttic.SideBar.Ui.Dashboard.Logins.LoginCard;
using LoginCardsModel = MindAttic.SideBar.Ui.Dashboard.Logins.LoginCardsModel;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>A sidebar read of the mesh: this machine's key (null outside a mesh) and name, the members, every <c>mesh_logins</c> row,
/// the peers' heartbeats, the paired gateways' session lists, the members' own names, whether this node's own heartbeat is late
/// (M.ORCH-T2640), and the NodeColours setting.</summary>
public sealed record SidebarRead(string? Here, string HereName, IReadOnlyList<string> Members, IReadOnlyList<MeshLogins.Row> Rows,
    IReadOnlyList<MeshPeers.Peer> Peers, IReadOnlyList<WallSource> Sources, IReadOnlyDictionary<string, string?>? DisplayNames = null,
    bool SelfLate = false, string? NodeColours = null);

/// <summary>One login on another machine as read (M.ORCH-T3541): what any node published for it, its CLIs there in order, whether a
/// CLI can be started on it there (<see cref="Offered"/>: signed in there and its gateway answers), its status there and whether it
/// is signed in there.</summary>
public sealed record RemoteLogin(string Login, MeshLogins.Usage? Published, IReadOnlyList<WallSession> Sessions, bool Offered, string? Status,
    bool SignedInThere);

/// <summary>Another machine as read: its key and name, how it stands (<see cref="Reach"/>), whether its gateway answers, its logins
/// in order, its presence colour, and every machine of the mesh (this one too) its tint is placed among.</summary>
public sealed record RemoteMachine(string Machine, string Name, MeshPeers.Peer? Peer, WallSource? Source, MeshPeers.Reach Reach, bool Online,
    IReadOnlyList<RemoteLogin> Logins, string? Colour, IReadOnlyList<string> Mesh)
{
    public string? Problem => SidebarRules.Problem(Machine, Name, Peer, Source, Reach);
    public string? Note => SidebarRules.Note(Machine, Name, Source, Reach);
}

/// <summary>
/// The sidebar's machines > logins > CLIs tree (M.ORCH-T3683): <see cref="Read"/> lays out every other machine from a mesh read,
/// <see cref="Remote"/> and <see cref="Here"/> turn a machine into its slice section, and <see cref="Update"/> keeps the
/// <see cref="Slice"/> (this node first), raising <see cref="Changed"/> when it shows something new. UiHost publishes it as the
/// sidebar slice (M.ORCH-T3772).
/// </summary>
public sealed class SidebarModel : IUiSliceSource
{
    private Action? sliceChanged;

    private string key = JsonSerializer.Serialize(SidebarSlice.Empty);

    /// <summary>The tree as last updated.</summary>
    public SidebarSlice Slice { get; private set; } = SidebarSlice.Empty;

    /// <summary>Raised on the updating thread when <see cref="Slice"/> changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Sets the tree to <paramref name="here"/> (this machine's section, in a mesh or not; null for none) followed by <paramref name="remotes"/>; true and
    /// <see cref="Changed"/> raised when it differs from the last.</summary>
    public bool Update(SidebarMachine? here, IReadOnlyList<SidebarMachine> remotes)
    {
        var slice = new SidebarSlice(here is null ? remotes : [here, .. remotes]);
        var next = JsonSerializer.Serialize(slice);
        if (next == key) return false;
        key = next;
        Slice = slice;
        Changed?.Invoke(this, EventArgs.Empty);
        sliceChanged?.Invoke();
        return true;
    }

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Sidebar;

    object IUiSliceSource.Slice() => Slice;

    event Action? IUiSliceSource.Changed
    {
        add => sliceChanged += value;
        remove => sliceChanged -= value;
    }

    /// <summary>Every mesh machine but this one, by name: the members and any machine with <c>mesh_logins</c> rows. A machine's
    /// logins are every one on its roster (signed in or not, M.ORCH-T3541) and any its gateway lists a CLI for, by
    /// <see cref="SidebarRules.LoginOrder"/> then the order people moved them into; a CLI with no login goes under the unnamed
    /// login. <paramref name="tabTitleOf"/> is this dashboard's own name for a login, if it has a tab for it.</summary>
    public static IReadOnlyList<RemoteMachine> Read(SidebarRead read, Func<string, string?> tabTitleOf, MeshNodeExpansion? expansion = null)
    {
        var here = read.Here;
        var every = read.Members.Concat(read.Rows.Select(r => r.Machine)).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        IReadOnlyList<string> mesh = here is null ? every : [.. every, here];
        var colours = MeshNodeColours.Assign(mesh, read.NodeColours);
        var list = new List<RemoteMachine>();
        foreach (var machine in every
            .Where(m => here is null || !m.Equals(here, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = SidebarRules.Name(machine, here, read.HereName, read.DisplayNames);
            var peer = read.Peers.FirstOrDefault(p => p.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var source = read.Sources.FirstOrDefault(s => s.Gateway.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var online = source is { Online: true };
            var sessions = online ? source!.Sessions.Where(s => !s.IsMenu).ToList() : [];
            var roster = read.Rows.Where(r => r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).ToList();
            var signedIn = roster.Where(r => r.SignedIn).Select(r => r.Login).ToList();
            var logins = SidebarRules.LoginOrder(roster.Select(r => r.Login).Concat(sessions.Select(s => s.Login ?? "")).Distinct(StringComparer.OrdinalIgnoreCase),
                login => SidebarRules.LoginName(login, SidebarRules.Published(login, machine, read.Rows), login.Length == 0 ? null : tabTitleOf(login)));
            var placed = SidebarRules.ArrangeLogins(machine, logins, expansion)
                .Select(login => new RemoteLogin(login, SidebarRules.Published(login, machine, read.Rows),
                    [.. sessions.Where(s => (s.Login ?? "").Equals(login, StringComparison.OrdinalIgnoreCase)).Order(SidebarRules.CliOrder)],
                    online && login.Length > 0 && signedIn.Contains(login, StringComparer.OrdinalIgnoreCase),
                    SidebarRules.StatusOf(login, roster), SidebarRules.SignedInThere(login, roster)))
                .ToList();
            list.Add(new(machine, name, peer, source, SidebarRules.ReachOf(peer, source, read.SelfLate), online, placed,
                colours.TryGetValue(machine, out var colour) ? colour : null, mesh));
        }
        return list;
    }

    /// <summary>Another machine's section: each login by the name its node published (else <paramref name="tabTitleOf"/>'s), with its
    /// CLIs as that machine's tree names them, its status icons, bars and "+ Add" by its node's rules (M.ORCH-T3556), and the last
    /// remote start's or stop's answer from <paramref name="said"/> (by <see cref="SidebarRules.SaidKey"/>). While it is online, each
    /// login's chats from <paramref name="chats"/> (that machine's <c>chats/</c> row, M.ORCH-T4730) follow its terminal CLIs as
    /// chat rows; a chat whose login the machine doesn't list is left out.</summary>
    public static SidebarMachine Remote(RemoteMachine machine, Func<string, string?> tabTitleOf, MeshNodeExpansion? expansion = null,
        IReadOnlyDictionary<string, string>? said = null, string? mirror = null, IReadOnlyList<MeshChats.Chat>? chats = null) =>
        new(machine.Name, machine.Machine, false, machine.Online, [.. machine.Logins.Select(l =>
            {
                var name = SidebarRules.LoginName(l.Login, l.Published, l.Login.Length == 0 ? null : tabTitleOf(l.Login));
                var canAdd = SidebarRules.CanAdd(l.Offered, l.Status);
                return new SidebarLogin(l.Login, name, l.SignedInThere, SidebarRules.ShowsBars(l.Login, l.SignedInThere), canAdd,
                    SidebarRules.AddOpacity(canAdd) < 1, SidebarRules.IsLocked(l.Status), SidebarRules.IsOff(l.Status),
                    expansion?.IsExpanded(machine.Machine, l.Login) ?? true,
                    [.. l.Sessions.Select(s => new SidebarCli(s.Key, WithoutTag(SidebarRules.DropMachinePrefix(s.TabLabel, machine.Name)!, s.Provider),
                        SidebarRules.CliStatus(s.ShownActivity), TabKind.Terminal, s.AskingText, s.PacedWord, s.AskingId, SidebarRules.Engine(s.Provider))),
                     .. machine.Online && chats is not null
                        ? MeshChats.On(chats, l.Login).Where(c => !l.Sessions.Any(s => s.Key == c.ChatId))
                            .Select(c => new SidebarCli(c.ChatId, c.Title, ChatState(c.Status), TabKind.Chat, Provider: SidebarRules.Engine(c.Provider)))
                        : []],
                    SidebarRules.StatusWord(l.Login, l.Status, name),
                    said is not null && said.TryGetValue(SidebarRules.SaidKey(machine.Machine, l.Login), out var line) ? line : null,
                    l.Published?.Plan);
            })],
            machine.Problem, machine.Note, machine.Colour, expansion?.IsNodeExpanded(machine.Machine) ?? true, mirror);

    /// <summary><paramref name="label"/> without the " [Codex]" its machine's tab ends in: the row names its engine on its own.</summary>
    private static string WithoutTag(string label, string? provider) =>
        SidebarRules.Engine(provider) is { } engine && SessionControl.ProviderTag(engine) is var tag && label.Length > tag.Length
            && label.EndsWith(tag, StringComparison.OrdinalIgnoreCase) ? label[..^tag.Length] : label;

    /// <summary>A chat's status as a sidebar row's: unavailable (ChatHost down there) shows as disabled.</summary>
    private static TabState ChatState(global::MindAttic.SideBar.Ui.Contract.ChatStatus status) => status switch
    {
        global::MindAttic.SideBar.Ui.Contract.ChatStatus.Busy => TabState.Busy,
        global::MindAttic.SideBar.Ui.Contract.ChatStatus.Asking => TabState.Asking,
        global::MindAttic.SideBar.Ui.Contract.ChatStatus.Unavailable => TabState.Disabled,
        _ => TabState.Idle,
    };

    /// <summary>This machine's own section: each login of its tab strip (<paramref name="tabs"/>, in order) and then any other card,
    /// laid out by the order people moved them into (<see cref="SidebarRules.ArrangeLogins"/>, M.ORCH-T4081), with its tabs and its card's sign-in, lock and off state; the API key's login never draws bars.
    /// Its CLIs in <paramref name="parked"/> that no tab shows follow them, each a row that resumes it (M.ORCH-T5558).</summary>
    public static SidebarMachine Here(string machine, string name, string? colour, TabsSlice tabs, IReadOnlyList<LoginCard> cards,
        MeshNodeExpansion? expansion = null, IReadOnlyList<ParkedCli>? parked = null)
    {
        var logins = SidebarRules.ArrangeLogins(machine,
                [.. tabs.Logins.Select(t => t.Login).Concat(cards.Select(c => c.Email)).Distinct(StringComparer.OrdinalIgnoreCase)], expansion)
            .Select(email =>
            {
                var card = cards.FirstOrDefault(c => c.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
                var own = tabs.Logins.FirstOrDefault(t => t.Login.Equals(email, StringComparison.OrdinalIgnoreCase))?.Tabs ?? [];
                var signedIn = card?.SignedIn ?? false;
                var locked = card?.Locked ?? false;
                var off = card?.Off ?? false;
                var display = SidebarRules.LoginName(email, null, card?.DisplayName);
                var canAdd = LoginCardsModel.CanAddCli(signedIn, locked);
                var status = locked ? MeshLogins.StatusLocked : !off ? null : signedIn ? MeshLogins.StatusPastCutoff : MeshLogins.StatusSignedOut;
                return new SidebarLogin(email, display, signedIn, SidebarRules.ShowsBars(email, signedIn), canAdd, SidebarRules.AddOpacity(canAdd) < 1,
                    locked, off, expansion?.IsExpanded(machine, email) ?? true,
                    // Only this machine's own CLIs (M.ORCH-T4916): a tab opened here for another machine's CLI (its Node set) lists
                    // under that machine's section, never under this machine's login, as a CLI runs where its UI started it.
                    [.. own.Where(t => t.Node is null).Select(t => new SidebarCli(t.Id, t.Title, t.Status, t.Kind, t.AskingText, t.HeldText, t.AskingId, SidebarRules.Engine(t.Provider))),
                     .. (parked ?? []).Where(p => email.Equals(p.Login, StringComparison.OrdinalIgnoreCase) && !own.Any(t => t.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase)))
                        .Select(p => new SidebarCli(p.Id, p.Title + " (parked)", TabState.Disabled, TabKind.Terminal,
                            HeldText: "Parked: closed to free its memory while its repo had no approved work. Click to resume the conversation."))], SidebarRules.StatusWord(email, status, display),
                    Plan: card?.Billing);
            });
        return new(name, machine, true, true, [.. logins], Colour: colour, Expanded: expansion?.IsNodeExpanded(machine) ?? true);
    }
}
