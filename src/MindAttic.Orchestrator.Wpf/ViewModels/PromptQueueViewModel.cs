using System.Collections.ObjectModel;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Prompts;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// One CLI pane's prompt queue as the dashboard shows it (M.ORCH-T3166): <see cref="Items"/> is <see cref="PromptQueue.Items(MeshUiReplica, string)"/>
/// for <see cref="SessionId"/>, kept current from <see cref="MeshUiReplica.Changed"/> on that CLI's <c>queue/{sessionId}/</c> rows,
/// re-read on the UI thread (the replica raises on whichever thread applied the change), so an item queued, moved, edited, cancelled
/// or delivered on any mesh node shows here too. <see cref="CountText"/> is what the CLI tab shows beside its badge. The list under
/// the terminal (M.ORCH-T3167) reorders, edits and cancels through <see cref="Move"/>, <see cref="Edit"/> and <see cref="Cancel"/>
/// (and their commands), each one <see cref="PromptQueue"/> write; an item already <see cref="PromptQueue.Sending"/> is read-only.
/// The queue itself is Core's <see cref="PromptQueueModel"/> (M.ORCH-T3685); this keeps <see cref="Items"/> for the list's bindings.
/// </summary>
public sealed class PromptQueueViewModel : ObservableObject, IDisposable
{
    private readonly PromptQueueModel model;
    private bool disposed;

    /// <summary>Follows <paramref name="sessionId"/>'s queue in <paramref name="replica"/>; <paramref name="dispatch"/> runs a re-read on
    /// the UI thread (the default posts to the application's dispatcher, or runs it at once when there is none, as in tests).</summary>
    public PromptQueueViewModel(MeshUiReplica replica, string sessionId, Action<Action>? dispatch = null)
    {
        model = new PromptQueueModel(replica, sessionId, dispatch ?? OnUiThread);
        model.Changed += Refresh;
        Refresh();
    }

    /// <summary>The CLI whose queue this is (a local pane's session id, or a mirrored pane's remote one).</summary>
    public string SessionId => model.SessionId;

    /// <summary>The Core queue this shows.</summary>
    public PromptQueueModel Model => model;

    /// <summary>The queue in delivery order.</summary>
    public ObservableCollection<QueuedPrompt> Items { get; } = [];

    public int Count => Items.Count;

    public bool HasItems => Items.Count > 0;

    /// <summary>"N queued" while anything waits; empty otherwise.</summary>
    public string CountText => CountTextOf(Items.Count);

    internal static string CountTextOf(int count) => PromptQueueModel.CountTextOf(count);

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
    public bool CanChange(QueuedPrompt? item) => item is not null && model.CanChange(item.Id);

    /// <summary>Moves <paramref name="item"/> to <paramref name="index"/> among the others (0 is first). False when it is sending or gone.</summary>
    public bool Move(QueuedPrompt item, int index) => model.Move(item.Id, index);

    /// <summary>Moves <paramref name="item"/> <paramref name="by"/> places (negative is earlier); false at either end, or when it can't change.</summary>
    public bool MoveBy(QueuedPrompt item, int by) => model.MoveBy(item.Id, by);

    /// <summary>Replaces <paramref name="item"/>'s text with <paramref name="text"/>; false when it is sending or gone, or the text is
    /// blank or unchanged.</summary>
    public bool Edit(QueuedPrompt item, string text) => model.Edit(item.Id, text);

    /// <summary>Cancels <paramref name="item"/>; false when it is sending or gone.</summary>
    public bool Cancel(QueuedPrompt item) => model.Cancel(item.Id);

    private PromptComposeBox? compose;

    /// <summary>The compose box's draft for this CLI (M.ORCH-T3335), kept while its pane is shown.</summary>
    public PromptComposeBox Compose => compose ??= new PromptComposeBox(this);

    /// <summary>Stores <paramref name="bytes"/> as an image of this CLI's queue (<see cref="PromptImages.Put"/>).</summary>
    internal QueuedImage PutImage(byte[] bytes, string? ext, int maxBytes, string? cacheDir = null) =>
        model.PutImage(bytes, ext, maxBytes, cacheDir);

    /// <summary>Queues <paramref name="text"/> with <paramref name="images"/> at the end of this CLI's queue, as <paramref name="by"/>.</summary>
    internal QueuedPrompt Add(string text, string by, IReadOnlyList<QueuedImage> images) => model.Add(text, by, images);

    /// <summary>Brings <see cref="Items"/> to the replica's queue with the fewest collection changes: items gone are removed, the rest
    /// moved into place, new or changed ones inserted or replaced.</summary>
    public void Refresh()
    {
        if (disposed) return;
        var before = Items.Count;
        var want = model.Items;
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
        model.Changed -= Refresh;
        model.Dispose();
    }

    private static void OnUiThread(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(action);
        else action();
    }
}
