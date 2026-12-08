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
