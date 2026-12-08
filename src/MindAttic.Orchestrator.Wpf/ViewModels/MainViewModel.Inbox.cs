using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One row of the owner inbox (M.ORCH-T1689): what waits on the owner, since when, and what to do about it. A ticket's
/// row links its id into Tickets Desktop, like every ticket id in the window. It can also act right there (M.ORCH-T1732):
/// Approve, Clear, Release and Delegate run against the ticket database directly, the Copy button stays for whoever would
/// rather paste the command into a terminal, and Sign in / Consent (not tickets) keep Copy as their only way. An addition
/// waiting to join a milestone (M.ORCH-T1685) can be approved or declined; a milestone's growth is only told.</summary>
public sealed class InboxRowViewModel(OwnerInboxItem item, DateTime nowUtc, IReadOnlyList<PersonOptionViewModel>? people = null)
{
    /// <summary>The row's data and which actions apply, from Core (M.ORCH-T3684).</summary>
    internal InboxRow Row { get; } = InboxRow.Of(item, nowUtc);

    /// <summary>What names it across refreshes.</summary>
    public string Key => Row.Key;
    /// <summary>The raw kind (<see cref="OwnerInbox"/>'s constants), for what buttons apply; <see cref="Kind"/> is its label.</summary>
    internal string RawKind => Row.RawKind;
    /// <summary>Its kind, as a word: Approve, Waiting on you, Stale, Orphaned, Sign in, Consent.</summary>
    public string Kind => Row.Kind;
    /// <summary>Which one: a ticket id, a login's email, a consent request's id.</summary>
    public string Id => Row.Id;
    /// <summary>What it is.</summary>
    public string Title => Row.Title;
    /// <summary>The ticket it opens in Tickets Desktop; null when it isn't a ticket.</summary>
    public string? TicketId => Row.TicketId;
    /// <summary>Whether it is a ticket (its id is a link).</summary>
    public bool IsTicket => Row.IsTicket;
    /// <summary>Its repo and how long it has waited, "MindAttic.Orchestrator · 2d ago"; either part alone, or empty.</summary>
    public string Where => Row.Where;
    /// <summary>The command that answers it.</summary>
    public string Action => Row.Action;
    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => Row.AccessibleName;

    /// <summary>Whether "Approve" applies: an open ticket waiting for approval.</summary>
    public bool CanApprove => Row.CanApprove;
    /// <summary>Whether "Clear" applies: a ticket parked with the <c>waiting-on-owner</c> label.</summary>
    public bool CanClearWaiting => Row.CanClearWaiting;
    /// <summary>Whether "Release" applies: a stale or orphaned claim, the same release the Queue's own button runs.</summary>
    public bool CanRelease => Row.CanRelease;
    /// <summary>Whether "Work it now" applies: approving or clearing it is also enough to try dispatching it at once.</summary>
    public bool CanWorkNow => Row.CanWorkNow;
    /// <summary>Whether it can be delegated to someone else, or back to nobody: any ticket item.</summary>
    public bool CanDelegate => Row.CanDelegate;

    /// <summary>The milestone a waiting addition would join (M.ORCH-T1685); null for any other row.</summary>
    public string? MilestoneId => Row.MilestoneId;
    /// <summary>The ticket or epic waiting to join <see cref="MilestoneId"/>; null for any other row.</summary>
    public string? MilestoneItem => Row.MilestoneItem;
    /// <summary>Whether "Approve" and "Decline" for a milestone addition apply: a ticket or epic waiting to join a milestone.</summary>
    public bool CanAnswerAddition => Row.CanAnswerAddition;

    /// <summary>The Delegate picker's choice: starts on whoever already has it (<see cref="OwnerInboxItem.Assignee"/>), else
    /// "Unassigned". The ComboBox sets it as the row is browsed; only the Delegate button commits it, so browsing the list
    /// doesn't change anything by itself.</summary>
    public PersonOptionViewModel? Assignee { get; set; } =
        (people ?? []).FirstOrDefault(p => item.Assignee is { } email && string.Equals(p.Email, email, StringComparison.OrdinalIgnoreCase))
        ?? (people ?? []).FirstOrDefault(p => p.Email is null);
}

