using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>One red (<paramref name="IsError"/>) or orange status-bar message in full, with what its tooltip says.</summary>
public sealed record StatusNotice(bool IsError, string Text, string Detail, string Id = "");

/// <summary>
/// The status bar's notifications icon (M.ORCH-T2723): the rules that turn every red and orange message into the icon's count,
/// colour, tooltip and list, and a notice's shared dismissal (M.ORCH-T2953), kept under <c>banner/notice-{id}</c> holding the
/// message dismissed, so dismissing it on one node clears it on every node until its message changes.
/// </summary>
public static class StatusNotices
{
    /// <summary>The first <paramref name="max"/> of <paramref name="notices"/> (already red first); the rest are left out (M.ORCH-T3194).</summary>
    public static List<StatusNotice> Cap(List<StatusNotice> notices, int max) =>
        notices.Count > max ? notices.GetRange(0, Math.Max(max, 0)) : notices;

    /// <summary>The mesh doctor's heading in the notifications window, e.g. "Mesh: 1 warning" (M.ORCH-T2731).</summary>
    public static string MeshLine(int count, string one, string many) =>
        $"Mesh: {count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many)}";

    /// <summary>The stale checkouts notice's heading, e.g. "2 checkouts are behind a push from the mesh..." (M.ORCH-T3356).</summary>
    public static string StaleCheckoutsLine(int count) => count == 1
        ? "1 checkout is behind a push from the mesh and was left as it is"
        : $"{count.ToString(CultureInfo.InvariantCulture)} checkouts are behind a push from the mesh and were left as they are";

    /// <summary>One line per stale checkout: which, the sha it's behind on, and why it couldn't fast-forward.</summary>
    public static string StaleCheckoutsDetail(IEnumerable<RepoPushPull.StaleCheckout> stale) =>
        string.Join(Environment.NewLine, stale.Select(s =>
            $"{s.Repo} {s.Branch} -> {s.Sha[..Math.Min(12, s.Sha.Length)]} (since {s.SinceUtc.ToLocalTime():MMM d HH:mm}): {s.Why}")) +
        Environment.NewLine + "Nothing was stashed, reset or merged. Commit or drop the local work, then pull; the next turn's pre-turn pull fast-forwards it once it can.";

    /// <summary>The orange notice for machines waiting to join the mesh on this node's code (M.ORCH-T3780): each one's machine,
    /// user, OS, address and key, and how to answer; null when none wait.</summary>
    public static StatusNotice? PendingJoins(IReadOnlyList<PendingJoin> waiting) => waiting.Count == 0 ? null : new(false,
        waiting.Count == 1 ? "1 machine is waiting to join the mesh" : $"{waiting.Count.ToString(CultureInfo.InvariantCulture)} machines are waiting to join the mesh",
        string.Join(Environment.NewLine, waiting.Select(j => $"{j.Describe()}, until {j.Expires.ToLocalTime():HH:mm}")) + Environment.NewLine +
        "Check each is yours, then run orchestrator mesh approve <key> (or --refuse). Nothing joins until you do.",
        "mesh-joins");

    /// <summary>How many messages the icon counts, or empty when none.</summary>
    public static string CountText(IReadOnlyCollection<StatusNotice> notices) =>
        notices.Count > 0 ? notices.Count.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>The icon's level: <c>error</c> with a red message, <c>warning</c> with only orange ones, else <c>none</c>.</summary>
    public static string Level(IReadOnlyCollection<StatusNotice> notices) =>
        notices.Any(n => n.IsError) ? "error" : notices.Count > 0 ? "warning" : "none";

    /// <summary>The icon's tooltip.</summary>
    public static string ToolTip(int count) => count switch
    {
        0 => "No problems or warnings",
        1 => "1 problem or warning: click to read it in full",
        var n => $"{n} problems and warnings: click to read them in full",
    };

    /// <summary>Every message and its detail as plain text, for the window's Copy all.</summary>
    public static string Text(IEnumerable<StatusNotice> notices) =>
        string.Join(Environment.NewLine + Environment.NewLine, notices.Select(n =>
            $"[{(n.IsError ? "Error" : "Warning")}] {n.Text}" + (n.Detail.Length > 0 ? Environment.NewLine + n.Detail : "")));

    /// <summary>The shared UI key a notice's dismissal is kept under.</summary>
    public static string Key(string id) => MeshUiKeys.BannerKey("notice-" + id);

    /// <summary>Whether <paramref name="key"/> is a notice's shared dismissal.</summary>
    public static bool IsKey(string key) => key.StartsWith(MeshUiKeys.Banner + "notice-", StringComparison.Ordinal);

    /// <summary><paramref name="notices"/> without the ones dismissed: those whose shared row (<paramref name="dismissedOf"/>, by id)
    /// holds their message as it reads now.</summary>
    public static List<StatusNotice> Undismissed(IEnumerable<StatusNotice> notices, Func<string, string?> dismissedOf) =>
        [.. notices.Where(n => n.Id.Length == 0 || DismissedText(dismissedOf(n.Id)) != n.Text)];

    /// <summary>The value that dismisses <paramref name="notice"/> until its message changes.</summary>
    public static string DismissedValue(StatusNotice notice) => JsonSerializer.Serialize(notice.Text);

    private static string? DismissedText(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<string>(json); }
        catch (JsonException) { return null; }
    }
}
