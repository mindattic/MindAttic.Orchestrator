using System.ComponentModel;
using System.IO;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using NoticeRules = MindAttic.Orchestrator.Ui.Dashboard.Notices.StatusNotices;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The status bar's notifications icon (M.ORCH-T2723): every red and orange message, which show only there since M.ORCH-T2731,
/// gathered once so the icon's count and its window's list, in full and copyable, can't disagree.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly HashSet<string> NoticeSources =
        [nameof(AllocatePausedText), nameof(TicketsLoadingText), nameof(DiskHoldText), nameof(MeshDownText), nameof(MeshSchemaText), nameof(MeshUiOfflineText), nameof(Warnings)];

    /// <summary>Every red and orange status-bar message now showing, the red ones first.</summary>
    public IReadOnlyList<StatusNotice> StatusNotices
    {
        get
        {
            var notices = new List<StatusNotice>();
            var workspace = WorkspaceProblems;
            if (workspace.Count > 0) notices.Add(new(true, WarningsText.Replace(", hover for details", ""), string.Join(Environment.NewLine, workspace), "workspace"));
            var failed = Warnings.Where(w => MeshDoctor.VerdictOf(w) == MeshDoctor.Verdict.Fail).ToList();
            if (failed.Count > 0) notices.Add(new(true, MeshLine(failed.Count, "failed check", "failed checks"), string.Join(Environment.NewLine, failed), "mesh-failed"));
            if (DiskHoldText.Length > 0) notices.Add(new(true, DiskHoldText, DiskHoldToolTip, "disk-hold"));
            if (MeshDownText.Length > 0) notices.Add(new(true, MeshDownText, MeshDownToolTip, "mesh-down"));
            if (MeshSchemaText.Length > 0) notices.Add(new(false, MeshSchemaText, "", "mesh-schema"));
            if (MeshUiOfflineText.Length > 0) notices.Add(new(false, MeshUiOfflineText, "The shared UI state (sidebar, tab names, locks, settings) can't reach the mesh's store; this dashboard keeps working on its own copy and queues each edit. Once the store answers the queued edits replay, and one another machine changed meanwhile keeps the newer value and says so.", "mesh-ui-offline"));
            if (AllocatePausedText.Length > 0) notices.Add(new(false, AllocatePausedText, AllocatePausedToolTip, "allocate-paused"));
            if (TicketsLoadingText.Length > 0) notices.Add(new(false, TicketsLoadingText, "The ticket database is slow to answer; the dashboard fills in once it does", "tickets-loading"));
            var warned = Warnings.Where(w => MeshDoctor.VerdictOf(w) == MeshDoctor.Verdict.Warn).ToList();
            if (warned.Count > 0) notices.Add(new(false, MeshLine(warned.Count, "warning", "warnings"), string.Join(Environment.NewLine, warned), "mesh-warn"));
            if (Root.staleCheckouts is { Count: > 0 } stale) notices.Add(new(false, StaleCheckoutsLine(stale.Count), StaleCheckoutsDetail(stale), "repo-stale"));
            if (NoticeRules.PendingJoins(Root.pendingJoins) is { } joins) notices.Add(joins);
            return NoticeModel.Shown(notices, DashboardTimings.MaxNotices);
        }
    }

    /// <summary>The Core notices model this dashboard's notices, toasts, waiting CLIs and inbox delegate to (M.ORCH-T3684): the
    /// <see cref="Ui.Dashboard.DashboardModel"/>'s own, which its commands act on (M.ORCH-T3785).</summary>
    internal NoticesModel NoticeModel => Root.Dashboard.Notices;

    /// <summary>The first <paramref name="max"/> of <paramref name="notices"/> (already red first); the rest are left out (M.ORCH-T3194).</summary>
    internal static List<StatusNotice> CapNotices(List<StatusNotice> notices, int max) => NoticeRules.Cap(notices, max);

    /// <summary>The mesh doctor's heading in the notifications window, e.g. "Mesh: 1 warning" (M.ORCH-T2731).</summary>
    internal static string MeshLine(int count, string one, string many) => NoticeRules.MeshLine(count, one, many);

    // M.ORCH-T3356: the checkouts here a peer's push couldn't fast-forward (dirty or diverged), as the daemon's peer pull keeps them
    // in the gateway folder's repo-stale.json; read with each refresh, off the UI thread, and gone once the checkout holds the sha.
    private volatile IReadOnlyList<RepoPushPull.StaleCheckout> staleCheckoutsRead = [];
    private IReadOnlyList<RepoPushPull.StaleCheckout> staleCheckouts = [];

    /// <summary>Reads the stale checkouts, off the UI thread.</summary>
    private void ReadStaleCheckouts() => Root.staleCheckoutsRead = RepoPushPull.ReadStale();

    /// <summary>Shows what <see cref="ReadStaleCheckouts"/> read, on every tab's icon when it changed.</summary>
    private void ApplyStaleCheckouts()
    {
        var read = Root.staleCheckoutsRead;
        if (read.SequenceEqual(Root.staleCheckouts)) return;
        Root.staleCheckouts = read;
        RaiseNoticesOnEveryTab();
    }

    // M.ORCH-T3781: the machines waiting to join the mesh on this node's codes, read with each refresh off the UI thread, each with
    // an Approve and a Refuse in the notifications window that run what orchestrator mesh approve does.
    private volatile IReadOnlyList<PendingJoin> pendingJoinsRead = [];
    private IReadOnlyList<PendingJoin> pendingJoins = [];

    /// <summary>The joins waiting on a person here now, for the notifications window's Approve and Refuse.</summary>
    internal IReadOnlyList<PendingJoin> PendingJoins => Root.pendingJoins;

    /// <summary>Reads the waiting joins, off the UI thread; none on a node that has never taken one.</summary>
    private void ReadPendingJoins()
    {
        if (!File.Exists(Enrolment.DefaultFile)) { Root.pendingJoinsRead = []; return; }
        try { Root.pendingJoinsRead = new Enrolment(Enrolment.DefaultFile).Waiting(DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { /* read again next refresh */ }
    }

    /// <summary>Shows what <see cref="ReadPendingJoins"/> read, on every tab's icon when it changed.</summary>
    private void ApplyPendingJoins()
    {
        var read = Root.pendingJoinsRead;
        if (read.Select(j => j.Id).SequenceEqual(Root.pendingJoins.Select(j => j.Id))) return;
        Root.pendingJoins = read;
        RaiseNoticesOnEveryTab();
    }

    /// <summary>Approves (<paramref name="approve"/>) or refuses <paramref name="join"/> off the UI thread, as orchestrator mesh
    /// approve does, signing for MeshNodeCertDays; the line saying how it went, and whether it was done.</summary>
    internal async Task<(bool Done, string Line)> AnswerJoinAsync(PendingJoin join, bool approve)
    {
        var (exit, line) = await Task.Run(() =>
        {
            try
            {
                var days = Store.TryLoadSettings(out var s) ? s.MeshNodeCertDays : new OrchestratorSettings().MeshNodeCertDays;
                var enrolment = new Enrolment(Enrolment.DefaultFile);
                var answer = EnrolIssuer.Answer(enrolment, join.Id, approve, TimeSpan.FromDays(days), DateTimeOffset.UtcNow);
                Root.pendingJoinsRead = enrolment.Waiting(DateTimeOffset.UtcNow);
                return answer;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
            {
                return (2, $"Couldn't answer the join: {ex.Message}");
            }
        });
        OrchestratorLog.For("Mesh").Information("Join {Key} {Answer} from the dashboard: {Result}", join.Id, approve ? "approved" : "refused", exit == 0 ? "done" : line);
        OnUiThread(ApplyPendingJoins);
        return (exit == 0, line);
    }

    /// <summary>The notice's heading, e.g. "2 checkouts behind a push, left as they are".</summary>
    internal static string StaleCheckoutsLine(int count) => NoticeRules.StaleCheckoutsLine(count);

    /// <summary>One line per stale checkout: which, the sha it's behind on, and why it couldn't fast-forward.</summary>
    internal static string StaleCheckoutsDetail(IEnumerable<RepoPushPull.StaleCheckout> stale) => NoticeRules.StaleCheckoutsDetail(stale);

    /// <summary>How many messages the icon counts, or empty when none.</summary>
    public string NoticeCountText => NoticeRules.CountText(StatusNotices);

    /// <summary>A red message is among them: the icon shows in MaBad.</summary>
    public bool HasErrorNotice => StatusNotices.Any(n => n.IsError);

    /// <summary>Only orange messages are: the icon shows in MaWarn.</summary>
    public bool HasWarningNotice => StatusNotices.Count > 0 && !HasErrorNotice;

    /// <summary>The icon's colour: MaBad with a red message, MaWarn with only orange ones, else MaMuted.</summary>
    public System.Windows.Media.Brush NoticeBrush => HasErrorNotice ? Palette.Over : HasWarningNotice ? Palette.Waiting : Palette.Quiet;

    /// <summary>The icon's tooltip.</summary>
    public string NoticesToolTip => NoticeRules.ToolTip(StatusNotices.Count);

    /// <summary>Every message and its detail as plain text, for the window's Copy all.</summary>
    internal static string NoticesText(IEnumerable<StatusNotice> notices) => NoticeRules.Text(notices);

    // M.ORCH-T2953: a dismissal is shared, banner/notice-{id} holding the message dismissed, so dismissing it on one node clears it
    // on every node; it shows again once its message changes.

    /// <summary>The shared UI key a notice's dismissal is kept under.</summary>
    internal static string NoticeKey(string id) => NoticeRules.Key(id);

    /// <summary><paramref name="notices"/> without the ones dismissed: those whose shared row (<paramref name="dismissedOf"/>, by id)
    /// holds their message as it reads now.</summary>
    internal static List<StatusNotice> Undismissed(IEnumerable<StatusNotice> notices, Func<string, string?> dismissedOf) =>
        NoticeRules.Undismissed(notices, dismissedOf);

    /// <summary>Dismisses <paramref name="notice"/> on every node, until its message changes.</summary>
    internal void DismissNotice(StatusNotice notice)
    {
        if (notice.Id.Length > 0) RunCommand(NoticesContract.Dismiss, new DismissNotice(notice.Id, notice.Text));
    }

    /// <summary>Whether <paramref name="key"/> is a notice's shared dismissal.</summary>
    internal static bool IsNoticeKey(string key) => NoticeRules.IsKey(key);

    /// <summary>A dismissal changed, here or on a peer: every tab's icon and list read the notices again.</summary>
    private void RaiseNoticesOnEveryTab() => OnUiThread(() =>
    {
        foreach (var t in Root.loginTabs) t.RaiseNotices();
        Root.RaiseNotices();
    });

    private void OnNoticeSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not { } name || !NoticeSources.Contains(name)) return;
        RaiseNotices();
    }

    private void RaiseNotices()
    {
        Raise(nameof(StatusNotices));
        Raise(nameof(NoticeCountText));
        Raise(nameof(HasErrorNotice));
        Raise(nameof(HasWarningNotice));
        Raise(nameof(NoticeBrush));
        Raise(nameof(NoticesToolTip));
    }
}
