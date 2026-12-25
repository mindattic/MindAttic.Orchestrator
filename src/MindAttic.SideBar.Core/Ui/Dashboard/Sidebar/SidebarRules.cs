using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// The sidebar tree's rules (M.ORCH-T3683), moved out of WPF's MeshSidebar: how the machines are named and ordered, how each
/// machine's logins and CLIs are listed, what each login draws (its name, status icon, bars and "+ Add"), why a machine is greyed,
/// and the stale-copy and remote-start lines. Pure functions over the mesh read; WPF's view models and <see cref="SidebarModel"/>
/// both call them.
/// </summary>
public static class SidebarRules
{
    /// <summary>The engine a row names for <paramref name="provider"/> (M.ORCH-T5620): null for Claude, which rows leave unsaid, and
    /// for none.</summary>
    public static string? Engine(string? provider) =>
        string.IsNullOrWhiteSpace(provider) || provider.Equals(Providers.Claude, StringComparison.OrdinalIgnoreCase) ? null : provider;

    /// <summary>Whether a peer CLI's tab keeps attaching again after its stream drops (M.ORCH-T2873): while the last sidebar read
    /// knows the CLI's machine (<paramref name="sourceKnown"/>), and either its gateway still lists the CLI (<paramref name="listed"/>)
    /// or the gateway didn't answer (<paramref name="online"/> false), so an unreachable gateway keeps the tab reattaching with
    /// backoff instead of ending it. Only a gateway that answers without the CLI, or a machine no longer read, ends it.</summary>
    public static bool KeepReattaching(bool sourceKnown, bool online, bool listed) => sourceKnown && (listed || !online);

    /// <summary>Whether a tab opened from this machine's own peer start still waits for a sidebar read to list its CLI
    /// (M.ORCH-T3529): the CLI started at <paramref name="startedUtc"/> (null for any other tab) and no read taken at or after that
    /// moment (<paramref name="readUtc"/>, null before the first) has had the chance to list it.</summary>
    public static bool StartPending(DateTime? startedUtc, DateTime? readUtc) => startedUtc is { } started && (readUtc is not { } read || read < started);

