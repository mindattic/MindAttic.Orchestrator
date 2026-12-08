using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>One row of the owner inbox (M.ORCH-T1689): what waits on the owner, since when, what to do about it, and which of the
/// direct actions (M.ORCH-T1732, M.ORCH-T1685) apply to it.</summary>
/// <param name="Key">What names it across refreshes.</param>
/// <param name="RawKind">The raw kind (<see cref="OwnerInbox"/>'s constants), for what actions apply.</param>
/// <param name="Kind">Its kind, as a word: Approve, Waiting on you, Stale, Orphaned, Sign in, Consent.</param>
/// <param name="Id">Which one: a ticket id, a login's email, a consent request's id.</param>
/// <param name="Title">What it is.</param>
/// <param name="TicketId">The ticket it opens in Tickets Desktop; null when it isn't a ticket.</param>
/// <param name="Where">Its repo and how long it has waited, "MindAttic.Orchestrator · 2d ago"; either part alone, or empty.</param>
/// <param name="Action">The command that answers it.</param>
/// <param name="MilestoneId">The milestone a waiting addition would join; null for any other row.</param>
/// <param name="MilestoneItem">The ticket or epic waiting to join <paramref name="MilestoneId"/>; null for any other row.</param>
/// <param name="Assignee">Who the ticket is assigned to now; null when nobody is or it isn't a ticket.</param>
public sealed record InboxRow(string Key, string RawKind, string Kind, string Id, string Title, string? TicketId, string Where, string Action,
    string? MilestoneId, string? MilestoneItem, string? Assignee)
{
    /// <summary>The row for <paramref name="item"/>, its age read at <paramref name="nowUtc"/>.</summary>
    public static InboxRow Of(OwnerInboxItem item, DateTime nowUtc) => new(
        item.Key, item.Kind, OwnerInbox.KindLabel(item.Kind), item.Id, item.Title, item.TicketId,
        string.Join(" · ", new[] { item.Repo, item.SinceUtc is { } since ? Formatting.Ago(since, nowUtc) : null }.Where(p => !string.IsNullOrEmpty(p))),
        item.Action, item.MilestoneId, item.MilestoneItem, item.Assignee);

    /// <summary>Whether it is a ticket (its id is a link).</summary>
    public bool IsTicket => TicketId is not null;

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => $"{Kind}: {Id}. {Title}. {Action}";

    /// <summary>Whether "Approve" applies: an open ticket waiting for approval.</summary>
    public bool CanApprove => RawKind == OwnerInbox.Approval;

    /// <summary>Whether "Clear" applies: a ticket parked with the <c>waiting-on-owner</c> label.</summary>
    public bool CanClearWaiting => RawKind == OwnerInbox.WaitingOnOwner;

    /// <summary>Whether "Release" applies: a stale or orphaned claim.</summary>
    public bool CanRelease => RawKind is OwnerInbox.Orphaned or OwnerInbox.Stale;

    /// <summary>Whether "Work it now" applies: approving or clearing it is also enough to try dispatching it at once.</summary>
    public bool CanWorkNow => RawKind is OwnerInbox.Approval or OwnerInbox.WaitingOnOwner;

    /// <summary>Whether it can be delegated to someone else, or back to nobody: any ticket item.</summary>
    public bool CanDelegate => IsTicket;

    /// <summary>Whether "Approve" and "Decline" for a milestone addition apply.</summary>
    public bool CanAnswerAddition => RawKind == OwnerInbox.MilestoneAddition && MilestoneId is not null && MilestoneItem is not null;

    /// <summary>Whether <paramref name="action"/> (one of <see cref="InboxActions"/>) applies to this row.</summary>
    public bool Allows(string action) => action switch
    {
        InboxActions.Approve => CanApprove,
        InboxActions.Clear => CanClearWaiting,
        InboxActions.Release => CanRelease,
        InboxActions.Delegate => CanDelegate,
        InboxActions.WorkNow => CanWorkNow,
        InboxActions.ApproveAddition or InboxActions.DeclineAddition => CanAnswerAddition,
        _ => false,
    };
}

/// <summary>The actions <c>cmd.inbox.act</c> takes on a row.</summary>
public static class InboxActions
{
    /// <summary>Approves the row's ticket.</summary>
    public const string Approve = "approve";
    /// <summary>Clears the row's <c>waiting-on-owner</c> label.</summary>
    public const string Clear = "clear";
    /// <summary>Releases the row's stale or orphaned claim.</summary>
    public const string Release = "release";
    /// <summary>Delegates the row's ticket.</summary>
    public const string Delegate = "delegate";
    /// <summary>Approves or clears the row, then starts it.</summary>
    public const string WorkNow = "workNow";
    /// <summary>Approves the row's waiting milestone addition.</summary>
    public const string ApproveAddition = "approveAddition";
    /// <summary>Declines the row's waiting milestone addition.</summary>
    public const string DeclineAddition = "declineAddition";
}
