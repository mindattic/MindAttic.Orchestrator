using System.Data.Common;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>What <c>cmd.inbox.act</c> did: the line to show, whether the ticket database changed (so the dashboard reads it again),
/// and what is left for the host: a claim to <paramref name="Release"/>, or a ticket to <paramref name="Start"/> once the refreshed
/// plan has it.</summary>
public sealed record InboxActed(string Message, bool Changed, string? Release = null, string? Start = null);

/// <summary>
/// The inbox's direct actions without WPF (M.ORCH-T1732, M.ORCH-T1685, M.ORCH-T3785): <c>cmd.inbox.act</c>'s check against the rows
/// shown and its change to the ticket database. Refreshing afterwards, releasing a claim and starting a ticket stay with the host,
/// which holds the plan and the dispatcher.
/// </summary>
public static class InboxCommands
{
    private static readonly string[] Names =
        [InboxActions.Approve, InboxActions.Clear, InboxActions.Release, InboxActions.Delegate, InboxActions.WorkNow,
         InboxActions.ApproveAddition, InboxActions.DeclineAddition];

    /// <summary>What is wrong with <paramref name="p"/> against <paramref name="rows"/>: a blank key, an action that isn't one of
    /// <see cref="InboxActions"/>, a row not shown, or an action that doesn't apply to it.</summary>
    public static IEnumerable<string> Check(InboxAct p, IReadOnlyList<InboxRow> rows)
    {
        if (string.IsNullOrWhiteSpace(p.Id)) { yield return "The inbox row is blank."; yield break; }
        if (!Names.Contains(p.Action, StringComparer.Ordinal)) { yield return $"Not an inbox action: \"{p.Action}\"."; yield break; }
        if (Row(rows, p.Id) is not { } row) yield return $"Nothing in the inbox is {p.Id}.";
        else if (!row.Allows(p.Action)) yield return $"{p.Action} doesn't apply to {row.Id}.";
    }

    /// <summary>The row keyed <paramref name="key"/> in <paramref name="rows"/>, or null.</summary>
    public static InboxRow? Row(IReadOnlyList<InboxRow> rows, string key) =>
        rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes <paramref name="p"/>'s action on <paramref name="row"/> in the ticket database under
    /// <paramref name="workspaceRoot"/>: approve, clear, delegate (to <see cref="InboxAct.Assignee"/>, or back to nobody) and
    /// answering a milestone addition (as <see cref="InboxAct.By"/>) change it here; release and work-it-now leave the claim and the
    /// start to the host. A failure is said, never thrown.</summary>
    public static InboxActed Act(InboxAct p, InboxRow row, string workspaceRoot)
    {
        var what = p.Action switch
        {
            InboxActions.Approve => "Approve",
            InboxActions.Clear => "Clear",
            InboxActions.Delegate => "Delegate",
            InboxActions.ApproveAddition => "Approve",
            InboxActions.DeclineAddition => "Decline",
            _ => "",
        };
        try
        {
            switch (p.Action)
            {
                case InboxActions.Approve:
                    OwnerInboxActions.Approve(workspaceRoot, row.Id);
                    return new($"{row.Id} is approved.", true);
                case InboxActions.Clear:
                    OwnerInboxActions.ClearWaiting(workspaceRoot, row.Id);
                    return new($"{row.Id} is cleared: it's handed out again like any other queued ticket.", true);
                case InboxActions.Release:
                    return new("", false, Release: row.Id);
                case InboxActions.Delegate:
                    return new(OwnerInboxActions.Delegate(workspaceRoot, row.Id, p.Assignee).Text, true);
                case InboxActions.WorkNow:
                    if (row.RawKind == OwnerInbox.Approval) OwnerInboxActions.Approve(workspaceRoot, row.Id);
                    else OwnerInboxActions.ClearWaiting(workspaceRoot, row.Id);
                    return new($"Starting {row.Id}…", true, Start: row.Id);
                case InboxActions.ApproveAddition or InboxActions.DeclineAddition:
                    var approve = p.Action == InboxActions.ApproveAddition;
                    if (string.IsNullOrWhiteSpace(p.By))
                        return new($"{what} failed: nobody is signed in on this tab, so there is no one to record. Run the command below with --by instead.", false);
                    if (approve) OwnerInboxActions.ApproveAddition(workspaceRoot, row.MilestoneId!, row.MilestoneItem!, p.By);
                    else OwnerInboxActions.DeclineAddition(workspaceRoot, row.MilestoneId!, row.MilestoneItem!, p.By);
                    return new(approve ? $"{row.MilestoneItem} is on {row.MilestoneId} now." : $"{row.MilestoneItem} is declined for {row.MilestoneId}.", true);
                default:
                    return new("", false);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or DbException or KeyNotFoundException or InvalidOperationException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "{Action:l} from the Inbox failed", p.Action);
            return new(p.Action == InboxActions.WorkNow ? $"Failed: {ex.Message}" : $"{what} failed: {ex.Message}", false);
        }
    }

    /// <summary>Why ticket <paramref name="id"/>, approved or cleared by work-it-now, can't start now that the plan reads
    /// <paramref name="item"/> for it; null when it can.</summary>
    public static string? WhyNotStart(string id, QueueItem? item) => item switch
    {
        null => $"{id} is ready, but isn't in the queue yet (it may still be blocked).",
        { IsAssigned: true } => $"{id} is already being worked.",
        { MayWork: false } => $"{id} still isn't workable.",
        _ => null,
    };
}