    /// <summary>A machine's tint hue in degrees (M.ORCH-T2773): its place among every mesh machine's key in name order, spread by the
    /// golden angle, so any two machines differ by at least 137.5° mod 360 and each machine gets the same hue on every node
    /// (every node reads the same members). A machine missing from <paramref name="machines"/> takes the next place.</summary>
    public static double TintHue(string machine, IEnumerable<string> machines)
    {
        var keys = machines.Append(machine).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim().ToLowerInvariant())
            .Distinct().Order(StringComparer.Ordinal).ToList();
        var index = keys.IndexOf(machine.Trim().ToLowerInvariant());
        return (200.0 + index * 137.508) % 360.0;
    }

    /// <summary>A hue, saturation and lightness as red, green and blue bytes.</summary>
    public static (byte R, byte G, byte B) Hsl(double hue, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var h = hue / 60.0;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = h switch { < 1 => (c, x, 0.0), < 2 => (x, c, 0.0), < 3 => (0.0, c, x), < 4 => (0.0, x, c), < 5 => (x, 0.0, c), _ => (c, 0.0, x) };
        var m = l - c / 2;
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return (B(r + m), B(g + m), B(b + m));
    }

    /// <summary><paramref name="title"/> without a leading "<paramref name="machineName"/>: " (M.ORCH-T3351), case-insensitive, since the
    /// machine's own section already names the node; unchanged when it has no such prefix or nothing would be left.</summary>
    public static string? DropMachinePrefix(string? title, string machineName)
    {
        if (title is null || machineName.Length == 0) return title;
        var prefix = machineName + ": ";
        return title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && title.Length > prefix.Length
            ? title[prefix.Length..].TrimStart() : title;
    }

    /// <summary>The key a login's last remote start or stop answer is kept under: its machine and login.</summary>
    public static string SaidKey(string machine, string login) => machine.ToLowerInvariant() + "|" + login.ToLowerInvariant();

    /// <summary>The line a remote start or stop leaves under its login: what was done when the machine did it, else its refusal or
    /// problem as the machine (or GatewayClient) worded it, on one line.</summary>
    public static string SaidLine(bool stop, string what, int exitCode, string output)
    {
        if (exitCode == 0) return (stop ? "Stopped " : "Started ") + what + ".";
        var why = string.Join(" ", (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return $"Couldn't {(stop ? "stop" : "start")} {what}" + (why.Length > 0 ? ": " + why : ".");
    }

    /// <summary>The tab another machine's CLI opens as here (M.ORCH-T2656): named "Omni: Repo", on the login it runs on there, in no
    /// folder of this machine's, so nothing here takes it for one of its own CLIs (a General Prompt, a Launcher).</summary>
    public static PaneRequest TabRequest(WallSession session, string machineName)
    {
        var what = !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo! : session.Name ?? session.Id;
        return new($"{machineName}: {what}", $"{machineName}:{what}")
        {
            Repo = what,
            Email = session.Login,
            CustomName = $"{machineName}: {what}",
        };
    }

    /// <summary>A mesh machine's display name: this machine's own casing for its key, the name the machine published on
    /// <c>mesh_members.display_name</c> (M.ORCH-T2615), else a key kept in some casing as it is, and an all-lower-case key (the
    /// default mesh key) with its first letter raised.</summary>
    public static string Name(string machine, string? here, string hereName, string? displayName = null)
    {
        if (here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase)) return hereName;
        if (machine.Equals(hereName, StringComparison.OrdinalIgnoreCase)) return hereName;
        if (!string.IsNullOrWhiteSpace(displayName)) return displayName.Trim();
        return machine.Length > 0 && machine == machine.ToLowerInvariant() ? char.ToUpperInvariant(machine[0]) + machine[1..] : machine;
    }

    /// <summary><see cref="Name"/> with the machine's published name looked up in <paramref name="displayNames"/> by key, ignoring case.</summary>
    public static string Name(string machine, string? here, string hereName, IReadOnlyDictionary<string, string?>? displayNames) =>
        Name(machine, here, hereName, displayNames?.FirstOrDefault(d => d.Key.Equals(machine, StringComparison.OrdinalIgnoreCase)).Value);

    /// <summary>A login's name in the tree: the name its own node published, else this dashboard's own name for it
    /// (<paramref name="tabTitle"/>, its tab's), else the email's part before the @ (M.ORCH-T2773: never a raw email in the tree),
    /// else "Unknown login".</summary>
    public static string LoginName(string login, MeshLogins.Usage? published, string? tabTitle) =>
        published?.DisplayName is { Length: > 0 } name ? name
        : tabTitle is { Length: > 0 } title ? title
        : Billing.ApiKeyPerson.Is(login) ? Billing.ApiKeyPerson.Name
        : LoginLook.DefaultAlias(login) is { Length: > 0 } alias ? alias : login.Length > 0 ? login : "Unknown login";

    /// <summary>How a machine's logins are listed by default (M.ORCH-T3540), as that machine's own section lists its tabs
    /// (LoginScope.Tabs, M.ORCH-T752): by the name each shows, case-insensitive, ties by email; the API key's person after them
    /// (M.ORCH-T906) and the CLIs with no login last. <see cref="ArrangeLogins"/> then applies the order people moved them into.</summary>
    public static IReadOnlyList<string> LoginOrder(IEnumerable<string> logins, Func<string, string> nameOf) =>
        [.. logins
            .OrderBy(l => l.Length == 0)
            .ThenBy(l => Billing.ApiKeyPerson.Is(l))
            .ThenBy(nameOf, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l, StringComparer.OrdinalIgnoreCase)];

    /// <summary><paramref name="logins"/> (as listed by default) laid out by the order the people of the mesh moved them into
    /// (M.ORCH-T2947): <see cref="TabOrder.Arrange"/> over each login's shared <c>sidebar/login-order/{machine}|{login}</c> key, so a
    /// login moved on one node sits there on every node; a login no one moved, and the unnamed one, keep their slots.</summary>
    public static IReadOnlyList<string> ArrangeLogins(string machine, IReadOnlyList<string> logins, MeshNodeExpansion? expansion) =>
        expansion is null ? logins
            : TabOrder.Arrange(logins, login => login.Length > 0 ? login : null, login => expansion.LoginOrder(machine, login));

    /// <summary>Shares a move of <paramref name="moved"/> among <paramref name="machine"/>'s logins, now listed as
    /// <paramref name="logins"/> (M.ORCH-T2947): writes the order keys <see cref="TabOrder.Moved"/> picks, one row when the move fits
    /// between its neighbours' keys, so every node lists that machine's logins the same way. <paramref name="globalEmail"/> is
    /// <paramref name="machine"/>'s global login when this is that machine, listed by its email as every node lists it (M.ORCH-T3552).</summary>
    public static void MoveLogin(string machine, IReadOnlyList<string> logins, string moved, MeshNodeExpansion expansion, string? globalEmail = null)
    {
        var keys = logins.Select(l => l.Length > 0 ? l.ToLowerInvariant() : null).ToList();
        foreach (var (login, order) in TabOrder.Moved(keys, moved.ToLowerInvariant(), l => expansion.LoginOrder(machine, l, globalEmail)))
            expansion.SetLoginOrder(machine, login, order);
    }

    /// <summary>Runs <see cref="ReorderLoginsCommand"/> over the tree as <paramref name="slice"/> shows it (M.ORCH-T4081): the login
    /// takes its place among its machine's logins (after <c>After</c>, else before <c>Before</c>, else last) and <see cref="MoveLogin"/>
    /// shares it. False outside a mesh (<paramref name="expansion"/> null), for a machine or login the tree doesn't show, and for a
    /// neighbour that isn't another login of that machine. <paramref name="globalEmail"/> is this machine's global login.</summary>
    public static bool Reorder(SidebarSlice slice, ReorderLoginsCommand p, MeshNodeExpansion? expansion, string? globalEmail = null)
    {
        if (expansion is null) return false;
        var machine = slice.Machines.FirstOrDefault(m => p.Machine is null ? m.IsThis : m.NodeId.Equals(p.Machine, StringComparison.OrdinalIgnoreCase));
        if (machine is null) return false;
        var logins = machine.Logins.Select(l => l.Email).ToList();
        var from = logins.FindIndex(l => l.Equals(p.Login, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return false;
        var moved = logins[from];
        logins.RemoveAt(from);
        var at = logins.Count;
        if ((p.After ?? p.Before) is { } neighbour)
        {
            var index = logins.FindIndex(l => l.Equals(neighbour, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            at = p.After is null ? index : index + 1;
        }
        logins.Insert(at, moved);
        MoveLogin(machine.NodeId, logins, moved, expansion, machine.IsThis ? globalEmail : null);
        return true;
    }

    /// <summary>How a login's CLIs are listed under it (M.ORCH-T2913): the mesh-wide tab rule (<see cref="TabOrder"/>), so every
    /// repo family's CLIs (Dissertation.*, REA.*, GTFO.*) sit together, each family by start time, the same on every node.</summary>
    public static readonly IComparer<WallSession> CliOrder = Comparer<WallSession>.Create((a, b) =>
        TabOrder.Compare(new TabOrder.Place(a.Login, a.StartedUtc, a.Key, a.Repo), new TabOrder.Place(b.Login, b.StartedUtc, b.Key, b.Repo)));

    /// <summary>A login's published name and usage (M.ORCH-T2814): the figures from <paramref name="machine"/>'s own row for it when
    /// that has some, else the freshest figures any node published; with no figures anywhere, the name alone (a node publishes its
    /// name before its usage is known, M.ORCH-T3540). The name is that row's, else <paramref name="machine"/>'s, else the freshest
    /// any node published, so a login known on any node shows by its name everywhere; its plan likewise (M.ORCH-T5329), as a plan is
    /// the account's on every node; null when none published anything.</summary>
    public static MeshLogins.Usage? Published(string login, string machine, IReadOnlyList<MeshLogins.Row> rows)
    {
        if (login.Length == 0) return null;
        var mine = rows.Where(r => r.Usage is not null && r.Login.Equals(login, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => !r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).ThenBy(r => r.Usage!.AgeSeconds)
            .Select(r => r.Usage!).ToList();
        var chosen = mine.FirstOrDefault(u => u.WeeklyPercent is not null || u.FiveHourPercent is not null) ?? mine.FirstOrDefault();
        if (chosen is { DisplayName: null or "" } && mine.Select(u => u.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) is { } name)
            chosen = chosen with { DisplayName = name };
        return chosen is { Plan: null or "" } && mine.Select(u => u.Plan).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) is { } plan
            ? chosen with { Plan = plan } : chosen;
    }

    /// <summary>A login's status on its machine (M.ORCH-T3541): what that machine published for it, else signed out when its row there
    /// says so, else null (unknown: a node or schema older than <see cref="MeshLogins.StatusSchemaVersion"/>, or a CLI's login with no
    /// row there, or a roster row with no status, whose flag says nothing, M.ORCH-T3548).</summary>
    public static string? StatusOf(string login, IReadOnlyList<MeshLogins.Row> roster) =>
        roster.FirstOrDefault(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is not { } row ? null
            : row.Usage?.Status is { Length: > 0 } status ? status
            : row.SignedIn || row.IsRoster ? null : MeshLogins.StatusSignedOut;

    /// <summary>Whether a login is signed in on its machine, so its row there draws bars (M.ORCH-T3556): that machine's own row
    /// published figures for it (a node publishes them only while signed in), else that row is signed in, not a roster row and not
    /// published as signed out; a CLI's login with no row there is taken as signed in.</summary>
    public static bool SignedInThere(string login, IReadOnlyList<MeshLogins.Row> roster) =>
        roster.FirstOrDefault(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is not { } row
        || row.Usage is { WeeklyPercent: not null } or { FiveHourPercent: not null }
        || row.SignedIn && !row.IsRoster && row.Usage?.Status != MeshLogins.StatusSignedOut;

    /// <summary>Whether a login's icon carries the red lock box (M.ORCH-T3541): its node published it as locked.</summary>
    public static bool IsLocked(string? status) => status == MeshLogins.StatusLocked;

    /// <summary>Whether a login's icon is replaced by the small lock (past a cutoff) or the blocked icon (signed out).</summary>
    public static bool IsOff(string? status) => status is MeshLogins.StatusPastCutoff or MeshLogins.StatusSignedOut;

    /// <summary>A login's status icon in words, so it's never only a picture; its <paramref name="name"/> while it has no status icon.</summary>
    public static string StatusWord(string login, string? status, string name) => status switch
    {
        MeshLogins.StatusLocked => "Locked",
        MeshLogins.StatusPastCutoff => Billing.ApiKeyPerson.Is(login) ? "Disabled: its API credit is spent" : "Disabled: past its cutoff",
        MeshLogins.StatusSignedOut => Billing.ApiKeyPerson.Is(login) ? "Disabled: no key in the Vault" : "Disabled: signed out",
        _ => name,
    };

    /// <summary>Whether a login draws bars at all, by its own node's row's rule (ShowsTabUsageBars, M.ORCH-T3556): only while signed
    /// in there, and never for the API key, whose row shows money.</summary>
    public static bool ShowsBars(string login, bool signedInThere) => signedInThere && !Billing.ApiKeyPerson.Is(login);

    /// <summary>Whether a login's node published figures for it; a name published before any usage is known (M.ORCH-T3540) draws no bars.</summary>
    public static bool HasPublished(bool showsBars, MeshLogins.Usage? published) =>
        showsBars && published is { WeeklyPercent: not null } or { FiveHourPercent: not null };

    /// <summary>Whether "+ Add" is enabled: <paramref name="offered"/> there, and neither locked nor signed out (its own node's
    /// CanAddCli, M.ORCH-T3556).</summary>
    public static bool CanAdd(bool offered, string? status) => offered && status is not (MeshLogins.StatusLocked or MeshLogins.StatusSignedOut);

    /// <summary>"+ Add" dims while disabled, as its own node's leaf does (AddCliOpacity).</summary>
    public static double AddOpacity(bool canAdd) => canAdd ? 1.0 : 0.35;

    /// <summary>How another machine stands as this node sees it (M.ORCH-T2640): fine without a heartbeat row, else as
    /// <see cref="MeshPeers.Judge"/> rules from its heartbeat and whether its gateway answers.</summary>
    public static MeshPeers.Reach ReachOf(MeshPeers.Peer? peer, WallSource? source, bool selfLate) =>
        peer is null ? MeshPeers.Reach.Fine : MeshPeers.Judge(peer, source?.Online, selfLate);

    /// <summary><paramref name="sources"/> with every gateway that answered the last read but is no longer reached
    /// (<paramref name="answers"/> false, <see cref="MeshLinkWatch.Answers"/>) taken as offline and its CLIs dropped, so a lost peer
    /// greys by the rules below and none of its rows looks live or takes keys (M.ORCH-T5478).</summary>
    public static IReadOnlyList<WallSource> StillReached(IReadOnlyList<WallSource> sources, Func<string, bool> answers) =>
        [.. sources.Select(s => !s.Online || answers(s.Gateway) ? s : s with { Online = false, Problem = "its mesh link is down", Sessions = [] })];

    /// <summary>Why a machine's pane is greyed, or null: cut off from the shared database, on another protocol, lost, or its gateway
    /// not answering.</summary>
    public static string? Problem(string machine, string name, MeshPeers.Peer? peer, WallSource? source, MeshPeers.Reach reach) =>
        (reach switch
        {
            MeshPeers.Reach.CutOff => MeshPeers.CutOff(machine, peer!.LastSeenUtc),
            MeshPeers.Reach.Unsure => peer!.NeedsUpdate ? MeshCompat.NeedsUpdate(machine) : null,
            _ => peer?.Label,
        })
        ?? (reach != MeshPeers.Reach.Unsure && source is { Online: false } ? $"{name}'s gateway isn't answering: {source.Problem ?? "no answer"}" : null);

    /// <summary>What a machine's pane explains without greying it: this node can't tell how it stands, or no gateway to it is paired.</summary>
    public static string? Note(string machine, string name, WallSource? source, MeshPeers.Reach reach) =>
        reach == MeshPeers.Reach.Unsure ? MeshPeers.Unsure(machine)
            : source is null ? $"No gateway to {name} is paired here, so its CLIs can't be listed" : null;

    /// <summary>A peer CLI's status as a local tab's (<see cref="TabState"/>): asking, busy (also held by the pace gate, M.ORCH-T3515,
    /// which is still working) or idle; null while unknown.</summary>
    public static Tabs.TabState? CliStatus(string? activity) => activity switch
    {
        TermActivity.Asking => Tabs.TabState.Asking,
        TermActivity.Busy or TermActivity.Paced => Tabs.TabState.Busy,
        TermActivity.Idle => Tabs.TabState.Idle,
        _ => null,
    };

    /// <summary>Why a published usage reading is greyed ("Published 12 min ago"), or null while it's within
    /// <paramref name="staleSeconds"/> (0: never stale).</summary>
    public static string? UsageStale(MeshLogins.Usage usage, int staleSeconds) =>
        staleSeconds <= 0 || usage.AgeSeconds <= staleSeconds ? null : $"Published {Age(usage.AgeSeconds)} ago";

    /// <summary>Why a Resources reading <paramref name="ageSeconds"/> old is greyed ("Omni's Resources reading is 12 min old"), or null while
    /// it's within <paramref name="staleSeconds"/> (0: never stale).</summary>
    public static string? Stale(string name, int ageSeconds, int staleSeconds) =>
        staleSeconds <= 0 || ageSeconds <= staleSeconds ? null : $"{name}'s Resources reading is {Age(ageSeconds)} old";

    /// <summary>"12 s", "4 min", "3 h".</summary>
    public static string Age(int seconds) => seconds >= 7200 ? $"{seconds / 3600} h" : seconds >= 120 ? $"{seconds / 60} min" : $"{seconds} s";

    /// <summary>The stale-copy label every other machine's group carries once this dashboard's last good read of the mesh
    /// (<paramref name="readUtc"/>) is older than <paramref name="staleSeconds"/> (M.ORCH-T2655): "Stale: as last read at 14:02, 4 min
    /// ago". Null while fresh, before any read, or with 0 (never labelled).</summary>
    public static string? Mirror(DateTime? readUtc, DateTime nowUtc, int staleSeconds)
    {
        if (readUtc is not { } read || staleSeconds <= 0) return null;
        var age = (int)Math.Max(0, (nowUtc - read).TotalSeconds);
        return age <= staleSeconds ? null : $"Stale: as last read at {read.ToLocalTime():HH:mm}, {Age(age)} ago";
    }
}
