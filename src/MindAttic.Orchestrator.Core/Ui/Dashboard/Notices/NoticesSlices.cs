using System.Globalization;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>The notices slice: every red and orange status-bar message not dismissed, red first and capped, and the icon's
/// count, level (<c>error</c>, <c>warning</c> or <c>none</c>) and tooltip.</summary>
public sealed record NoticesSlice(IReadOnlyList<StatusNotice> Notices, string CountText, string Level, string ToolTip)
{
    /// <summary>The slice for <paramref name="notices"/>, already undismissed and capped.</summary>
    public static NoticesSlice Of(IReadOnlyList<StatusNotice> notices) =>
        new(notices, StatusNotices.CountText(notices), StatusNotices.Level(notices), StatusNotices.ToolTip(notices.Count));
}

/// <summary>One toast in the notifications slice: its shared id and row.</summary>
public sealed record ToastItem(string Id, ToastRow Row);

/// <summary>The notifications slice: the shared toasts alive, newest first, with the menu bar button's badge and the list's title.</summary>
public sealed record NotificationsSlice(IReadOnlyList<ToastItem> Toasts, string Badge, string Title)
{
    /// <summary>The slice for <paramref name="toasts"/>, newest first.</summary>
    public static NotificationsSlice Of(IReadOnlyList<ToastItem> toasts) =>
        new(toasts, NoticeBadges.Badge(toasts.Count), NoticeBadges.NotificationsTitle(toasts.Count));
}

/// <summary>The inbox slice: everything waiting on the owner, most pressing kind first, with the Inbox button's badge, tooltip
/// and the list's title.</summary>
public sealed record InboxSlice(IReadOnlyList<InboxRow> Rows, string Badge, string ToolTip, string Title)
{
    /// <summary>The slice for <paramref name="rows"/>.</summary>
    public static InboxSlice Of(IReadOnlyList<InboxRow> rows) =>
        new(rows, NoticeBadges.Badge(rows.Count), NoticeBadges.InboxLine(rows.Count), NoticeBadges.InboxTitle(rows.Count));
}

/// <summary>The CLIs waiting on the person, oldest wait first, with the tab strip's "N waiting" and its tooltip.</summary>
public sealed record WaitingSlice(IReadOnlyList<string> Keys, string Text, string ToolTip)
{
    /// <summary>The slice for <paramref name="keys"/>, oldest wait first.</summary>
    public static WaitingSlice Of(IReadOnlyList<string> keys) => new(keys, WaitingClis.Text(keys.Count), WaitingClis.ToolTip(keys.Count));
}

/// <summary>A toast raised here, pushed to the hosts as <c>event.toast</c>.</summary>
public sealed record ToastEvent(string Id, ToastRow Row);

/// <summary><c>cmd.notices.dismiss</c>: dismisses the notice <paramref name="Id"/> whose message reads <paramref name="Text"/>.</summary>
public sealed record DismissNotice(string Id, string Text);

/// <summary><c>cmd.notifications.markRead</c>: the toasts <paramref name="Ids"/> are read and go from every node.</summary>
public sealed record MarkNotificationsRead(IReadOnlyList<string> Ids);

/// <summary><c>cmd.inbox.act</c>: takes <paramref name="Action"/> (one of <see cref="InboxActions"/>) on the inbox row keyed <paramref name="Id"/>;
/// a delegation goes to <paramref name="Assignee"/> (null: back to nobody), a milestone addition is answered as <paramref name="By"/>.</summary>
public sealed record InboxAct(string Id, string Action, string? Assignee = null, string? By = null);

/// <summary>The names the notices area's slices, event and commands go by.</summary>
public static class NoticesContract
{
    /// <summary>The notices slice.</summary>
    public const string NoticesSlice = "notices";
    /// <summary>The notifications slice.</summary>
    public const string NotificationsSlice = "notifications";
    /// <summary>The inbox slice.</summary>
    public const string InboxSlice = "inbox";
    /// <summary>A toast raised here.</summary>
    public const string ToastEvent = "event.toast";
    /// <summary>Dismisses a notice on every node.</summary>
    public const string Dismiss = "cmd.notices.dismiss";
    /// <summary>Marks toasts read, removing them from every node.</summary>
    public const string MarkRead = "cmd.notifications.markRead";
    /// <summary>Acts on an inbox row.</summary>
    public const string InboxAct = "cmd.inbox.act";
}

/// <summary>The menu bar's counts as words: the badge shared by the Notifications and Inbox buttons, and their titles.</summary>
public static class NoticeBadges
{
    /// <summary>The count on a button: empty with none, "99+" past 99.</summary>
    public static string Badge(int count) => count <= 0 ? "" : count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The notifications list's title, with its count.</summary>
    public static string NotificationsTitle(int count) => count > 0 ? $"Notifications ({count})" : "Notifications";

    /// <summary>The Inbox button's tooltip and accessible name.</summary>
    public static string InboxLine(int count) => count switch
    {
        <= 0 => "Inbox: nothing is waiting on you",
        1 => "Inbox: 1 item is waiting on you",
        _ => $"Inbox: {count} items are waiting on you",
    };

    /// <summary>The inbox list's title, with its count.</summary>
    public static string InboxTitle(int count) => count > 0 ? $"Inbox ({count})" : "Inbox";
}
