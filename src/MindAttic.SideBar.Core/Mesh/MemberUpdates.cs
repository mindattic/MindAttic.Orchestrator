using System.ComponentModel;
using System.Diagnostics;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>An update waiting for the keeper of this machine (M.ORCH-T5007): <paramref name="App"/>'s signed <paramref name="Version"/>
/// at <paramref name="Commit"/>, signed on <paramref name="From"/>, over the version installed here.</summary>
public sealed record MemberUpdate(string App, string Version, string Commit, string From, string? Installed, bool Installing, string? Problem);

/// <summary>
/// A member's own machine updates only when its keeper says so (M.ORCH-T5007, docs/MESH_ARCHITECTURE.md section l). The owner's deploy
/// signs a notice of each version (<see cref="UpdateNotices"/>); here the keeper sees it and accepts or declines it. What they accept is
/// an app, a version and a full commit, and <see cref="Begin"/> checks all three against the signed notice once more, in the process that
/// installs, before it starts. That install is <c>orchestrator node update --accepted</c>, which builds exactly that commit after checking
/// that it is on origin/main. A newer notice makes an older accept void, so the keeper is asked again. Declining changes nothing here: the
/// machine keeps its version, watching only once that is behind the mesh's protocol (<see cref="MeshCompat"/>).
/// Only this machine's own windows, CLI and daemon come here; no gateway route or link method does.
/// </summary>
/// <param name="ownership">Whose machine this is; anything but a known keeper offers and installs nothing.</param>
/// <param name="notices">The signed notices; null when this node has no mesh.</param>
/// <param name="installed">The build of an app installed here; null when it isn't.</param>
/// <param name="contains">Whether an app's commit (second) has another (third) in its history; null when git can't say.</param>
/// <param name="stateFile">Where the keeper's answers and the installs running are kept.</param>
/// <param name="running">Whether the install with this process id still runs.</param>
public sealed class MemberUpdates(Func<NodeOwnership> ownership, Func<UpdateNotices?> notices, Func<string, MeshBuildReport.Sidecar?> installed,
    Func<string, string, string, bool?> contains, string stateFile, Func<int, bool>? running = null)
{
    /// <summary>The last answer and install of each app.</summary>
    internal sealed record State(IReadOnlyDictionary<string, string> Declined, IReadOnlyDictionary<string, Attempt> Attempts)
    {
        internal static readonly State None = new(new Dictionary<string, string>(), new Dictionary<string, Attempt>());

        internal State Decline(string app, string commit) => this with { Declined = new Dictionary<string, string>(Declined) { [app] = commit } };

        internal State With(string app, Attempt attempt) => this with { Attempts = new Dictionary<string, Attempt>(Attempts) { [app] = attempt } };

        internal State Without(string app) => this with { Attempts = Attempts.Where(a => a.Key != app).ToDictionary() };
    }

    /// <summary>An install of <paramref name="Commit"/>: its process id (0 before it has one) and why it stopped, once it has.</summary>
    internal sealed record Attempt(string Commit, int Pid, string? Problem = null);

    /// <summary>The apps' names as a person reads them.</summary>
    public static string Name(string app) => app == Platform.SideBarNames.Repo ? "SideBar" : app.Replace("MindAttic.", "", StringComparison.Ordinal);

    private static readonly Lazy<MemberUpdates> here = new(() =>
    {
        var held = new Lazy<UpdateNotices?>(UpdateNotices.Here);
        var history = new System.Collections.Concurrent.ConcurrentDictionary<(string, string, string), bool?>();
        return new(NodeOwnership.Here, () => held.Value,
            app => MeshBuildReport.ReadSidecar(Path.Combine(SetupConfig.Current.ReleaseFolder, MeshBuildReport.InstallFolder(app))),
            (app, commit, ancestor) => history.GetOrAdd((app, commit, ancestor), key => Contains(key.Item1, key.Item2, key.Item3)),
            Path.Combine(NodeKeys.Dir, "member-updates.json"));
    });

    /// <summary>This machine's.</summary>
    public static MemberUpdates Here => here.Value;

    /// <summary>What waits for the keeper at <paramref name="now"/>: each app whose notice names a version newer than the one installed
    /// that they haven't declined. Nothing on the owner's own machines, nor on one that can't say whose it is.</summary>
    public IReadOnlyList<MemberUpdate> Pending(DateTimeOffset now)
    {
        if (!Kept() || notices() is not { } held) return [];
        var state = Read();
        var pending = new List<MemberUpdate>();
        foreach (var signed in held.Holding(now))
        {
            var notice = signed.Read()!;
            if (installed(notice.App) is not { } build || !IsNewer(notice, build)) continue;
            if (state.Declined.GetValueOrDefault(notice.App) == notice.Commit) continue;
            var attempt = state.Attempts.GetValueOrDefault(notice.App);
            var installing = attempt is not null && Runs(attempt);
            var problem = attempt is null || attempt.Commit != notice.Commit || installing ? null : attempt.Problem ?? "The last update stopped before it finished.";
            pending.Add(new(notice.App, notice.Version, notice.Commit, signed.SignedBy(), build.Version ?? Short(build.Commit), installing, problem));
        }
        return pending;
    }

    /// <summary>Why <paramref name="version"/> of <paramref name="app"/> at <paramref name="commit"/> can't be installed here as the
    /// keeper's choice at <paramref name="now"/>, or null when it is exactly what the owner's signed notice still offers.</summary>
    public string? Refusal(string app, string version, string commit, DateTimeOffset now)
    {
        var owned = ownership();
        if (owned.OwnersOwn) return "This is the owner's own machine: it updates with mesh deploy, not by a keeper's answer.";
        if (!Kept(owned)) return "This machine's mesh certificate doesn't say whose machine it is, so nobody can accept an update for it.";
        if (notices()?.For(app, now) is not { } held) return $"No signed notice offers an update of {Name(app)}, so there is nothing to accept.";
        if (held.Notice.Version != version || held.Notice.Commit != commit) return $"{Name(app)} {held.Notice.Version} is out since; look at it and answer again.";
        if (installed(app) is not { } build) return $"{Name(app)} isn't installed here.";
        return IsNewer(held.Notice, build) ? null : $"{Name(app)} here is already at {version} or past it.";
    }

    /// <summary>The keeper's yes to what they saw: checks it (<see cref="Refusal"/>) and has <paramref name="start"/> start the install,
    /// which returns its process id. Null when it started, else why not.</summary>
    public string? Accept(string app, string version, string commit, DateTimeOffset now, Func<string, string, string, int> start)
    {
        if (Refusal(app, version, commit, now) is { } refused) return refused;
        if (Read().Attempts.GetValueOrDefault(app) is { } last && Runs(last)) return $"{Name(app)} is being updated already.";
        try
        {
            // Written before the start, so the install's own word (Begin, End) is never overwritten by this one.
            Update(s => s.With(app, new(commit, 0)));
            var pid = start(app, version, commit);
            Update(s => s.Attempts.GetValueOrDefault(app) is { Pid: 0, Problem: null } a && a.Commit == commit ? s.With(app, a with { Pid = pid }) : s);
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            var problem = $"The update didn't start: {ex.Message}";
            End(app, commit, problem);
            return problem;
        }
    }

    /// <summary>The keeper's no to this commit of <paramref name="app"/>: it isn't offered again, a later one is. Nothing else changes.
    /// Null when kept, else why not.</summary>
    public string? Decline(string app, string version, string commit, DateTimeOffset now)
    {
        if (!Kept()) return "This isn't a member's own machine.";
        if (notices()?.For(app, now) is not { } held || held.Notice.Version != version || held.Notice.Commit != commit) return null;
        try
        {
            Update(s => s.Decline(app, commit));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Your answer couldn't be saved: {ex.Message}"; }
    }

    /// <summary>The installing process <paramref name="pid"/> asks right before it installs: why it mustn't, checked afresh and with no
    /// other install of <paramref name="app"/> running, or null, and then it is the one that does.</summary>
    public string? Begin(string app, string version, string commit, int pid, DateTimeOffset now)
    {
        if (Refusal(app, version, commit, now) is { } refused) return refused;
        string? busy = null;
        try
        {
            Update(s =>
            {
                if (s.Attempts.GetValueOrDefault(app) is { } other && other.Pid != pid && Runs(other)) { busy = $"{Name(app)} is being updated already."; return null; }
                return s.With(app, new(commit, pid));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"The update can't be recorded here: {ex.Message}"; }
        return busy;
    }

    /// <summary>The install ended: <paramref name="problem"/> says why it stopped, null when it is in.</summary>
    public void End(string app, string commit, string? problem)
    {
        try { Update(s => problem is null ? s.Without(app) : s.With(app, new(commit, 0, problem))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OrchestratorLog.For("Mesh").Warning(ex, "How the update of {App} ended couldn't be recorded", app);
        }
    }

    /// <summary>Under <c>MemberAutoUpdate</c>, starts the first update waiting that hasn't been tried, the same way the keeper's yes does;
    /// a declined one never comes up and a failed one waits for the keeper. The line to log, or null.</summary>
    public string? Auto(DateTimeOffset now, Func<string, string, string, int> start)
    {
        var pending = Pending(now);
        if (pending.Any(p => p.Installing) || pending.FirstOrDefault(p => p.Problem is null) is not { } next) return null;
        return Accept(next.App, next.Version, next.Commit, now, start) is { } problem
            ? $"mesh: {next.App} {next.Version} from {next.From} not installed: {problem}"
            : $"mesh: installing {next.App} {next.Version} ({Short(next.Commit)}) from {next.From}, under MemberAutoUpdate";
    }

    /// <summary>Starts the install outside this process's job, since the deploy restarts SideBar and the daemon: in a window of its own, so
    /// its progress shows, or with none for <paramref name="hidden"/>. Its process id.</summary>
    public static int Start(string app, string version, string commit, bool hidden)
    {
        var exe = SetupConfig.Current.OrchestratorCli;
        if (!File.Exists(exe)) throw new InvalidOperationException($"there is no {exe}");
        return Breakaway.Start(Breakaway.CommandLine(exe, Arguments(app, version, commit)), null, hidden ? BreakawayConsole.NoWindow : BreakawayConsole.Inherit).Pid;
    }

    /// <summary>The orchestrator arguments that install what the keeper accepted.</summary>
    internal static string[] Arguments(string app, string version, string commit) =>
        ["node", "update", "--app", app, "--commit", commit, "--accepted", version];

    private bool Kept() => Kept(ownership());

    private static bool Kept(NodeOwnership owned) => owned is { Known: true, Keeper: not null };

    /// <summary>Not the commit installed, nor one the installed build already has: a notice never takes a machine back.</summary>
    private bool IsNewer(UpdateNotice notice, MeshBuildReport.Sidecar build) =>
        !string.Equals(build.Commit, notice.Commit, StringComparison.OrdinalIgnoreCase) && contains(notice.App, build.Commit, notice.Commit) != true;

    private bool Runs(Attempt attempt) => attempt is { Pid: > 0, Problem: null } && (running ?? IsRunning)(attempt.Pid);

    /// <summary>The process ids are the CLI's own, so one Windows gave to another program since doesn't count.</summary>
    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.ProcessName.Equals(Platform.SideBarNames.Cli, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private State Read() => MeshStateFile.Read<State>(stateFile) is { Declined: not null, Attempts: not null } state ? state : State.None;

    private void Update(Func<State, State?> change) =>
        MeshStateFile.Update<State>(stateFile, s => change(s is { Declined: not null, Attempts: not null } ? s : State.None));

    private static bool? Contains(string app, string commit, string ancestor)
    {
        var checkout = MeshBuildReport.Checkout(SetupConfig.Current.Workspace, app);
        try
        {
            return ProcessRunner.Default.Run("git", ["-C", checkout, "merge-base", "--is-ancestor", ancestor, commit], TimeSpan.FromSeconds(10)) switch
            {
                { TimedOut: true } => null,
                { ExitCode: 0 } => true,
                { ExitCode: 1 } => false,
                _ => null,
            };
        }
        catch (Win32Exception) { return null; }
    }

    private static string Short(string commit) => commit[..Math.Min(8, commit.Length)];
}
