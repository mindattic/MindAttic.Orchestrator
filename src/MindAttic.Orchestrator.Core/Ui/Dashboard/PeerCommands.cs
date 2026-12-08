using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Another mesh machine's + Add: starts a CLI in <paramref name="Repo"/> on <paramref name="Login"/> on
/// <paramref name="Machine"/> (M.ORCH-T4061).</summary>
public sealed record StartOnPeerCommand(string Machine, string Login, string Repo, string? Prompt = null)
{
    public const string Name = "cmd.mesh.startOnPeer";
}

/// <summary>Another mesh machine's CLI Stop: ends session <paramref name="SessionId"/> on gateway <paramref name="Gateway"/>'s
/// machine (M.ORCH-T4061).</summary>
public sealed record StopOnPeerCommand(string Gateway, string SessionId)
{
    public const string Name = "cmd.mesh.stopOnPeer";
}

/// <summary>Another mesh machine's CLI row: opens session <paramref name="SessionId"/> on gateway <paramref name="Gateway"/>'s
/// machine as a tab here (M.ORCH-T4077).</summary>
public sealed record OpenPeerTabCommand(string Gateway, string SessionId)
{
    public const string Name = "cmd.mesh.openPeerTab";
}

/// <summary>
/// Starting and stopping CLIs on another mesh machine without WPF (M.ORCH-T4061), as WPF's MainViewModel.Mesh does: through that
/// machine's gateway and this machine's peer key (<see cref="GatewayClient.StartOnPeerAsync"/>, <see cref="GatewayClient.StopOnPeerAsync"/>);
/// the machine runs its own checks. "Starting…" or "Stopping…", then its answer (<see cref="SidebarRules.SaidLine"/>), stays under
/// the login in <see cref="MeshFeed.Said"/> by <see cref="SidebarRules.SaidKey"/>, and a mesh read follows so the sidebar shows it.
/// </summary>
public static class PeerCommands
{
    /// <summary>A gateway to another machine that starts and stops its CLIs.</summary>
    public interface IPeerGateway : IDisposable
    {
        Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct);
        Task<PeerStart> StopAsync(string sessionId, CancellationToken ct);
    }

    /// <summary>Handles <see cref="StartOnPeerCommand"/> and <see cref="StopOnPeerCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<StartOnPeerCommand, bool>(StartOnPeerCommand.Name, "another machine's + Add (MainViewModel.StartOnPeerAsync)",
            p => string.IsNullOrWhiteSpace(p.Machine) || string.IsNullOrWhiteSpace(p.Login) || string.IsNullOrWhiteSpace(p.Repo)
                ? ["Name the machine, the login and the repo."] : []);
        commands.Handle<StartOnPeerCommand, bool>(StartOnPeerCommand.Name, (p, ct) => StartAsync(model, p, ct));
        commands.Declare<StopOnPeerCommand, bool>(StopOnPeerCommand.Name, "another machine's CLI Stop (MainViewModel.StopOnPeerAsync)",
            p => string.IsNullOrWhiteSpace(p.Gateway) || string.IsNullOrWhiteSpace(p.SessionId) ? ["Name the gateway and the session."] : []);
        commands.Handle<StopOnPeerCommand, bool>(StopOnPeerCommand.Name, (p, ct) => StopAsync(model, p, ct));
        commands.Declare<OpenPeerTabCommand, bool>(OpenPeerTabCommand.Name, "another machine's CLI row (MainViewModel.OpenPeerTab)",
            p => string.IsNullOrWhiteSpace(p.Gateway) || string.IsNullOrWhiteSpace(p.SessionId) ? ["Name the gateway and the session."] : []);
        commands.Handle<OpenPeerTabCommand, bool>(OpenPeerTabCommand.Name, p => Open(model, p));
    }

    /// <summary>Opens <paramref name="p"/>'s CLI as a tab here (M.ORCH-T4077), as WPF's OpenPeerTab does: a tab with the id the
    /// sidebar gives its row ("gateway/session"), named "Omni: Repo", under the login it runs on there, its
    /// <see cref="Tabs.TabEntry.Node"/> the gateway. It stays in <see cref="Tabs.TabsModel.Peers"/> while that gateway lists the CLI.
    /// False when the last mesh read (<paramref name="sources"/> in tests) doesn't list the session, or no gateway to its machine
    /// is paired here, which the sidebar says under the login.</summary>
    public static bool Open(DashboardModel model, OpenPeerTabCommand p, IReadOnlyList<WallSource>? sources = null)
    {
        var read = model.MeshFeed.Last;
        var session = (sources ?? read?.Sources ?? [])
            .Where(s => string.Equals(s.Gateway, p.Gateway, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Sessions).FirstOrDefault(s => string.Equals(s.Id, p.SessionId, StringComparison.Ordinal));
        if (session is null)
        {
            OrchestratorLog.For("Dashboard").Warning("Open {Session:l} on {Machine:l} here: the last mesh read doesn't list it", p.SessionId, p.Gateway);
            return false;
        }
        var machine = SidebarRules.Name(session.Gateway, read?.Machine, "",
            read?.DisplayNames.TryGetValue(session.Gateway, out var display) == true ? display : null);
        var request = SidebarRules.TabRequest(session, machine);
        if (GatewayRemotes.Find(model.Store.LoadSettings().Gateway, session.Gateway) is null)
        {
            model.MeshFeed.Said[SidebarRules.SaidKey(session.Gateway, session.Login ?? "")] =
                $"Couldn't open {session.Repo ?? session.Id} here: no gateway to {machine} is paired here.";
            _ = Task.Run(model.MeshFeed.Tick);
            return false;
        }
        Put(model, session, request);
        return true;
    }

    private static void Put(DashboardModel model, WallSession session, PaneRequest request)
    {
        var login = session.Login ?? "";
        var tab = new Tabs.TabEntry(session.Key, Tabs.TabKind.Terminal, request.CustomName ?? session.Key, Tabs.TabState.Idle, null, "",
            Node: session.Gateway, Repo: request.Repo);
        model.Tabs.Peers.Open(login, tab);
        model.Tabs.Put(login, tab);
    }

    /// <summary>Opens every running CLI the other mesh machines' gateways list in <paramref name="read"/> as a tab here, unasked
    /// (M.ORCH-T4181), as WPF's MirrorPeerTabs does: while <see cref="MeshDashboardRead.MirrorTabs"/> is on, each one of a member
    /// that answers and isn't lost gets the tab <see cref="Open"/> gives it, unless it has one or was closed here
    /// (<see cref="Tabs.PeerTabSet.WasClosed"/>). One closed here opens again once the person opens it, or once its machine left
    /// the mesh, is lost or answers without it. Returns how many it opened.</summary>
    public static int Mirror(DashboardModel model, MeshDashboardRead read)
    {
        var members = read.Members.Where(m => !string.Equals(m, read.Machine, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var online = read.Sources.Where(s => s.Online).Select(s => s.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paired = read.Sources.Select(s => s.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = read.Peers.Where(p => Mesh.MeshPeers.Judge(p, paired.Contains(p.Machine) ? online.Contains(p.Machine) : null, read.SelfLate) == Mesh.MeshPeers.Reach.Lost)
            .Select(p => p.Machine).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var live = read.Sources.Where(s => s.Online && members.Contains(s.Gateway) && !lost.Contains(s.Gateway))
            .SelectMany(s => s.Sessions).Where(s => !s.IsMenu && s.State == Term.TermSessionStates.Running).ToList();
        var liveKeys = live.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var peers = model.Tabs.Peers;
        peers.Reopen((key, gateway) => !members.Contains(gateway) || lost.Contains(gateway) || (online.Contains(gateway) && !liveKeys.Contains(key)));
        if (!read.MirrorTabs) return 0;
        var opened = 0;
        foreach (var session in live)
        {
            if (peers.WasClosed(session.Key) || model.Tabs.Get(session.Key) is not null) continue;
            var machine = SidebarRules.Name(session.Gateway, read.Machine, "", read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null);
            Put(model, session, SidebarRules.TabRequest(session, machine));
            opened++;
        }
        return opened;
    }

    /// <summary>Starts <paramref name="p"/>'s CLI on its machine; false when no gateway to it is paired here or the machine refused.
    /// <paramref name="gateway"/> stands in for the gateway's client in tests.</summary>
    public static async Task<bool> StartAsync(DashboardModel model, StartOnPeerCommand p, CancellationToken ct, Func<GatewayRemote, IPeerGateway>? gateway = null)
    {
        var prompt = string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt;
        var answer = await OnPeerAsync(model, p.Machine, p.Login, false, p.Repo, (g, c) => g.StartAsync(p.Repo, p.Login, prompt, c), gateway, ct).ConfigureAwait(false);
        return answer.ExitCode == 0;
    }

    /// <summary>Stops <paramref name="p"/>'s session on its machine, its login and name from the last mesh read; false when no gateway
    /// to it is paired here or the machine refused.</summary>
    public static async Task<bool> StopAsync(DashboardModel model, StopOnPeerCommand p, CancellationToken ct, Func<GatewayRemote, IPeerGateway>? gateway = null)
    {
        var session = model.MeshFeed.Last?.Sources
            .Where(s => string.Equals(s.Gateway, p.Gateway, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Sessions).FirstOrDefault(s => string.Equals(s.Id, p.SessionId, StringComparison.Ordinal));
        var what = !string.IsNullOrWhiteSpace(session?.Title) ? session.Title! : session?.Repo ?? p.SessionId;
        var answer = await OnPeerAsync(model, p.Gateway, session?.Login ?? "", true, what, (g, c) => g.StopAsync(p.SessionId, c), gateway, ct).ConfigureAwait(false);
        return answer.ExitCode == 0;
    }

    /// <summary>Puts <paramref name="answer"/> to a start or stop of <paramref name="what"/> under <paramref name="login"/> on
    /// <paramref name="machine"/> in the sidebar, and reads the mesh again so it shows.</summary>
    public static void Say(DashboardModel model, string machine, string login, bool stop, string what, PeerStart answer)
    {
        model.MeshFeed.Said[SidebarRules.SaidKey(machine, login)] = SidebarRules.SaidLine(stop, what, answer.ExitCode, answer.Output);
        _ = Task.Run(model.MeshFeed.Tick);
    }

    private static async Task<PeerStart> OnPeerAsync(DashboardModel model, string machine, string login, bool stop, string what,
        Func<IPeerGateway, CancellationToken, Task<PeerStart>> call, Func<GatewayRemote, IPeerGateway>? gateway, CancellationToken ct)
    {
        model.MeshFeed.Said[SidebarRules.SaidKey(machine, login)] = (stop ? "Stopping " : "Starting ") + what + "...";
        PeerStart answer;
        try
        {
            if (GatewayRemotes.Find(model.Store.LoadSettings().Gateway, machine) is not { } remote)
                answer = new(1, $"no gateway to {machine} is paired here");
            else
            {
                using var client = (gateway ?? (r => new PeerGateway(model, r)))(remote);
                answer = await call(client, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { answer = new(1, ex.Message); }
        var log = OrchestratorLog.For("Dashboard");
        if (answer.ExitCode == 0) log.Information("{Action:l} {What:l} on {Machine:l}", stop ? "Stopped" : "Started", what, machine);
        else log.Warning("{What:l} on {Machine:l} not {Action:l}: {Why:l}", what, machine, stop ? "stopped" : "started", answer.Output);
        Say(model, machine, login, stop, what, answer);
        return answer;
    }

    private sealed class PeerGateway(DashboardModel model, GatewayRemote remote) : IPeerGateway
    {
        private readonly GatewayClient client = new(remote, () => GatewayRemotes.Find(model.Store.LoadSettings().Gateway, remote.Name),
            () => Mesh.MeshJoin.NoteRefused(model.Store, remote.Name));

        public Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct) => client.StartOnPeerAsync(repo, login, prompt, ct);

        public async Task<PeerStart> StopAsync(string sessionId, CancellationToken ct)
        {
            var (exit, output) = await client.StopOnPeerAsync(sessionId, ct).ConfigureAwait(false);
            return new(exit, output);
        }

        public void Dispose() => client.Dispose();
    }
}
