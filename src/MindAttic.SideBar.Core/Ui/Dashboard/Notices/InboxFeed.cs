using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Ui.Dashboard.Logins;

namespace MindAttic.SideBar.Ui.Dashboard.Notices;

/// <summary>
/// The notifications and inbox slices worked out in Core (M.ORCH-T4056), so UiHost publishes them with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/> the owner inbox's rows go into <see cref="NoticesModel.Inbox"/>, as WPF's refresh builds
/// them from its snapshot and plan; and the shared toasts are read (<see cref="NoticesModel.Live"/>) on every pass, whenever a
/// toast's shared row changes and when the next live one expires, the expired rows deleted, as WPF's toast sync does. UiHost runs
/// one over its model.
/// </summary>
public sealed class InboxFeed(DashboardModel model, Func<LoginCardsRead, DateTime, IReadOnlyList<InboxRow>?> readInbox) : IDisposable
{
    private int started;
    private int queued;
    private Timer? timer, consentTimer;
    private IReadOnlyList<MindAttic.SideBar.Sessions.RemoteConsent> consents = [];

    /// <summary>Reads the toasts now, and both after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        timer = new Timer(_ => Toasts(DateTime.UtcNow), null, Timeout.Infinite, Timeout.Infinite);
        model.MeshUi.Replica.Changed += OnChanged;
        model.LoginsFeed.Passed += Pass;
        Toasts(DateTime.UtcNow);
        if (Setup.MachineTopology.Current.IsMemberClient)
            consentTimer = new Timer(_ => Consents(), null, ConsentEvery(), Timeout.InfiniteTimeSpan);
    }

    /// <summary>On a member's PC, asks the host for consent requests every <see cref="OrchestratorSettings.HubConsentPollSeconds"/> and
    /// works the inbox out again when they changed (M.ORCH-T5539): one lapses in half a minute, too soon to wait for the next login
    /// cards pass.</summary>
    private void Consents()
    {
        try
        {
            var now = (model.ReadConsents ?? model.Consents.Now)(model.Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings());
            if (!now.SequenceEqual(Interlocked.Exchange(ref consents, now)) && model.LoginsFeed.Last is { } cards) Pass(cards, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The host's consent requests couldn't be read");
        }
        try { consentTimer?.Change(ConsentEvery(), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private TimeSpan ConsentEvery() =>
        OrchestratorSettings.SecondsSpan(model.Store.TryLoadSettings(out var s) ? s.HubConsentPollSeconds : OrchestratorSettings.DefaultHubConsentPollSeconds, 1);

    /// <summary>One pass over <paramref name="cards"/>. Never throws; an inbox that couldn't be read keeps the last rows.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (readInbox(cards, nowUtc) is { } rows)
            {
                model.Notices.Inbox = rows;
                SayWrongAccounts(rows, nowUtc);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The inbox couldn't be worked out");
        }
        Toasts(nowUtc);
    }

    private HashSet<string> wrongAccounts = [];

    /// <summary>Toasts each login newly in the inbox as signed in as another account (M.ORCH-T5535): the owner may have no Psst or
    /// notify address set, and an inbox row alone is easily missed. Up for an hour; the row stays until it's put right.</summary>
    private void SayWrongAccounts(IReadOnlyList<InboxRow> rows, DateTime nowUtc)
    {
        var now = rows.Where(r => r.RawKind == OwnerInbox.WrongAccount).ToList();
        foreach (var row in now.Where(r => !wrongAccounts.Contains(r.Key)))
            model.Notices.Publish(row.RawKind + "-" + row.Id, new ToastRow("Wrong account signed in", $"{row.Title}. Run: {row.Action}", "over", nowUtc, 3600));
        wrongAccounts = [.. now.Select(r => r.Key)];
    }

    /// <summary>Reads the shared toasts alive at <paramref name="nowUtc"/> into the notifications slice, deletes the expired rows and
    /// reads again when the next one expires. Never throws.</summary>
    public void Toasts(DateTime nowUtc)
    {
        try
        {
            var max = Math.Clamp(model.Store.TryLoadSettings(out var s) ? s.MaxToasts : OrchestratorSettings.DefaultMaxToasts, 1, 100);
            var live = model.Notices.Live(nowUtc, SharedToastRows.DefaultLifetime, max, out var expired);
            if (expired.Count > 0) model.Notices.MarkRead(expired);
            if (live.Count > 0 && Volatile.Read(ref started) == 1)
                try { timer?.Change(NextExpiry(live, nowUtc), Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The shared toasts couldn't be read");
        }
    }

    /// <summary>How long until the first of <paramref name="live"/> expires, at least a second.</summary>
    public static TimeSpan NextExpiry(IEnumerable<(string Id, ToastRow Row)> live, DateTime nowUtc)
    {
        var next = live.Min(t => t.Row.At + (t.Row.LifetimeSeconds is { } s ? TimeSpan.FromSeconds(s) : SharedToastRows.DefaultLifetime) - nowUtc);
        return next < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : next;
    }

    /// <summary>Stops following the passes, the toasts' rows and the expiry.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
        model.MeshUi.Replica.Changed -= OnChanged;
        timer?.Dispose();
        consentTimer?.Dispose();
    }

    /// <summary>The owner inbox of the pass's snapshot and its plan, as WPF reads it, with the host's consent requests on a member's
    /// PC (<see cref="DashboardModel.ReadConsents"/>, else <see cref="DashboardModel.Consents"/>, M.ORCH-T4063); null (the last rows
    /// stay) while a repo's tickets couldn't be read, when the list would be partial.</summary>
    public static Func<LoginCardsRead, DateTime, IReadOnlyList<InboxRow>?> Reader(DashboardModel model) => (cards, nowUtc) =>
    {
        var consents = (model.ReadConsents ?? model.Consents.Now)(cards.Settings);
        if (cards.Snapshot.UnknownRepos.Count > 0) return null;
        var plan = Scheduler.Plan(cards.Snapshot, cards.Settings, model.Store.LoadAssignments());
        return [.. OwnerInbox.Build(OwnerInbox.Read(model.Store, cards.Snapshot, plan, cards.Settings, nowUtc, consents)).Select(i => InboxRow.Of(i, nowUtc))];
    };

    // A toast's row changed here or on a peer: one read off the thread that applied it.
    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        if (!SharedToastRows.IsKey(change.Key) || Interlocked.Exchange(ref queued, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Interlocked.Exchange(ref queued, 0);
            Toasts(DateTime.UtcNow);
        });
    }
}
