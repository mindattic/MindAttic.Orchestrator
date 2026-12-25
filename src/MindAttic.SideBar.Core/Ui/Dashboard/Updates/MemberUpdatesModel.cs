using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Updates;

/// <summary>An update prompt's Update now: exactly what it showed.</summary>
public sealed record AcceptUpdateCommand(string App, string Version, string Commit)
{
    public const string Name = "cmd.update.accept";
}

/// <summary>An update prompt's Not now.</summary>
public sealed record DeclineUpdateCommand(string App, string Version, string Commit)
{
    public const string Name = "cmd.update.decline";
}

/// <summary>
/// The updates waiting for the keeper of this machine (M.ORCH-T5007), as UiHost publishes them at memberUpdates: what
/// <see cref="MemberUpdates.Pending"/> says, read as a <see cref="BackgroundPoll"/> while something listens and again after an answer.
/// Empty on the owner's own machines.
/// </summary>
public sealed class MemberUpdatesModel(MemberUpdates? updates = null) : IUiSliceSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, MemberUpdatesModel> Owned = [];

    /// <summary><paramref name="model"/>'s one update model; made on first use.</summary>
    public static MemberUpdatesModel For(DashboardModel model) => Owned.GetValue(model, _ => new());

    private readonly MemberUpdates updates = updates ?? MemberUpdates.Here;
    private readonly Lock gate = new();
    private MemberUpdatesSlice current = new([]);
    private Action? changed;
    private BackgroundPoll? poll;

    /// <summary>The slice as last read.</summary>
    public MemberUpdatesSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => OrchestratorStatePaths.MemberUpdates;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after the slice changed; the first listener starts the reads and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                poll ??= new(() => Tick());
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                poll?.Dispose();
                poll = null;
            }
        }
    }

    /// <summary>Reads what is waiting and raises <see cref="Changed"/> when it differs. Never throws; a read that failed keeps the last
    /// slice.</summary>
    public MemberUpdatesSlice Tick()
    {
        try
        {
            var next = Of(updates.Pending(DateTimeOffset.UtcNow));
            var last = Interlocked.Exchange(ref current, next);
            if (!last.Updates.SequenceEqual(next.Updates)) changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The updates waiting for this machine's keeper couldn't be read");
        }
        return Current;
    }

    /// <summary>The slice listing <paramref name="pending"/>.</summary>
    public static MemberUpdatesSlice Of(IEnumerable<MemberUpdate> pending) =>
        new([.. pending.Select(p => new MemberUpdateRow(p.App, MemberUpdates.Name(p.App), p.Version, p.Commit, p.From, p.Installed, p.Installing, p.Problem))]);

    /// <summary>Declares and handles accept and decline on <paramref name="commands"/>.</summary>
    internal void Add(DashboardCommands commands)
    {
        commands.Declare<AcceptUpdateCommand, string?>(AcceptUpdateCommand.Name, "an update prompt's Update now (M.ORCH-T5007)", p => Named(p.App, p.Version, p.Commit));
        commands.Handle<AcceptUpdateCommand, string?>(AcceptUpdateCommand.Name, (p, ct) => Task.Run(() =>
        {
            var problem = updates.Accept(p.App, p.Version, p.Commit, DateTimeOffset.UtcNow, (app, version, commit) => MemberUpdates.Start(app, version, commit, hidden: false));
            OrchestratorLog.For("Dashboard").Information("Update of {App} to {Version} ({Commit}) accepted: {Outcome}", p.App, p.Version, p.Commit, problem ?? "started");
            Tick();
            return problem;
        }, ct));
        commands.Declare<DeclineUpdateCommand, string?>(DeclineUpdateCommand.Name, "an update prompt's Not now (M.ORCH-T5007)", p => Named(p.App, p.Version, p.Commit));
        commands.Handle<DeclineUpdateCommand, string?>(DeclineUpdateCommand.Name, (p, ct) => Task.Run(() =>
        {
            var problem = updates.Decline(p.App, p.Version, p.Commit, DateTimeOffset.UtcNow);
            Tick();
            return problem;
        }, ct));
    }

    private static IEnumerable<string> Named(string app, string version, string commit) =>
        string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(commit) ? ["Name the app, its version and its commit."] : [];
}