/// <summary>
/// The owner inbox in the dashboard (M.ORCH-T1689): the menu bar's Inbox button with its count, and the list it opens. Built
/// with the rest of the refresh, off the UI thread, from the snapshot and plan that refresh already made, plus the consent
/// requests it already polls. Kept on the global login's tab and shown from every tab, like the Task List.
/// </summary>
public sealed partial class MainViewModel
{
    private volatile IReadOnlyList<OwnerInboxItem>? inboxRead;
    private readonly ObservableCollection<InboxRowViewModel> inboxRows = [];
    private bool isInboxOpen;
    private ICommand? toggleInboxCommand, closeInboxCommand, copyInboxActionCommand;
    private ICommand? approveInboxCommand, clearWaitingInboxCommand, releaseInboxCommand, delegateInboxCommand, workInboxNowCommand;
    private ICommand? approveAdditionInboxCommand, declineAdditionInboxCommand;
    /// <summary>Row keys with an inbox action in flight right now (between the guard check below and its own
    /// `finally`), so a double click on Approve/Clear/Delegate/Work it now/Approve addition/Decline addition never
    /// races a second backend call against the same row - the <c>movingSessions</c>/<c>starting</c> guards' own
    /// pattern elsewhere (M.ORCH-T2325).</summary>
    private readonly HashSet<string> actingInbox = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The inbox for <paramref name="built"/> and its <paramref name="plan"/>; null (the last one stays) when the refresh
    /// made no plan or a repo's tickets couldn't be read, when the list would be partial. Never throws.</summary>
    internal IReadOnlyList<OwnerInboxItem>? InboxNow(Snapshot built, SchedulePlan? plan, OrchestratorSettings? settings)
    {
        if (plan is null || built.UnknownRepos.Count > 0) return null;
        try { return OwnerInbox.Build(OwnerInbox.Read(store, built, plan, settings ?? new OrchestratorSettings(), DateTime.UtcNow, consentsRead)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Shows the inbox the refresh read: rows kept in its order, the count and its texts said on every tab.</summary>
    private void ApplyInbox()
    {
        if (!IsGlobalTab) { Root.ApplyInbox(); return; }
        if (inboxRead is not { } items) return;
        var now = DateTime.UtcNow;
        var same = inboxRows.Count == items.Count && inboxRows.Select(r => r.Key).SequenceEqual(items.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);
        // Unchanged and on screen: left alone, so the open list keeps its scroll and focus. Otherwise rebuilt (the list is
        // short), which also moves each row's "2h ago" on.
        if (same && isInboxOpen) return;
        inboxRows.Clear();
        foreach (var item in items) inboxRows.Add(new InboxRowViewModel(item, now, people));
        NoticeModel.Inbox = [.. inboxRows.Select(r => r.Row)];
        if (same) return;
        foreach (var name in new[] { nameof(InboxCount), nameof(InboxBadge), nameof(HasInbox), nameof(InboxToolTip), nameof(InboxTitle) })
            RaiseOnEveryTab(name);
    }

    /// <summary>Everything waiting on the owner, most pressing kind first.</summary>
    public ObservableCollection<InboxRowViewModel> InboxItems => Root.inboxRows;

    /// <summary>Who a ticket row can be delegated to (M.ORCH-T1732): every known person, "Unassigned" first. Not scoped to any
    /// one tab's org, since a ticket here can go to anyone with a login on this machine.</summary>
    public ObservableCollection<PersonOptionViewModel> InboxAssignees => Root.people;

    /// <summary>How many items wait.</summary>
    public int InboxCount => Root.inboxRows.Count;

    /// <summary>Whether anything waits.</summary>
    public bool HasInbox => InboxCount > 0;

    /// <summary>The count on the Inbox button: empty with nothing waiting, "99+" past 99.</summary>
    public string InboxBadge => BadgeOf(InboxCount);

    internal static string BadgeOf(int count) => NoticeBadges.Badge(count);

    /// <summary>The Inbox button's tooltip and accessible name.</summary>
    public string InboxToolTip => InboxLine(InboxCount);

    internal static string InboxLine(int count) => NoticeBadges.InboxLine(count);

    /// <summary>The list's title, with its count.</summary>
    public string InboxTitle => NoticeBadges.InboxTitle(InboxCount);

    /// <summary>Whether the inbox list is open; the same on every tab.</summary>
    public bool IsInboxOpen { get => Root.isInboxOpen; set { Root.isInboxOpen = value; RaiseOnEveryTab(nameof(IsInboxOpen)); } }

    /// <summary>The menu bar's Inbox button: opens the list, or closes it.</summary>
    public ICommand ToggleInboxCommand => Root.toggleInboxCommand ??= new RelayCommand(() => Root.IsInboxOpen = !Root.IsInboxOpen);

    /// <summary>Closes the list (its close button, Esc, the backdrop).</summary>
    public ICommand CloseInboxCommand => Root.closeInboxCommand ??= new RelayCommand(() => Root.IsInboxOpen = false);

    /// <summary>Copies a row's command to the clipboard, to paste into a terminal.</summary>
    public ICommand CopyInboxActionCommand => Root.copyInboxActionCommand ??= new RelayCommand(p =>
    {
        if (p is not InboxRowViewModel row) return;
        try { System.Windows.Clipboard.SetText(row.Action); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException) { /* the clipboard is held: nothing copied */ }
    });

    // ── Acting on a row directly (M.ORCH-T1732): each runs cmd.inbox.act (M.ORCH-T3785) on whichever tab is on screen, like the
    // Queue's own Start and Release, so a ticket assigned to a user still opens on that user's login. ──

    /// <summary>Approves the row's ticket.</summary>
    public ICommand ApproveInboxCommand => Root.approveInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.Approve); });
    /// <summary>Clears the row's <c>waiting-on-owner</c> label.</summary>
    public ICommand ClearWaitingInboxCommand => Root.clearWaitingInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.Clear); });
    /// <summary>Releases the row's stale or orphaned claim.</summary>
    public ICommand ReleaseInboxCommand => Root.releaseInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.Release); });
    /// <summary>Delegates the row's ticket to its picker's choice (or back to nobody).</summary>
    public ICommand DelegateInboxCommand => Root.delegateInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.Delegate); });
    /// <summary>Approves or clears the row, then starts it at once if it's workable.</summary>
    public ICommand WorkInboxNowCommand => Root.workInboxNowCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.WorkNow); });

    /// <summary>Approves the row's waiting milestone addition.</summary>
    public ICommand ApproveAdditionInboxCommand => Root.approveAdditionInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.ApproveAddition); });
    /// <summary>Declines the row's waiting milestone addition.</summary>
    public ICommand DeclineAdditionInboxCommand => Root.declineAdditionInboxCommand ??= new RelayCommand(p => { if (p is InboxRowViewModel row) Root.Shown.ActInbox(row, InboxActions.DeclineAddition); });

    /// <summary>Runs <paramref name="action"/> on <paramref name="row"/> as <c>cmd.inbox.act</c>: a delegation to its picker's choice,
    /// a milestone addition answered as this tab's person (<see cref="PersonEmail"/>; a decline here gives no reason,
    /// <c>orchestrator milestone decline --reason</c> records one).</summary>
    private void ActInbox(InboxRowViewModel row, string action) =>
        RunCommand(NoticesContract.InboxAct, new InboxAct(row.Key, action, row.Assignee?.Email, PersonEmail));

    /// <summary>This window's <c>cmd.inbox.act</c>: Core's change to the ticket database (<see cref="InboxCommands.Act"/>), then what
    /// only the dashboard can do. A release is the same <see cref="Release"/> the Queue's own button runs; any other change refreshes,
    /// so the row leaves the Inbox once nothing waits, and work-it-now then starts the ticket through the same <see cref="Dispatch"/>
    /// the Queue's Start runs if the refreshed plan says it's workable and nobody has it yet, else says why not. Refused while a
    /// moving CLI holds the ticket, and a second click on a row whose action is still in flight does nothing (M.ORCH-T2325).</summary>
    internal async Task<InboxActed> ActInboxAsync(InboxAct p)
    {
        var none = new InboxActed("", false);
        if (InboxCommands.Row(NoticeModel.Inbox, p.Id) is not { } row) return none;
        if (p.Action == InboxActions.Release)
        {
            if (InboxCommands.Act(p, row, WorkspaceRoot).Release is { } id) Release(id);
            return none;
        }
        if (p.Action is not (InboxActions.ApproveAddition or InboxActions.DeclineAddition) && Locked(row.Id)) return none;
        var acting = Root.actingInbox;
        if (!acting.Add(row.Key)) return none;
        try
        {
            var done = InboxCommands.Act(p, row, WorkspaceRoot);
            if (done.Message.Length > 0) QueueMessage = done.Message;
            if (!done.Changed) return done;
            await RefreshAsync();
            if (full is not null) Root.ApplyPlan(full);
            if (done.Start is { } start)
            {
                var item = Plan?.Queue.FirstOrDefault(q => string.Equals(q.Id, start, StringComparison.OrdinalIgnoreCase));
                if (InboxCommands.WhyNotStart(start, item) is { } why) QueueMessage = why;
                else Dispatch(item!);
            }
            return done;
        }
        finally { acting.Remove(row.Key); }
    }
}
