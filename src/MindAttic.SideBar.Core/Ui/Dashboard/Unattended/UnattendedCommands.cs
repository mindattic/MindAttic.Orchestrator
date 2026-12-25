using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard.Unattended;

/// <summary>Pause all: the master /allocate switch off, and with <paramref name="LockLogins"/> every login listed locked by hand.</summary>
public sealed record PauseAllCommand(bool LockLogins = false)
{
    public const string Name = "cmd.unattended.pauseAll";
}

/// <summary>Resume all: the master /allocate switch on, and the locks a pause all set lifted (no other lock).</summary>
public sealed record ResumeAllCommand
{
    public const string Name = "cmd.unattended.resumeAll";
}

/// <summary>Turns /allocate on or off in open CLIs, as a typed /allocate -target does: those of <paramref name="SessionIds"/>,
/// with <paramref name="Target"/> "others" every CLI but those, with "all" every one. Only a person's click sends it.</summary>
public sealed record SetAllocateCommand(IReadOnlyList<string>? SessionIds = null, string? Target = null, bool On = false)
{
    public const string Name = "cmd.allocate.set";

    public const string Others = "others";

    public const string All = "all";
}

/// <summary>A CLI's own /pacing switch (M.ORCH-T5466), the sidebar's pace mark: <paramref name="On"/> paces the CLIs of
/// <paramref name="SessionIds"/> again, off is /pacing off in each. Only a person's click sends it.</summary>
public sealed record SetPacingCommand(IReadOnlyList<string>? SessionIds = null, bool On = true)
{
    public const string Name = "cmd.pacing.set";
}

/// <summary>
/// The unattended page's bulk switches (M.ORCH-T3876): the existing master /allocate switch and login locks, applied to every
/// login at once. No cutoff, pace rule or billing changes here, and the API key is never locked or chosen (LoginLocks refuses it).
/// </summary>
public static class UnattendedCommands
{
    /// <summary>Who a pause all's locks are by, so a resume all lifts those and no other.</summary>
    public const string PausedBy = "unattended pause all";

    /// <summary>Declares and handles pause all and resume all on <paramref name="commands"/> over <paramref name="store"/> and
    /// <paramref name="model"/>'s logins; each answers whether anything changed.</summary>
    public static void Add(DashboardCommands commands, JsonStore store, UnattendedModel model, Func<Sidebar.MeshDashboardRead?>? mesh = null)
    {
        commands.Declare<PauseAllCommand, bool>(PauseAllCommand.Name, "the Unattended page's Pause all (Electron)");
        commands.Handle<PauseAllCommand, bool>(PauseAllCommand.Name, p => PauseAll(store, model.Tick(), p.LockLogins, DateTime.UtcNow));
        commands.Declare<ResumeAllCommand, bool>(ResumeAllCommand.Name, "the Unattended page's Resume all (Electron)");
        commands.Handle<ResumeAllCommand, bool>(ResumeAllCommand.Name, _ => ResumeAll(store, DateTime.UtcNow));
        commands.Declare<SetAllocateCommand, int>(SetAllocateCommand.Name, "a CLI's /allocate switch, and all or the others (/allocate -target)", AllocateProblems);
        commands.Handle<SetAllocateCommand, int>(SetAllocateCommand.Name, (p, ct) => Task.Run(async () =>
        {
            var marks = new MindAttic.SideBar.Sessions.ContextCycler().Directory;
            var slice = model.Tick();
            var here = SetAllocate(Pick(slice, p), p.On, (pid, repos) => MindAttic.SideBar.Sessions.CliMarks.SetAllocate(marks, pid, repos));
            return here + await OnPeersAsync(store, mesh?.Invoke(), ForPeers(slice, p), ct).ConfigureAwait(false);
        }, ct));
        commands.Declare<SetPacingCommand, int>(SetPacingCommand.Name, "a CLI's own /pacing switch (the sidebar's pace mark)",
            p => p.SessionIds is { Count: > 0 } ? [] : ["Name the CLIs by session."]);
        commands.Handle<SetPacingCommand, int>(SetPacingCommand.Name, p =>
        {
            var marks = new MindAttic.SideBar.Sessions.ContextCycler().Directory;
            return PacingPids(model.Tick(), p.SessionIds ?? []).Count(pid => MindAttic.SideBar.Sessions.PacingSwitch.SetOne(marks, pid, p.On));
        });
    }

