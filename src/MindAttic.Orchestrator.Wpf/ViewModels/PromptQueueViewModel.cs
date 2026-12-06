using System.Collections.ObjectModel;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// One CLI pane's prompt queue as the dashboard shows it (M.ORCH-T3166): <see cref="Items"/> is <see cref="PromptQueue.Items(MeshUiReplica, string)"/>
/// for <see cref="SessionId"/>, kept current from <see cref="MeshUiReplica.Changed"/> on that CLI's <c>queue/{sessionId}/</c> rows,
/// re-read on the UI thread (the replica raises on whichever thread applied the change), so an item queued, moved, edited, cancelled
/// or delivered on any mesh node shows here too. <see cref="CountText"/> is what the CLI tab shows beside its badge. The list under
/// the terminal (M.ORCH-T3167) reorders, edits and cancels through <see cref="Move"/>, <see cref="Edit"/> and <see cref="Cancel"/>
/// (and their commands), each one <see cref="PromptQueue"/> write; an item already <see cref="PromptQueue.Sending"/> is read-only.
/// </summary>
public sealed class PromptQueueViewModel : ObservableObject, IDisposable
{
    private readonly MeshUiReplica replica;
    private readonly string prefix;
    private readonly Action<Action> dispatch;
    private bool disposed;

    /// <summary>Follows <paramref name="sessionId"/>'s queue in <paramref name="replica"/>; <paramref name="dispatch"/> runs a re-read on
    /// the UI thread (the default posts to the application's dispatcher, or runs it at once when there is none, as in tests).</summary>
    public PromptQueueViewModel(MeshUiReplica replica, string sessionId, Action<Action>? dispatch = null)
    {
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        this.replica = replica;
        SessionId = sessionId;
        prefix = MeshUiKeys.QueuePrefix(sessionId);
        this.dispatch = dispatch ?? OnUiThread;
        replica.Changed += OnChanged;
        Refresh();
    }

    /// <summary>The CLI whose queue this is (a local pane's session id, or a mirrored pane's remote one).</summary>
    public string SessionId { get; }

    /// <summary>The queue in delivery order.</summary>
    public ObservableCollection<QueuedPrompt> Items { get; } = [];

    public int Count => Items.Count;

    public bool HasItems => Items.Count > 0;

    /// <summary>"N queued" while anything waits; empty otherwise.</summary>
    public string CountText => CountTextOf(Items.Count);

    internal static string CountTextOf(int count) => count > 0 ? $"{count} queued" : "";

    private bool isExpanded = true;

    /// <summary>Whether the list under the terminal is open (its header alone shows when collapsed).</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set { if (isExpanded == value) return; isExpanded = value; Raise(); }
    }

    private ICommand? moveUpCommand, moveDownCommand, cancelCommand;

    /// <summary>Moves the <see cref="QueuedPrompt"/> parameter one place earlier (Alt+Up).</summary>
    public ICommand MoveUpCommand => moveUpCommand ??= new RelayCommand(p => { if (p is QueuedPrompt item) MoveBy(item, -1); });

    /// <summary>Moves the <see cref="QueuedPrompt"/> parameter one place later (Alt+Down).</summary>
    public ICommand MoveDownCommand => moveDownCommand ??= new RelayCommand(p => { if (p is QueuedPrompt item) MoveBy(item, 1); });

    /// <summary>Cancels the <see cref="QueuedPrompt"/> parameter (Delete, or its context menu).</summary>
    public ICommand CancelCommand => cancelCommand ??= new RelayCommand(p => { if (p is QueuedPrompt item) Cancel(item); });

    /// <summary>Whether <paramref name="item"/> may still be moved, edited or cancelled: it is in this queue and not yet sending.</summary>
    public bool CanChange(QueuedPrompt? item) =>
        item is not null && PromptQueue.Get(replica, SessionId, item.Id) is { IsSending: false };

    /// <summary>Moves <paramref name="item"/> to <paramref name="index"/> among the others (0 is first). False when it is sending or gone.</summary>
    public bool Move(QueuedPrompt item, int index) =>
        CanChange(item) && PromptQueue.Move(replica, SessionId, item.Id, index) is not null;

    /// <summary>Moves <paramref name="item"/> <paramref name="by"/> places (negative is earlier); false at either end, or when it can't change.</summary>
    public bool MoveBy(QueuedPrompt item, int by)
    {
        var items = PromptQueue.Items(replica, SessionId);
        var at = -1;
        for (var i = 0; i < items.Count; i++)
            if (items[i].Id == item.Id) { at = i; break; }
        var to = at + by;
        return at >= 0 && to >= 0 && to < items.Count && Move(item, to);
    }

    /// <summary>Replaces <paramref name="item"/>'s text with <paramref name="text"/>; false when it is sending or gone, or the text is
    /// blank or unchanged.</summary>
    public bool Edit(QueuedPrompt item, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || PromptQueue.Get(replica, SessionId, item.Id) is not { IsSending: false } now || now.Text == text) return false;
        return PromptQueue.Edit(replica, SessionId, item.Id, text) is not null;
    }

    /// <summary>Cancels <paramref name="item"/>; false when it is sending or gone.</summary>
    public bool Cancel(QueuedPrompt item) => CanChange(item) && PromptQueue.Cancel(replica, SessionId, item.Id);

    private PromptComposeBox? compose;

    /// <summary>The compose box's draft for this CLI (M.ORCH-T3335), kept while its pane is shown.</summary>
    public PromptComposeBox Compose => compose ??= new PromptComposeBox(this);

    /// <summary>Stores <paramref name="bytes"/> as an image of this CLI's queue (<see cref="PromptImages.Put"/>).</summary>
    internal QueuedImage PutImage(byte[] bytes, string? ext, int maxBytes, string? cacheDir = null) =>
        PromptImages.Put(replica, SessionId, bytes, ext, maxBytes, cacheDir);

    /// <summary>Queues <paramref name="text"/> with <paramref name="images"/> at the end of this CLI's queue, as <paramref name="by"/>.</summary>
    internal QueuedPrompt Add(string text, string by, IReadOnlyList<QueuedImage> images) =>
        PromptQueue.Add(replica, SessionId, text, by, images: images);

    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        if (!disposed && change.Key.StartsWith(prefix, StringComparison.Ordinal)) dispatch(Refresh);
    }

    /// <summary>Brings <see cref="Items"/> to the replica's queue with the fewest collection changes: items gone are removed, the rest
    /// moved into place, new or changed ones inserted or replaced.</summary>
    public void Refresh()
    {
        if (disposed) return;
        var before = Items.Count;
        var want = PromptQueue.Items(replica, SessionId);
        var ids = want.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = Items.Count - 1; i >= 0; i--)
            if (!ids.Contains(Items[i].Id)) Items.RemoveAt(i);
        for (var i = 0; i < want.Count; i++)
        {
            var at = -1;
            for (var j = i; j < Items.Count; j++)
                if (Items[j].Id == want[i].Id) { at = j; break; }
            if (at < 0) Items.Insert(i, want[i]);
            else
            {
                if (at != i) Items.Move(at, i);
                if (Items[i] != want[i]) Items[i] = want[i];
            }
        }
        if (Items.Count == before) return;
        Raise(nameof(Count));
        Raise(nameof(HasItems));
        Raise(nameof(CountText));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        replica.Changed -= OnChanged;
    }

    private static void OnUiThread(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(action);
        else action();
    }
}
