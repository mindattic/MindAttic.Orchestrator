using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>
/// The dashboard's notices, shared toasts, waiting CLIs and their shared state, without WPF (M.ORCH-T3684): a notice's dismissal and
/// each toast live as shared UI rows, so dismissing, publishing or marking one read here reaches every node. The WPF view model
/// delegates to it; UiHost publishes its slices (M.ORCH-T3772): <see cref="NoticesSource"/>, <see cref="NotificationsSource"/>,
/// <see cref="InboxSource"/> and <see cref="WaitingSource"/>, each set as the dashboard works it out.
/// </summary>
/// <param name="replica">The shared UI state the rows are kept in.</param>
/// <param name="tick">Sends the replica's edits on (the follower's <see cref="MeshUiFollower.Tick"/>).</param>
/// <param name="scheduler">Where <see cref="ToastRaised"/> is raised.</param>
public sealed class NoticesModel(MeshUiReplica replica, Action tick, IUiScheduler scheduler)
{
    /// <summary>The CLIs waiting on the person, oldest wait first.</summary>
    public WaitingClis Waiting { get; } = new();

    /// <summary>The notices slice as <see cref="Shown"/> last worked it out.</summary>
    public UiSliceValue<NoticesSlice> NoticesSource { get; } = new(Contract.OrchestratorStatePaths.Notices, NoticesSlice.Of([]));

    /// <summary>The notifications slice as <see cref="Live"/> last read it.</summary>
    public UiSliceValue<NotificationsSlice> NotificationsSource { get; } = new(Contract.OrchestratorStatePaths.Notifications, NotificationsSlice.Of([]));

    /// <summary>The inbox slice of the <see cref="Inbox"/> rows.</summary>
    public UiSliceValue<InboxSlice> InboxSource { get; } = new(Contract.OrchestratorStatePaths.Inbox, InboxSlice.Of([]));

    /// <summary>The waiting slice as <see cref="WaitingClis.Update"/> last found it.</summary>
    public UiSliceValue<WaitingSlice> WaitingSource => Waiting.Source;

    /// <summary>A toast was published here (<c>event.toast</c>); raised on the scheduler.</summary>
    public event EventHandler<ToastEvent>? ToastRaised;

    /// <summary><paramref name="notices"/> (red first) without the ones dismissed, at most <paramref name="max"/>.</summary>
    public List<StatusNotice> Shown(IEnumerable<StatusNotice> notices, int max)
    {
        var shown = StatusNotices.Cap(StatusNotices.Undismissed(notices, id => replica.Value(StatusNotices.Key(id))), max);
        NoticesSource.Set(NoticesSlice.Of([.. shown]));
        return shown;
    }

    /// <summary>Dismisses <paramref name="notice"/> on every node, until its message changes (<c>cmd.notices.dismiss</c>); a notice
    /// with no id can't be dismissed.</summary>
    public void Dismiss(StatusNotice notice)
    {
        if (notice.Id.Length == 0) return;
        replica.Edit(StatusNotices.Key(notice.Id), StatusNotices.DismissedValue(notice));
        tick();
    }

    /// <summary>Dismisses the notice <see cref="DismissNotice.Id"/> reading <see cref="DismissNotice.Text"/> (<c>cmd.notices.dismiss</c>).</summary>
    public bool Dismiss(DismissNotice notice)
    {
        Dismiss(new StatusNotice(false, notice.Text, "", notice.Id));
        return notice.Id.Length > 0;
    }

    /// <summary>The inbox rows shown now, most pressing kind first: what <c>cmd.inbox.act</c> acts on. Set by whoever reads the inbox.</summary>
    public IReadOnlyList<InboxRow> Inbox
    {
        get => inbox;
        set
        {
            inbox = value ?? [];
            InboxSource.Set(InboxSlice.Of(inbox));
        }
    }

    private volatile IReadOnlyList<InboxRow> inbox = [];

    /// <summary>Publishes toast <paramref name="id"/> as its shared row and raises <see cref="ToastRaised"/>; false (nothing done)
    /// when its row is already there.</summary>
    public bool Publish(string id, ToastRow row)
    {
        var key = SharedToastRows.Key(id);
        if (replica.Value(key) is not null) return false;
        replica.Edit(key, SharedToastRows.ValueOf(row));
        tick();
        scheduler.Post(() => ToastRaised?.Invoke(this, new ToastEvent(id, row)));
        return true;
    }

    /// <summary>Deletes the shared rows of toasts <paramref name="ids"/>, so they go from every node (<c>cmd.notifications.markRead</c>);
    /// an id with no row is skipped. Whether any row was deleted.</summary>
    public bool MarkRead(IEnumerable<string> ids)
    {
        var any = false;
        foreach (var id in ids)
        {
            var key = SharedToastRows.Key(id);
            if (replica.Value(key) is null) continue;
            replica.Edit(key, null);
            any = true;
        }
        if (any) tick();
        return any;
    }

    /// <summary>The shared toasts to show at <paramref name="nowUtc"/> (<see cref="SharedToastRows.Live"/>); <paramref name="expired"/>
    /// gets the ids whose rows can go.</summary>
    public List<(string Id, ToastRow Row)> Live(DateTime nowUtc, TimeSpan defaultLifetime, int max, out List<string> expired)
    {
        var live = SharedToastRows.Live(replica.Rows, nowUtc, defaultLifetime, max, out expired);
        NotificationsSource.Set(NotificationsSlice.Of([.. live.Select(t => new ToastItem(t.Id, t.Row))]));
        return live;
    }

    /// <summary>Whether toast <paramref name="id"/>'s shared row was deleted (here or on a peer).</summary>
    public bool IsDeleted(string id) => replica.Get(SharedToastRows.Key(id)) is { Deleted: true };

    /// <summary>The notifications slice at <paramref name="nowUtc"/>.</summary>
    public NotificationsSlice Notifications(DateTime nowUtc, TimeSpan defaultLifetime, int max) =>
        NotificationsSlice.Of([.. Live(nowUtc, defaultLifetime, max, out _).Select(t => new ToastItem(t.Id, t.Row))]);
}
