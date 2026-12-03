using System.Windows.Input;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One CLI another mesh machine's gateway lists, under its login in the sidebar (M.ORCH-T2613); <see cref="Open"/> pops it
/// out through the peer path the Team Wall uses (TeamWall.PopOut), interactive when the grant allows it.</summary>
public sealed record MeshSidebarCli(WallSession Session, ICommand? Open)
{
    public string Title => !string.IsNullOrWhiteSpace(Session.Title) ? Session.Title! : !string.IsNullOrWhiteSpace(Session.Repo) ? Session.Repo! : Session.Id;
    public string ToolTip => (Session.CanInteract ? "Open and type into " : "Watch ") + $"{Title} ({Session.State})";
}

/// <summary>One login signed in on another mesh machine, with its CLIs there. <see cref="Tab"/> is this dashboard's own tab for the
/// same login, whose usage bars it shows: a login's usage is the login's, wherever it is signed in.</summary>
public sealed record MeshSidebarLogin(string Login, MainViewModel? Tab, IReadOnlyList<MeshSidebarCli> Clis)
{
    public string Name => Tab?.TabFaceTitle is { Length: > 0 } name ? name : Login.Length > 0 ? Login : "Unknown login";
    public bool HasUsage => Tab is not null;
}

/// <summary>Another mesh machine's group in the sidebar: "Omni\Users", its signed-in logins and their CLIs. <see cref="Problem"/>
/// greys it (lost, on another protocol, or its gateway not answering) and says why; <see cref="Note"/> only explains.</summary>
public sealed record MeshSidebarMachine(string Machine, string Name, string? Problem, string? Note, IReadOnlyList<MeshSidebarLogin> Logins)
{
    public string UsersTitle => MeshSidebar.UsersTitle(Name);
    public bool IsDimmed => Problem is not null;
    public double Opacity => IsDimmed ? 0.65 : 1.0;
    public string Why => Problem ?? Note ?? "";
}

/// <summary>The sidebar's per-machine grouping (M.ORCH-T2613): this machine's Users first (the dashboard's own tree), then one group
/// per other mesh machine built from <c>mesh_logins</c>, <c>mesh_members</c> and the peer gateways' session lists.</summary>
public static class MeshSidebar
{
    /// <summary>"SnowCrash\Users".</summary>
    public static string UsersTitle(string name) => name + "\\Users";

    /// <summary>This computer's name in its own casing (the DNS host name keeps it; Environment.MachineName is upper case).</summary>
    public static string HereName()
    {
        try
        {
            var host = System.Net.Dns.GetHostName();
            if (!string.IsNullOrWhiteSpace(host)) return host.Split('.')[0];
        }
        catch (System.Net.Sockets.SocketException) { }
        return Environment.MachineName;
    }

    /// <summary>A mesh machine's display name: this machine's own casing for its key, a key kept in some casing as it is, and an
    /// all-lower-case key (the default mesh key) with its first letter raised.</summary>
    public static string Name(string machine, string? here, string hereName)
    {
        if (here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase)) return hereName;
        if (machine.Equals(hereName, StringComparison.OrdinalIgnoreCase)) return hereName;
        return machine.Length > 0 && machine == machine.ToLowerInvariant() ? char.ToUpperInvariant(machine[0]) + machine[1..] : machine;
    }

    /// <summary>Every mesh machine but <paramref name="here"/>, by name: the members and any machine with <c>mesh_logins</c> rows. A
    /// machine's logins are those signed in there and any its gateway lists a CLI for; a CLI with no login goes under "Unknown login".
    /// The same login may be under several machines.</summary>
    public static IReadOnlyList<MeshSidebarMachine> Remotes(string? here, string hereName, IEnumerable<string> members,
        IReadOnlyList<MeshLogins.Row> rows, IReadOnlyList<MeshPeers.Peer> peers, IReadOnlyList<WallSource> sources,
        Func<string, MainViewModel?> tabOf, Func<WallSession, ICommand?> open)
    {
        var machines = members.Concat(rows.Select(r => r.Machine))
            .Where(m => !string.IsNullOrWhiteSpace(m) && (here is null || !m.Equals(here, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var list = new List<MeshSidebarMachine>();
        foreach (var machine in machines)
        {
            var name = Name(machine, here, hereName);
            var peer = peers.FirstOrDefault(p => p.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var source = sources.FirstOrDefault(s => s.Gateway.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var problem = peer?.Label ?? (source is { Online: false } ? $"{name}'s gateway isn't answering: {source.Problem ?? "no answer"}" : null);
            var note = source is null ? $"No gateway to {name} is paired here, so its CLIs can't be listed" : null;
            var sessions = source is { Online: true } ? source.Sessions.Where(s => !s.IsMenu).ToList() : [];
            var logins = rows.Where(r => r.SignedIn && r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).Select(r => r.Login)
                .Concat(sessions.Select(s => s.Login ?? ""))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l.Length == 0)
                .ThenBy(l => l, StringComparer.OrdinalIgnoreCase)
                .Select(login => new MeshSidebarLogin(login, login.Length == 0 ? null : tabOf(login), [.. sessions
                    .Where(s => (s.Login ?? "").Equals(login, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(s => s.StartedUtc)
                    .Select(s => new MeshSidebarCli(s, open(s)))]))
                .ToList();
            list.Add(new(machine, name, problem, note, logins));
        }
        return list;
    }

    /// <summary>Whether two builds of the groups show the same thing, so an unchanged read doesn't redraw the sidebar.</summary>
    public static bool Same(IReadOnlyList<MeshSidebarMachine> a, IReadOnlyList<MeshSidebarMachine> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Machine == p.Second.Machine && p.First.Why == p.Second.Why
            && p.First.Logins.Count == p.Second.Logins.Count && p.First.Logins.Zip(p.Second.Logins).All(l => l.First.Login == l.Second.Login
                && ReferenceEquals(l.First.Tab, l.Second.Tab)
                && l.First.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State)).SequenceEqual(l.Second.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State)))));
}
