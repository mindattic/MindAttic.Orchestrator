using System.Collections.ObjectModel;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// One CLI pane's prompt queue as the dashboard shows it (M.ORCH-T3166): <see cref="Items"/> is <see cref="PromptQueue.Items(MeshUiReplica, string)"/>
/// for <see cref="SessionId"/>, kept current from <see cref="MeshUiReplica.Changed"/> on that CLI's <c>queue/{sessionId}/</c> rows,
/// re-read on the UI thread (the replica raises on whichever thread applied the change), so an item queued, moved, edited, cancelled
/// or delivered on any mesh node shows here too. <see cref="CountText"/> is what the CLI tab shows beside its badge.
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
