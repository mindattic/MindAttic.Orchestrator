using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>What one pass of <see cref="NoticesFeed"/> reads (M.ORCH-T4055): every status-bar notice before dismissals and the cap,
/// and the keys of the CLIs waiting on the person.</summary>
public sealed record NoticesRead(IReadOnlyList<StatusNotice> Notices, IReadOnlyList<string> Waiting);

/// <summary>
/// The waiting and notices slices worked out in Core (M.ORCH-T4055), so UiHost publishes them with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, the CLIs asking the person, here and on every online mesh peer, go through
/// <see cref="WaitingClis.Update"/>, and the status bar's notices through <see cref="NoticesModel.Shown"/>, as WPF's waiting count and
/// notifications icon work them out. UiHost runs one over its model.
/// </summary>
public sealed class NoticesFeed(DashboardModel model, Func<LoginCardsRead, DateTime, NoticesRead?> read) : IDisposable
{
    private int started;

    /// <summary>Works both out after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>. Never throws; a read that failed keeps the last slices.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (read(cards, nowUtc) is not { } r) return;
            model.Notices.Waiting.Update(r.Waiting, nowUtc);
            model.Notices.Shown(r.Notices, Math.Clamp(cards.Settings.MaxNotices, 1, 1000));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The waiting CLIs and notices couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>This machine's notices and waiting CLIs as of the pass: the snapshot's warnings, <paramref name="model"/>'s host
    /// readout and mesh read, the stale checkouts and the waiting joins; the hosted CLIs' badges and the peers' listed sessions.</summary>
    public static Func<LoginCardsRead, DateTime, NoticesRead?> Reader(DashboardModel model) => (cards, nowUtc) =>
    {
        var mesh = model.MeshFeed;
        var notices = StatusNotices.Gather(new(cards.Snapshot.Warnings, model.HostStats.DiskHoldText, model.HostStats.DiskHoldToolTip,
            StatusNotices.MeshDownLine(mesh.DownSince), StatusNotices.MeshDownDetail(mesh.DownSince), mesh.Last?.SchemaBehind ?? "",
            StatusNotices.MeshUiOfflineLine(model.MeshUiOffline), model.HostStats.AllocatePausedText, StatusNotices.AllocatePausedDetail, "",
            RepoPushPull.ReadStale(), ReadJoins()));
        return new(notices, WaitingKeys(TermSessions.Enumerate(), TermActivity.Read(nowUtc), mesh.Last));
    };

    /// <summary>The keys of the CLIs asking the person: each running session here whose badge in <paramref name="badges"/> asks (by
    /// its id), then each running CLI an online peer's gateway in <paramref name="mesh"/> lists as asking (<c>gateway/id</c>), as WPF
    /// counts them.</summary>
    public static IReadOnlyList<string> WaitingKeys(IEnumerable<TermSessionRecord> sessions, IReadOnlyDictionary<string, TermActivityEntry> badges,
        MeshDashboardRead? mesh)
    {
        var keys = sessions.Where(s => !s.Exited && s.Id.Length > 0 && badges.GetValueOrDefault(s.Id)?.Activity == TermActivity.Asking)
            .Select(s => s.Id).ToList();
        if (mesh is null) return keys;
        var members = mesh.Members.Where(m => !string.Equals(m, mesh.Machine, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        keys.AddRange(mesh.Sources.Where(s => s.Online && members.Contains(s.Gateway)).SelectMany(s => s.Sessions)
            .Where(s => !s.IsMenu && s.State == TermSessionStates.Running && s.Activity == TermActivity.Asking)
            .Select(s => s.Key));
        return [.. keys.Distinct(StringComparer.Ordinal)];
    }

    private static IReadOnlyList<PendingJoin> ReadJoins()
    {
        if (!File.Exists(Enrolment.DefaultFile)) return [];
        try { return new Enrolment(Enrolment.DefaultFile).Waiting(DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
    }
}
