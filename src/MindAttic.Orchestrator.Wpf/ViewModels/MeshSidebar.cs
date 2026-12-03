using System.Windows.Input;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One CLI another mesh machine's gateway lists, under its login in the sidebar (M.ORCH-T2613); <see cref="Open"/> pops it
/// out through the peer path the Team Wall uses (TeamWall.PopOut), interactive when the grant allows it; <see cref="Stop"/> ends it
/// on that machine through its peer key (M.ORCH-T2627), after a confirm; <see cref="OpenHere"/> opens it as a tab of this dashboard,
/// streamed through the same gateway (M.ORCH-T2656).</summary>
public sealed record MeshSidebarCli(WallSession Session, ICommand? Open, ICommand? Stop = null, ICommand? OpenHere = null)
{
    public bool CanStop => Stop is not null;
    public string StopToolTip => $"End {Title} on the machine it runs on";
    public bool CanOpenHere => OpenHere is not null;
    public string OpenHereToolTip => $"Open {Title} as a tab here" + (Session.CanInteract ? "" : " (watch only)");
    public string Title => !string.IsNullOrWhiteSpace(Session.Title) ? Session.Title! : !string.IsNullOrWhiteSpace(Session.Repo) ? Session.Repo! : Session.Id;
    public string ToolTip => (Session.CanInteract ? "Open and type into " : "Watch ") + $"{Title} ({Session.State})";
}

/// <summary>One login signed in on another mesh machine, with its CLIs there. <see cref="Tab"/> is this dashboard's own tab for the
/// same login, whose usage bars it shows: a login's usage is the login's, wherever it is signed in. <see cref="Add"/> starts a CLI
/// on it there (M.ORCH-T2627), offered while it is signed in there and that machine's gateway answers; <see cref="Said"/> is the last
/// start's or stop's answer from that machine (a refusal and why), shown under the login.</summary>
public sealed record MeshSidebarLogin(string Login, MainViewModel? Tab, IReadOnlyList<MeshSidebarCli> Clis, ICommand? Add = null, string? Said = null)
{
    public string Name => Tab?.TabFaceTitle is { Length: > 0 } name ? name : Login.Length > 0 ? Login : "Unknown login";
    public bool HasUsage => Tab is not null;
    public bool CanAdd => Add is not null;
    public string AddToolTip => $"Start a CLI on {Login} on that machine";
    public string SaidText => Said ?? "";
}

/// <summary>Another mesh machine's Resources panel (M.ORCH-T2615): its drives and RAM as it last published them to
/// <c>mesh_machine_stats</c>, in the same rows the local panel shows. <see cref="Stale"/> greys it and says how old it is.</summary>
public sealed record MeshSidebarPc(MeshStats.Row Row, string? Stale)
{
    private const double Gb = 1024.0 * 1024 * 1024;
    private readonly Lazy<IReadOnlyList<DriveStatusViewModel>> drives = new(() => [.. Row.Drives.Select(d =>
        new DriveStatusViewModel(d.Letter, d.Free / Gb, d.Size > 0 ? 100.0 * (d.Size - d.Free) / d.Size : null))]);

    public IReadOnlyList<DriveStatusViewModel> Drives => drives.Value;
    public double? RamPercent => Row.RamTotal > 0 ? 100.0 * Row.RamUsed / Row.RamTotal : null;
    public double RamUsedPercent => Math.Max(0, RamPercent ?? 0);
    public System.Windows.Media.Brush RamUsedBrush => MainViewModel.BandBrush(RamPercent);
    public string RamText => RamPercent is { } p ? $"RAM {p:0}%" : "";
    public string RamToolTip => Row.RamTotal > 0 ? $"Physical RAM in use: {Row.RamUsed / Gb:0.0} of {Row.RamTotal / Gb:0.0} GB." : "RAM not reported.";
    public bool IsStale => Stale is not null;
    public double Opacity => IsStale ? 0.5 : 1.0;
    public string Why => Stale ?? "";
    internal string Key => $"{Row.RamUsed}|{Row.RamTotal}|{Stale}|" + string.Join(",", Row.Drives.Select(d => $"{d.Letter}:{d.Free}/{d.Size}"));
}

