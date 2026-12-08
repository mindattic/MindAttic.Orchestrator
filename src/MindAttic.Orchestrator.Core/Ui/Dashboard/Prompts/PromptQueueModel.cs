using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Prompts;

/// <summary>
/// One CLI's prompt queue with no WPF (M.ORCH-T3685, from the dashboard's PromptQueueViewModel, M.ORCH-T3166/T3167):
/// <see cref="Items"/> is <see cref="PromptQueue.Items(MeshUiReplica, string)"/> for <see cref="SessionId"/>, and <see cref="Changed"/>
/// is raised through the scheduler whenever one of that CLI's <c>queue/{sessionId}/</c> rows changes (the replica raises on whichever
/// thread applied the change), so an item queued, moved, edited, cancelled or delivered on any mesh node shows. Moving, editing,
/// cancelling and delivering now each write one <see cref="PromptCommands"/> edit and refuse an item already being sent.
/// </summary>
public sealed class PromptQueueModel : IDisposable
{
    private readonly MeshUiReplica replica;
    private readonly string prefix;
    private readonly Action<Action> dispatch;
    private bool disposed;

    /// <summary>Follows <paramref name="sessionId"/>'s queue in <paramref name="replica"/>, raising <see cref="Changed"/> through
    /// <paramref name="scheduler"/>.</summary>
    public PromptQueueModel(MeshUiReplica replica, string sessionId, IUiScheduler scheduler)
        : this(replica, sessionId, (scheduler ?? throw new ArgumentNullException(nameof(scheduler))).Post) { }

    /// <summary>Follows <paramref name="sessionId"/>'s queue in <paramref name="replica"/>; <paramref name="dispatch"/> runs each
    /// <see cref="Changed"/> where the caller's shown state lives (a test runs it at once).</summary>
    public PromptQueueModel(MeshUiReplica replica, string sessionId, Action<Action> dispatch)
    {
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        ArgumentNullException.ThrowIfNull(dispatch);
        this.replica = replica;
        this.dispatch = dispatch;
        SessionId = sessionId;
        prefix = MeshUiKeys.QueuePrefix(sessionId);
        replica.Changed += OnChanged;
    }

    /// <summary>The CLI whose queue this is (a local pane's session id, or a mirrored pane's remote one).</summary>
    public string SessionId { get; }

    /// <summary>Raised, through the dispatch, after this CLI's queue changed.</summary>
    public event Action? Changed;

    /// <summary>The queue in delivery order, read now.</summary>
    public IReadOnlyList<QueuedPrompt> Items => PromptQueue.Items(replica, SessionId);

    /// <summary>The queue as the dashboard shows it.</summary>
    public PromptQueueState State
    {
        get
        {
            var items = Items;
            return new(SessionId, items, CountTextOf(items.Count));
        }
    }

    /// <summary>"N queued" while anything waits; empty otherwise.</summary>
    public static string CountTextOf(int count) => count > 0 ? $"{count} queued" : "";

    /// <summary>Whether item <paramref name="itemId"/> may still be moved, edited or cancelled: it is in this queue and not yet sending.</summary>
    public bool CanChange(string? itemId) => PromptCommands.CanChange(replica, SessionId, itemId);

    /// <summary>Moves item <paramref name="itemId"/> to <paramref name="index"/> among the others (0 is first). False when it is sending or gone.</summary>
    public bool Move(string itemId, int index) => PromptCommands.Reorder(replica, new(SessionId, itemId, index));

    /// <summary>Moves item <paramref name="itemId"/> <paramref name="by"/> places (negative is earlier); false at either end, or when it
    /// can't change.</summary>
    public bool MoveBy(string itemId, int by)
    {
        var items = Items;
        var at = -1;
        for (var i = 0; i < items.Count; i++)
            if (items[i].Id == itemId) { at = i; break; }
        var to = at + by;
        return at >= 0 && to >= 0 && to < items.Count && Move(itemId, to);
    }

    /// <summary>Replaces item <paramref name="itemId"/>'s text with <paramref name="text"/>; false when it is sending or gone, or the
    /// text is blank or unchanged.</summary>
    public bool Edit(string itemId, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || PromptQueue.Get(replica, SessionId, itemId) is not { IsSending: false } now || now.Text == text) return false;
        return PromptQueue.Edit(replica, SessionId, itemId, text) is not null;
    }

    /// <summary>Cancels item <paramref name="itemId"/>; false when it is sending or gone.</summary>
    public bool Cancel(string itemId) => PromptCommands.Remove(replica, new(SessionId, itemId));

    /// <summary>Puts item <paramref name="itemId"/> first, the next one delivered; false when it is sending or gone.</summary>
    public bool DeliverNow(string itemId) => PromptCommands.DeliverNow(replica, new(SessionId, itemId));

    /// <summary>Stores <paramref name="bytes"/> as an image of this CLI's queue (<see cref="PromptImages.Put"/>).</summary>
    public QueuedImage PutImage(byte[] bytes, string? ext, int maxBytes, string? cacheDir = null) =>
        PromptImages.Put(replica, SessionId, bytes, ext, maxBytes, cacheDir);

    /// <summary>Queues <paramref name="text"/> with <paramref name="images"/> at the end of this CLI's queue, as <paramref name="by"/>.</summary>
    public QueuedPrompt Add(string text, string by, IReadOnlyList<QueuedImage> images) =>
        PromptQueue.Add(replica, SessionId, text, by, images: images);

    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        if (!disposed && change.Key.StartsWith(prefix, StringComparison.Ordinal)) dispatch(Raise);
    }

    private void Raise()
    {
        if (!disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        replica.Changed -= OnChanged;
    }
}
