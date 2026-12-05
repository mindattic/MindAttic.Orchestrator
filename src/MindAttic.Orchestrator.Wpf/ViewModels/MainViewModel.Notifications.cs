using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>The menu bar's Notifications button (M.ORCH-T2241): a badge and the list it opens, the toast dots' replacement
/// since the per-login home page that drew them (the old <c>ChartsHeader</c>/<c>ToastDots</c>) was deleted entirely
/// (M.ORCH-T2238) - the toasts kept arriving from their ~20 call sites with nowhere left to show. Built from
/// <see cref="AllToasts"/>, every tab's merged, newest first and capped (M.ORCH-T1574); opening a row goes to its CLI's
/// tab or ticket and removes it everywhere (<see cref="OpenToastCommand"/>), the same as the old toast dots did.</summary>
public sealed partial class MainViewModel
{
    private bool isNotificationsOpen;
    private ICommand? toggleNotificationsCommand, closeNotificationsCommand;

    /// <summary>Whether the notifications list is open; the same on every tab.</summary>
    public bool IsNotificationsOpen { get => Root.isNotificationsOpen; set { Root.isNotificationsOpen = value; RaiseOnEveryTab(nameof(IsNotificationsOpen)); } }

    /// <summary>The menu bar's Notifications button: opens the list, or closes it.</summary>
    public ICommand ToggleNotificationsCommand => Root.toggleNotificationsCommand ??= new RelayCommand(() => Root.IsNotificationsOpen = !Root.IsNotificationsOpen);

    /// <summary>Closes the list (its close button, Esc, the backdrop).</summary>
    public ICommand CloseNotificationsCommand => Root.closeNotificationsCommand ??= new RelayCommand(() => Root.IsNotificationsOpen = false);

    /// <summary>How many toasts are up.</summary>
    public int NotificationsCount => AllToasts.Count;

    /// <summary>Whether any toast is up.</summary>
    public bool HasNotifications => NotificationsCount > 0;

    /// <summary>The count on the Notifications button: empty with none up, "99+" past 99 (<see cref="BadgeOf"/>, shared with
    /// the Inbox button).</summary>
    public string NotificationsBadge => BadgeOf(NotificationsCount);

    /// <summary>The list's title, with its count.</summary>
    public string NotificationsTitle => NotificationsCount > 0 ? $"Notifications ({NotificationsCount})" : "Notifications";

    /// <summary>Re-reads the badge and title on every tab after <see cref="AllToasts"/> changes.</summary>
    private void RaiseNotificationCounts()
    {
        foreach (var name in new[] { nameof(NotificationsCount), nameof(HasNotifications), nameof(NotificationsBadge), nameof(NotificationsTitle) })
            RaiseOnEveryTab(name);
    }

    // M.ORCH-T3118: every toast is a shared row, banner/toast-{id} (SharedToasts), so the badge and list read the same on every node;
    // dismissing, opening or pruning one deletes its row, and a row another node deleted takes the toast away here too.

    /// <summary>Publishes <paramref name="toast"/>, raised by a tab here, as its shared row.</summary>
    private void PublishToast(ToastViewModel toast)
    {
        if (toast.IsShared) return;
        var replica = Root.MeshUi.Replica;
        var key = SharedToasts.Key(toast.Id);
        if (replica.Value(key) is not null) return;
        replica.Edit(key, SharedToasts.ValueOf(SharedToasts.RowOf(toast)));
        Root.MeshUi.Tick();
    }

    /// <summary>Deletes <paramref name="toast"/>'s shared row, so it goes from every node; nothing when it has none.</summary>
    private void UnpublishToast(ToastViewModel toast) => UnpublishToasts([toast.Id]);

    private void UnpublishToasts(IEnumerable<string> ids)
    {
        var replica = Root.MeshUi.Replica;
        var any = false;
        foreach (var id in ids)
        {
            var key = SharedToasts.Key(id);
            if (replica.Value(key) is null) continue;
            replica.Edit(key, null);
            any = true;
        }
        if (any) Root.MeshUi.Tick();
    }

    /// <summary>Prunes <see cref="AllToasts"/> (<see cref="PruneToasts"/>) and deletes the shared rows of the toasts it dropped.</summary>
    private void PruneAllToasts()
    {
        var all = Root.allToasts;
        var before = all.ToList();
        PruneToasts(all, DateTime.UtcNow);
        var dropped = before.Where(t => !all.Contains(t)).ToList();
        foreach (var t in dropped)
            foreach (var tab in Root.loginTabs) tab.Toasts.Remove(t);
        UnpublishToasts(dropped.Select(t => t.Id));
    }

    private int sharedToastsQueued;

    /// <summary>A shared toast row changed, here or on a peer, or the refresh ticked: one <see cref="SyncSharedToasts"/> on the UI thread.</summary>
    private void QueueSharedToasts()
    {
        var self = Root;
        if (Interlocked.Exchange(ref self.sharedToastsQueued, 1) == 1) return;
        OnUiThread(() =>
        {
            Interlocked.Exchange(ref self.sharedToastsQueued, 0);
            self.SyncSharedToasts();
        });
    }

    /// <summary>Makes <see cref="AllToasts"/> the shared rows' toasts (<see cref="SharedToasts.Live"/>): a row with no toast here becomes
    /// one (its repo card found by name), a toast whose row is gone, expired or past the cap goes from every tab, and expired rows are
    /// deleted. Newest first.</summary>
    private void SyncSharedToasts()
    {
        var all = allToasts;
        var replica = MeshUi.Replica;
        var live = SharedToasts.Live(replica.Rows, DateTime.UtcNow, ToastLifetime, MaxToasts, out var expired);
        var ids = live.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in all.Where(t => !ids.Contains(t.Id) && (t.IsShared || replica.Get(SharedToasts.Key(t.Id)) is { Deleted: true } || expired.Contains(t.Id))).ToList())
        {
            foreach (var tab in loginTabs) tab.Toasts.Remove(gone);
            all.Remove(gone);
        }
        foreach (var (id, row) in live)
            if (!all.Any(t => t.Id == id))
                all.Add(SharedToasts.ToastOf(id, row, row.Repo is { } repo ? TileNamed(repo) : null));
        var ordered = all.OrderByDescending(t => t.CreatedUtc).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        for (var i = 0; i < ordered.Count; i++)
            if (!ReferenceEquals(all[i], ordered[i])) all.Move(all.IndexOf(ordered[i]), i);
        UnpublishToasts(expired);
        RaiseNotificationCounts();
    }

    /// <summary>The repo card named <paramref name="repo"/> on any tab here; null when none shows it.</summary>
    private RepoTileViewModel? TileNamed(string repo) =>
        tiles.GetValueOrDefault(repo) ?? loginTabs.Select(t => t.tiles.GetValueOrDefault(repo)).FirstOrDefault(x => x is not null);
}