    /// <summary>The process ids of this machine's CLIs among <paramref name="sessionIds"/>, one each: a CLI the unattended slice
    /// lists by its session, else a CLI opened by hand by its adopt-&lt;pid&gt; tab id (M.ORCH-T5466).</summary>
    public static IReadOnlyList<int> PacingPids(UnattendedSlice slice, IEnumerable<string> sessionIds)
    {
        var here = slice.Logins.SelectMany(l => l.Clis).Concat(slice.Unplaced).Where(c => c.Node is null).ToList();
        return [.. sessionIds.Select(id =>
                here.FirstOrDefault(c => c.SessionId.Equals(id, StringComparison.OrdinalIgnoreCase))?.Pid ?? Tabs.AdoptedClis.PidOf(id) ?? 0)
            .Where(pid => pid > 0).Distinct()];
    }

    /// <summary>A gateway to another mesh machine that turns /allocate on or off in its CLIs: how many it changed, null and why
    /// when it didn't take it.</summary>
    public interface IAllocateGateway : IDisposable
    {
        Task<(int? Changed, string Why)> SetAsync(SetAllocateCommand p, CancellationToken ct);
    }

    /// <summary>What of <paramref name="p"/> the other mesh machines are asked (M.ORCH-T4293): others and all as they are, since
    /// each covers every node's CLIs; sessions named, those not among <paramref name="slice"/>'s CLIs, which run on another
    /// machine if anywhere (the slice's CLIs of another machine among them). Null when every named session is one of this
    /// machine's.</summary>
    public static SetAllocateCommand? ForPeers(UnattendedSlice slice, SetAllocateCommand p)
    {
        if (p.Target is not null) return p;
        var here = slice.Logins.SelectMany(l => l.Clis).Concat(slice.Unplaced).Where(c => c.Node is null).Select(c => c.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var elsewhere = (p.SessionIds ?? []).Where(id => !here.Contains(id)).ToList();
        return elsewhere.Count == 0 ? null : p with { SessionIds = elsewhere };
    }

    /// <summary>Sends <paramref name="p"/> to every other member of <paramref name="mesh"/> a gateway is paired with here, all at
    /// once within the mesh's connect timeout, each through its gateway and this machine's peer key
    /// (<see cref="MindAttic.SideBar.Sessions.GatewayClient.SetAllocateOnPeerAsync"/>); how many CLIs they changed between
    /// them. A machine that doesn't take it counts none, with why logged. Nothing is sent outside a mesh or with no
    /// <paramref name="p"/>. <paramref name="gateway"/> stands in for the gateway's client in tests.</summary>
    public static async Task<int> OnPeersAsync(JsonStore store, Sidebar.MeshDashboardRead? mesh, SetAllocateCommand? p, CancellationToken ct,
        Func<GatewayRemote, IAllocateGateway>? gateway = null)
    {
        if (p is null || mesh is null) return 0;
        var settings = store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        var remotes = PeerRemotes(settings, mesh);
        if (remotes.Count == 0) return 0;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.MeshConnectTimeoutSeconds)));
        var log = OrchestratorLog.For("Unattended");
        var changed = await Task.WhenAll(remotes.Select(async remote =>
        {
            (int? Changed, string Why) answer;
            try
            {
                using var client = (gateway ?? (r => new PeerGateway(r)))(remote);
                answer = await client.SetAsync(p, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { answer = (null, ex.Message); }
            if (answer.Changed is { } n) log.Information("/allocate {Switch:l} on {Machine:l}: {Changed} changed", p.On ? "on" : "off", remote.Name, n);
            else log.Warning("/allocate {Switch:l} on {Machine:l} not set: {Why:l}", p.On ? "on" : "off", remote.Name, answer.Why);
            return answer.Changed ?? 0;
        })).ConfigureAwait(false);
        return changed.Sum();
    }

    /// <summary>The gateways paired here of <paramref name="mesh"/>'s other members.</summary>
    internal static List<GatewayRemote> PeerRemotes(OrchestratorSettings settings, Sidebar.MeshDashboardRead mesh) =>
        [.. mesh.Members.Where(m => !string.Equals(m, mesh.Machine, StringComparison.OrdinalIgnoreCase))
            .Select(m => GatewayRemotes.Find(settings.Gateway, m)).OfType<GatewayRemote>()];

    /// <summary>Applies <paramref name="p"/> to the CLIs this machine's roster lists
    /// (<see cref="MindAttic.SideBar.Sessions.CliRoster"/>), as the command does to its slice's: what this machine's gateway
    /// answers a mesh peer's <see cref="MindAttic.SideBar.Sessions.GatewayClient.AllocateRoute"/> with. How many changed.</summary>
    public static int SetAllocateHere(SetAllocateCommand p)
    {
        var clis = MindAttic.SideBar.Sessions.CliRoster.Read(MindAttic.SideBar.Sessions.CliMarks.Db())?.Clis ?? [];
        var marks = new MindAttic.SideBar.Sessions.ContextCycler().Directory;
        var slice = UnattendedSlice.Empty with { Unplaced = [.. clis.Select(c => new UnattendedCli(c.SessionId, c.Pid, c.Repo, null, c.Allocate, c.AllocateRepos, c.Idle))] };
        return SetAllocate(Pick(slice, p), p.On, (pid, repos) => MindAttic.SideBar.Sessions.CliMarks.SetAllocate(marks, pid, repos));
    }

    /// <summary>This machine's roster's CLIs as its gateway lists them to a mesh peer (GET
    /// <see cref="MindAttic.SideBar.Sessions.GatewayClient.AllocateRoute"/>, M.ORCH-T4306): the ones <see cref="SetAllocateHere"/> changes.</summary>
    public static IReadOnlyList<MindAttic.SideBar.Sessions.GatewayClient.PeerCli> ClisHere() =>
        [.. (MindAttic.SideBar.Sessions.CliRoster.Read(MindAttic.SideBar.Sessions.CliMarks.Db())?.Clis ?? [])
            .Select(c => new MindAttic.SideBar.Sessions.GatewayClient.PeerCli(c.SessionId, c.Pid, c.Repo, c.Allocate, c.AllocateRepos, c.Idle))];

    private sealed class PeerGateway(GatewayRemote remote) : IAllocateGateway
    {
        private readonly MindAttic.SideBar.Sessions.GatewayClient client = new(remote);

        public Task<(int? Changed, string Why)> SetAsync(SetAllocateCommand p, CancellationToken ct) =>
            client.SetAllocateOnPeerAsync(p.SessionIds, p.Target, p.On, ct);

        public void Dispose() => client.Dispose();
    }

    /// <summary>Turns the master /allocate switch off and, with <paramref name="lockLogins"/>, locks each of
    /// <paramref name="slice"/>'s logins not locked already.</summary>
    public static bool PauseAll(JsonStore store, UnattendedSlice slice, bool lockLogins, DateTime nowUtc)
    {
        var changed = SetAllocate(store, false);
        if (lockLogins)
            foreach (var login in slice.Logins.Where(l => l.State != UnattendedState.Locked))
                changed |= LoginLocks.Lock(store, login.Email, login.Name, LoginLocks.ReasonManual, PausedBy, null, nowUtc) is not null;
        return changed;
    }

    /// <summary>Turns the master /allocate switch on and lifts every lock a pause all set.</summary>
    public static bool ResumeAll(JsonStore store, DateTime nowUtc)
    {
        var changed = SetAllocate(store, true);
        foreach (var held in LoginLocks.Load(store).Where(l => l.By == PausedBy).ToList())
            changed |= LoginLocks.Unlock(store, held.Email, held.Name, PausedBy, nowUtc) is not null;
        return changed;
    }

    /// <summary>Why <paramref name="p"/> names no CLI: a target that isn't others or all, or neither a target nor a session.</summary>
    public static IEnumerable<string> AllocateProblems(SetAllocateCommand p)
    {
        if (p.Target is not (null or SetAllocateCommand.Others or SetAllocateCommand.All)) yield return $"Not a target: \"{p.Target}\" (others or all).";
        else if (p.Target is null && p.SessionIds is not { Count: > 0 }) yield return "Name the CLIs by session, or target others or all.";
    }

    /// <summary>The open CLIs of <paramref name="slice"/> on this machine that <paramref name="p"/> names, one per process;
    /// another machine's are its own gateway's to change (<see cref="OnPeersAsync"/>).</summary>
    public static IReadOnlyList<UnattendedCli> Pick(UnattendedSlice slice, SetAllocateCommand p)
    {
        var named = new HashSet<string>(p.SessionIds ?? [], StringComparer.OrdinalIgnoreCase);
        return [.. slice.Logins.SelectMany(l => l.Clis).Concat(slice.Unplaced).Where(c => c.Node is null).DistinctBy(c => c.Pid).Where(c => p.Target switch
        {
            SetAllocateCommand.All => true,
            SetAllocateCommand.Others => !named.Contains(c.SessionId),
            _ => named.Contains(c.SessionId),
        })];
    }

    /// <summary>The repos /allocate on leaves <paramref name="cli"/> working, as the gate's set_allocate_one counts them: the ones
    /// it has, less "*", and its own; null when its repo isn't known, so there is nothing to turn on.</summary>
    public static IReadOnlyList<string>? ReposOn(UnattendedCli cli) =>
        string.IsNullOrWhiteSpace(cli.Repo) ? null
            : IsWorkspaceRoot(cli.Repo) ? [MindAttic.SideBar.Scheduling.Allocate.AllRepos] // drills into every child repo (M.ORCH-T5592)
            : [.. cli.AllocateRepos.Where(r => r != "*" && !r.Equals(cli.Repo, StringComparison.OrdinalIgnoreCase)), cli.Repo];

    /// <summary>Whether <paramref name="repo"/> is the workspace root: the roster names a CLI there by its folder (M.ORCH-T5592).</summary>
    private static bool IsWorkspaceRoot(string repo) => repo == StatusAggregator.WorkspaceRootName
        || (MindAttic.SideBar.Term.SetupConfig.Current.Workspace is { Length: > 0 } root
            && repo.Equals(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root)), StringComparison.OrdinalIgnoreCase));

    /// <summary>Turns /allocate <paramref name="on"/> or off in each of <paramref name="clis"/> through <paramref name="set"/>
    /// (a process id and its repos, none for off); how many changed. One whose repo isn't known is not turned on, and one that
    /// is already so is left.</summary>
    public static int SetAllocate(IReadOnlyList<UnattendedCli> clis, bool on, Func<int, IReadOnlyList<string>?, bool> set)
    {
        var changed = 0;
        foreach (var cli in clis)
        {
            var repos = on ? ReposOn(cli) : null;
            if (on ? repos is null || (cli.Allocate && repos.SequenceEqual(cli.AllocateRepos, StringComparer.OrdinalIgnoreCase)) : !cli.Allocate) continue;
            if (set(cli.Pid, repos)) changed++;
        }
        return changed;
    }

    private static bool SetAllocate(JsonStore store, bool on)
    {
        if (store.TryLoadSettings(out var s) && s.Allocate == on) return false;
        store.UpdateSettings(x => x with { Allocate = on });
        return true;
    }
}