/// <summary>Another mesh machine's group in the sidebar: "Omni\Users", its signed-in logins and their CLIs, and under it
/// "Omni\Resources" when it publishes one (<see cref="Pc"/>). <see cref="Problem"/> greys it (lost, on another protocol, or its
/// gateway not answering) and says why; <see cref="Note"/> only explains. <see cref="Mirror"/> (M.ORCH-T2655) says the whole group is
/// a stale copy, and how old, once this dashboard hasn't read the mesh for a while.</summary>
public sealed record MeshSidebarMachine(string Machine, string Name, string? Problem, string? Note, IReadOnlyList<MeshSidebarLogin> Logins,
    MeshSidebarPc? Pc = null, string? Mirror = null)
{
    public bool IsMirrorStale => Mirror is not null;
    public string MirrorText => Mirror ?? "";
    public string UsersTitle => MeshSidebar.UsersTitle(Name);
    public string ResourcesTitle => MeshSidebar.ResourcesTitle(Name);
    public bool HasPc => Pc is not null;
    public bool IsDimmed => Problem is not null;
    public double Opacity => IsDimmed || IsMirrorStale ? 0.65 : 1.0;
    public string Why => Problem ?? Note ?? "";
}

/// <summary>The sidebar's per-machine grouping (M.ORCH-T2613): this machine's Users first (the dashboard's own tree), then one group
/// per other mesh machine built from <c>mesh_logins</c>, <c>mesh_members</c> and the peer gateways' session lists.</summary>
public static class MeshSidebar
{
    /// <summary>"SnowCrash\Users".</summary>
    public static string UsersTitle(string name) => name + "\\Users";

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
        var what = !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo! : !string.IsNullOrWhiteSpace(session.Title) ? session.Title! : session.Id;
        return new($"{machineName}: {what}", $"{machineName}:{what}")
        {
            Repo = what,
            Email = session.Login,
            CustomName = $"{machineName}: {what}",
        };
    }

    /// <summary>"SnowCrash\Resources".</summary>
    public static string ResourcesTitle(string name) => name + "\\Resources";

    /// <summary>This computer's name in its own casing (the DNS host name keeps it; Environment.MachineName is upper case).</summary>
    public static string HereName() => MeshMembers.HereDisplayName();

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

    /// <summary>Every mesh machine but <paramref name="here"/>, by name: the members and any machine with <c>mesh_logins</c> rows. A
    /// machine's logins are those signed in there and any its gateway lists a CLI for; a CLI with no login goes under "Unknown login".
    /// The same login may be under several machines. Each machine's <paramref name="stats"/> row, when it has one, is its Resources panel,
    /// stale once older than <paramref name="staleSeconds"/>; <paramref name="displayNames"/> are the members' own names.
    /// <para>A peer whose heartbeat is stale is lost only when its gateway doesn't answer either; it is cut off from the shared
    /// database while its gateway answers, and not marked lost at all while <paramref name="selfLate"/> (M.ORCH-T2640).</para>
    /// <para>Remote controls (M.ORCH-T2627), only on a machine whose paired gateway answers: <paramref name="add"/> (machine, login) for
    /// each login signed in there, <paramref name="stop"/> and <paramref name="openHere"/> (M.ORCH-T2656) for each CLI; <paramref name="said"/> holds each login's last answer by
    /// <see cref="SaidKey"/>.</para></summary>
    public static IReadOnlyList<MeshSidebarMachine> Remotes(string? here, string hereName, IEnumerable<string> members,
        IReadOnlyList<MeshLogins.Row> rows, IReadOnlyList<MeshPeers.Peer> peers, IReadOnlyList<WallSource> sources,
        Func<string, MainViewModel?> tabOf, Func<WallSession, ICommand?> open,
        IReadOnlyDictionary<string, string?>? displayNames = null, IReadOnlyList<MeshStats.Row>? stats = null, int staleSeconds = 0,
        Func<string, string, ICommand?>? add = null, Func<WallSession, ICommand?>? stop = null, IReadOnlyDictionary<string, string>? said = null,
        Func<WallSession, ICommand?>? openHere = null, bool selfLate = false, string? mirror = null)
    {
        var machines = members.Concat(rows.Select(r => r.Machine))
            .Where(m => !string.IsNullOrWhiteSpace(m) && (here is null || !m.Equals(here, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var list = new List<MeshSidebarMachine>();
        foreach (var machine in machines)
        {
            var name = Name(machine, here, hereName, displayNames?.FirstOrDefault(d => d.Key.Equals(machine, StringComparison.OrdinalIgnoreCase)).Value);
            var peer = peers.FirstOrDefault(p => p.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var source = sources.FirstOrDefault(s => s.Gateway.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var reach = peer is null ? MeshPeers.Reach.Fine : MeshPeers.Judge(peer, source?.Online, selfLate);
            var problem = (reach switch
                {
                    MeshPeers.Reach.CutOff => MeshPeers.CutOff(machine, peer!.LastSeenUtc),
                    MeshPeers.Reach.Unsure => peer!.NeedsUpdate ? MeshCompat.NeedsUpdate(machine) : null,
                    _ => peer?.Label,
                })
                ?? (reach != MeshPeers.Reach.Unsure && source is { Online: false } ? $"{name}'s gateway isn't answering: {source.Problem ?? "no answer"}" : null);
            var note = reach == MeshPeers.Reach.Unsure ? MeshPeers.Unsure(machine)
                : source is null ? $"No gateway to {name} is paired here, so its CLIs can't be listed" : null;
            var online = source is { Online: true };
            var sessions = online ? source!.Sessions.Where(s => !s.IsMenu).ToList() : [];
            var signedIn = rows.Where(r => r.SignedIn && r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).Select(r => r.Login).ToList();
            var logins = signedIn
                .Concat(sessions.Select(s => s.Login ?? ""))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l.Length == 0)
                .ThenBy(l => l, StringComparer.OrdinalIgnoreCase)
                .Select(login => new MeshSidebarLogin(login, login.Length == 0 ? null : tabOf(login), [.. sessions
                    .Where(s => (s.Login ?? "").Equals(login, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(s => s.StartedUtc)
                    .Select(s => new MeshSidebarCli(s, open(s), online ? stop?.Invoke(s) : null, online && s.Streamable ? openHere?.Invoke(s) : null))],
                    online && login.Length > 0 && signedIn.Contains(login, StringComparer.OrdinalIgnoreCase) ? add?.Invoke(machine, login) : null,
                    said is not null && said.TryGetValue(SaidKey(machine, login), out var line) ? line : null))
                .ToList();
            var pc = stats?.FirstOrDefault(s => s.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)) is { } stat
                ? new MeshSidebarPc(stat, Stale(name, stat.AgeSeconds, staleSeconds)) : null;
            list.Add(new(machine, name, problem, note, logins, pc, mirror));
        }
        return list;
    }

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

    /// <summary>Whether two builds of the groups show the same thing, so an unchanged read doesn't redraw the sidebar.</summary>
    public static bool Same(IReadOnlyList<MeshSidebarMachine> a, IReadOnlyList<MeshSidebarMachine> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Machine == p.Second.Machine && p.First.Name == p.Second.Name && p.First.Why == p.Second.Why
            && p.First.Mirror == p.Second.Mirror
            && p.First.Pc?.Key == p.Second.Pc?.Key
            && p.First.Logins.Count == p.Second.Logins.Count && p.First.Logins.Zip(p.Second.Logins).All(l => l.First.Login == l.Second.Login
                && ReferenceEquals(l.First.Tab, l.Second.Tab) && l.First.CanAdd == l.Second.CanAdd && l.First.Said == l.Second.Said
                && l.First.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere)).SequenceEqual(l.Second.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere)))));
}
