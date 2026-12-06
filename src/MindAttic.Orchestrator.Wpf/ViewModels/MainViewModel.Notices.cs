using System.ComponentModel;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One red (<paramref name="IsError"/>) or orange status-bar message in full, with what its tooltip says.</summary>
public sealed record StatusNotice(bool IsError, string Text, string Detail, string Id = "");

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
            return CapNotices(Undismissed(notices, id => MeshUi.Replica.Value(NoticeKey(id))), DashboardTimings.MaxNotices);
        }
    }

    /// <summary>The first <paramref name="max"/> of <paramref name="notices"/> (already red first); the rest are left out (M.ORCH-T3194).</summary>
    internal static List<StatusNotice> CapNotices(List<StatusNotice> notices, int max) =>
        notices.Count > max ? notices.GetRange(0, Math.Max(max, 0)) : notices;

    /// <summary>The mesh doctor's heading in the notifications window, e.g. "Mesh: 1 warning" (M.ORCH-T2731).</summary>
    internal static string MeshLine(int count, string one, string many) =>
        $"Mesh: {count.ToString(System.Globalization.CultureInfo.InvariantCulture)} {(count == 1 ? one : many)}";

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

    /// <summary>The notice's heading, e.g. "2 checkouts behind a push, left as they are".</summary>
    internal static string StaleCheckoutsLine(int count) => count == 1
        ? "1 checkout is behind a push from the mesh and was left as it is"
        : $"{count.ToString(System.Globalization.CultureInfo.InvariantCulture)} checkouts are behind a push from the mesh and were left as they are";

    /// <summary>One line per stale checkout: which, the sha it's behind on, and why it couldn't fast-forward.</summary>
    internal static string StaleCheckoutsDetail(IEnumerable<RepoPushPull.StaleCheckout> stale) =>
        string.Join(Environment.NewLine, stale.Select(s =>
            $"{s.Repo} {s.Branch} -> {s.Sha[..Math.Min(12, s.Sha.Length)]} (since {s.SinceUtc.ToLocalTime():MMM d HH:mm}): {s.Why}")) +
        Environment.NewLine + "Nothing was stashed, reset or merged. Commit or drop the local work, then pull; the next turn's pre-turn pull fast-forwards it once it can.";

    /// <summary>How many messages the icon counts, or empty when none.</summary>
    public string NoticeCountText => StatusNotices.Count is var n and > 0 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>A red message is among them: the icon shows in MaBad.</summary>
    public bool HasErrorNotice => StatusNotices.Any(n => n.IsError);

    /// <summary>Only orange messages are: the icon shows in MaWarn.</summary>
    public bool HasWarningNotice => StatusNotices.Count > 0 && !HasErrorNotice;

    /// <summary>The icon's colour: MaBad with a red message, MaWarn with only orange ones, else MaMuted.</summary>
    public System.Windows.Media.Brush NoticeBrush => HasErrorNotice ? Palette.Over : HasWarningNotice ? Palette.Waiting : Palette.Quiet;

    /// <summary>The icon's tooltip.</summary>
    public string NoticesToolTip => StatusNotices.Count switch
    {
        0 => "No problems or warnings",
        1 => "1 problem or warning: click to read it in full",
        var n => $"{n} problems and warnings: click to read them in full",
    };

    /// <summary>Every message and its detail as plain text, for the window's Copy all.</summary>
    internal static string NoticesText(IEnumerable<StatusNotice> notices) =>
        string.Join(Environment.NewLine + Environment.NewLine, notices.Select(n =>
            $"[{(n.IsError ? "Error" : "Warning")}] {n.Text}" + (n.Detail.Length > 0 ? Environment.NewLine + n.Detail : "")));

    // M.ORCH-T2953: a dismissal is shared, banner/notice-{id} holding the message dismissed, so dismissing it on one node clears it
    // on every node; it shows again once its message changes.

    /// <summary>The shared UI key a notice's dismissal is kept under.</summary>
    internal static string NoticeKey(string id) => MeshUiKeys.BannerKey("notice-" + id);

    /// <summary><paramref name="notices"/> without the ones dismissed: those whose shared row (<paramref name="dismissedOf"/>, by id)
    /// holds their message as it reads now.</summary>
    internal static List<StatusNotice> Undismissed(IEnumerable<StatusNotice> notices, Func<string, string?> dismissedOf) =>
        [.. notices.Where(n => n.Id.Length == 0 || DismissedText(dismissedOf(n.Id)) != n.Text)];

    private static string? DismissedText(string? json)
    {
        if (json is null) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<string>(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Dismisses <paramref name="notice"/> on every node, until its message changes.</summary>
    internal void DismissNotice(StatusNotice notice)
    {
        if (notice.Id.Length == 0) return;
        MeshUi.Replica.Edit(NoticeKey(notice.Id), System.Text.Json.JsonSerializer.Serialize(notice.Text));
        MeshUi.Tick();
    }

    /// <summary>Whether <paramref name="key"/> is a notice's shared dismissal.</summary>
    internal static bool IsNoticeKey(string key) => key.StartsWith(MeshUiKeys.Banner + "notice-", StringComparison.Ordinal);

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
