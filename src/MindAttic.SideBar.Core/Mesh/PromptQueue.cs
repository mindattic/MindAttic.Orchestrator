using System.Text.Json;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// One prompt waiting in a CLI's queue (M.ORCH-T3132): its item id, the text to deliver, its fractional order key
/// (<see cref="FractionalIndex"/>), who queued it, when, its state (<see cref="PromptQueue.Queued"/> or
/// <see cref="PromptQueue.Sending"/>) and the images it carries. It is the JSON value of the shared row <c>queue/{sessionId}/{id}</c>.
/// </summary>
public sealed record QueuedPrompt(string Id, string Text, string Order, string By, DateTime At, string State)
{
    /// <summary>Whether the sender has taken it (it can no longer be edited).</summary>
    public bool IsSending => State == PromptQueue.Sending;

    /// <summary>The mesh machine that took it for sending (M.ORCH-T3134), so one that crashed mid-send knows its own leftover on
    /// restart; null while queued.</summary>
    public string? Node { get; init; }

    /// <summary>The images it carries (M.ORCH-T3333), in the order its text names them; each one's bytes are the row
    /// <c>queueimg/{sessionId}/{sha256}</c> (<see cref="PromptImages"/>). Empty for a prompt queued before images.</summary>
    public IReadOnlyList<QueuedImage> Images { get; init; } = [];

    public bool Equals(QueuedPrompt? other) =>
        other is not null && Id == other.Id && Text == other.Text && Order == other.Order && By == other.By && At == other.At
        && State == other.State && Node == other.Node && Images.SequenceEqual(other.Images);

    public override int GetHashCode() => HashCode.Combine(Id, Text, Order, By, At, State, Node, Images.Count);
}

/// <summary>One image a <see cref="QueuedPrompt"/> carries (M.ORCH-T3333): the SHA-256 of its bytes (lower-case hex), its file
/// extension and its size in bytes. The bytes themselves are the shared row <c>queueimg/{sessionId}/{Sha256}</c>.</summary>
public sealed record QueuedImage(string Sha256, string Ext, long Bytes);

/// <summary>
/// The per-CLI prompt queue kept in the shared UI state (docs/MESH_ARCHITECTURE.md j.5, M.ORCH-T3120/M.ORCH-T3132): each item is
/// one <c>queue/{sessionId}/{itemId}</c> row holding a <see cref="QueuedPrompt"/>, so the queue syncs to every node and survives a
/// restart with the replica. <see cref="Items(IReadOnlyDictionary{string, MeshUiState.Row}, string)"/> reads a CLI's queue in
/// order; the rest write through <see cref="MeshUiReplica.Edit"/>, one row per change: adding writes a key after the last item's,
/// moving writes one between the new neighbours', and cancelling or removing a delivered item writes a tombstone.
/// </summary>
public static class PromptQueue
{
    /// <summary>Waiting to be delivered: may still be edited, moved or cancelled.</summary>
    public const string Queued = "queued";

    /// <summary>Taken by the node delivering it.</summary>
    public const string Sending = "sending";

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    /// <summary><paramref name="prompt"/> as the row's JSON value.</summary>
    public static string ToJson(QueuedPrompt prompt) => JsonSerializer.Serialize(prompt with { At = prompt.At.ToUniversalTime() }, json);

    /// <summary>The prompt a row's JSON value holds; null when it isn't one (bad JSON, no id, a bad order key or state).</summary>
    public static QueuedPrompt? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return JsonSerializer.Deserialize<QueuedPrompt>(value, json) is { } p
                && !string.IsNullOrEmpty(p.Id) && p.Text is not null && FractionalIndex.IsValid(p.Order)
                && p.State is Queued or Sending
                ? p with { By = p.By ?? "", Images = [.. (p.Images ?? []).Where(i => i is { Sha256.Length: > 0 })] }
                : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The items of <paramref name="sessionId"/>'s queue held in <paramref name="rows"/> (a replica's
    /// <see cref="MeshUiReplica.Rows"/>), tombstones and unreadable rows left out, in queue order
    /// (<see cref="FractionalIndex.Compare"/>, ties by row key).</summary>
    public static IReadOnlyList<QueuedPrompt> Items(IReadOnlyDictionary<string, MeshUiState.Row> rows, string sessionId)
    {
        var prefix = MeshUiKeys.QueuePrefix(sessionId);
        var items = new List<(string Key, QueuedPrompt Prompt)>();
        foreach (var (key, row) in rows)
            if (!row.Deleted && key.StartsWith(prefix, StringComparison.Ordinal) && Parse(row.Value) is { } p && p.Id == key[prefix.Length..])
                items.Add((key, p));
        items.Sort((a, b) => FractionalIndex.Compare(a.Prompt.Order, a.Key, b.Prompt.Order, b.Key));
        return [.. items.Select(i => i.Prompt)];
    }

    /// <summary>The items of <paramref name="sessionId"/>'s queue as <paramref name="replica"/> shows them, pending edits included.</summary>
    public static IReadOnlyList<QueuedPrompt> Items(MeshUiReplica replica, string sessionId) => Items(replica.Rows, sessionId);

    /// <summary>One item of <paramref name="sessionId"/>'s queue; null when it isn't there (never added, cancelled or delivered).</summary>
    public static QueuedPrompt? Get(MeshUiReplica replica, string sessionId, string itemId) =>
        Parse(replica.Value(MeshUiKeys.QueueItem(sessionId, itemId))) is { } p && p.Id == itemId ? p : null;

    /// <summary>Queues <paramref name="text"/> at the end of <paramref name="sessionId"/>'s queue, as <paramref name="by"/>, with
    /// <paramref name="images"/> (each already stored by <see cref="PromptImages.Put"/>), and answers the item.</summary>
    public static QueuedPrompt Add(MeshUiReplica replica, string sessionId, string text, string by, DateTime? at = null, IReadOnlyList<QueuedImage>? images = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var items = Items(replica, sessionId);
        var order = FractionalIndex.After(items.Count > 0 ? items[^1].Order : null);
        var prompt = new QueuedPrompt(Guid.NewGuid().ToString("N"), text, order, by ?? "", (at ?? DateTime.UtcNow).ToUniversalTime(), Queued)
        {
            Images = [.. images ?? []],
        };
        Write(replica, sessionId, prompt);
        return prompt;
    }

    /// <summary>Moves item <paramref name="itemId"/> to position <paramref name="index"/> (0 is first; past the end is last) among the
    /// others, writing an order key between its new neighbours'. Answers the moved item; null when it isn't queued.</summary>
    public static QueuedPrompt? Move(MeshUiReplica replica, string sessionId, string itemId, int index)
    {
        var items = Items(replica, sessionId);
        var item = items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return null;
        var others = items.Where(i => i.Id != itemId).ToList();
        var at = Math.Clamp(index, 0, others.Count);
        var before = at > 0 ? others[at - 1].Order : null;
        // Two items queued at once on two nodes can tie; the new key then goes just past the tie, before the next distinct key.
        var after = others.Skip(at).Select(o => o.Order).FirstOrDefault(o => before is null || string.CompareOrdinal(o, before) > 0);
        var order = FractionalIndex.Between(before, after);
        var moved = item with { Order = order };
        Write(replica, sessionId, moved);
        return moved;
    }

    /// <summary>Replaces item <paramref name="itemId"/>'s text, keeping its place. Answers the edited item; null when it isn't there
    /// or is already <see cref="Sending"/>.</summary>
    public static QueuedPrompt? Edit(MeshUiReplica replica, string sessionId, string itemId, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Get(replica, sessionId, itemId) is not { IsSending: false } item) return null;
        var edited = item with { Text = text };
        Write(replica, sessionId, edited);
        return edited;
    }

    /// <summary>Cancels item <paramref name="itemId"/> before it is sent, leaving a tombstone, and drops the image rows no other
    /// item names. Answers whether it was queued.</summary>
    public static bool Cancel(MeshUiReplica replica, string sessionId, string itemId)
    {
        if (Get(replica, sessionId, itemId) is not { IsSending: false } item) return false;
        replica.Edit(MeshUiKeys.QueueItem(sessionId, itemId), null);
        if (item.Images.Count > 0) PromptImages.DropUnreferenced(replica, sessionId);
        return true;
    }

    /// <summary>Marks item <paramref name="itemId"/> as taken by its sender, stamped with <paramref name="node"/> (the machine
    /// delivering it). Answers the item; null when it isn't there. One already sending is answered as it is.</summary>
    public static QueuedPrompt? MarkSending(MeshUiReplica replica, string sessionId, string itemId, string? node = null)
    {
        if (Get(replica, sessionId, itemId) is not { } item) return null;
        if (item.IsSending) return item;
        var sending = item with { State = Sending, Node = node };
        Write(replica, sessionId, sending);
        return sending;
    }

    /// <summary>Puts an item <paramref name="node"/> took for sending back in its place in the queue, nothing of it typed
    /// (M.ORCH-T5551). Answers whether it did.</summary>
    public static bool Release(MeshUiReplica replica, string sessionId, string itemId, string node)
    {
        if (Get(replica, sessionId, itemId) is not { IsSending: true } item || !string.Equals(item.Node, node, StringComparison.OrdinalIgnoreCase)) return false;
        Write(replica, sessionId, item with { State = Queued, Node = null });
        return true;
    }

    /// <summary>Removes item <paramref name="itemId"/> once delivered (or given up), whatever its state, leaving a tombstone, and
    /// drops the image rows no other item names. Answers whether it was there.</summary>
    public static bool Remove(MeshUiReplica replica, string sessionId, string itemId)
    {
        if (Get(replica, sessionId, itemId) is not { } item) return false;
        replica.Edit(MeshUiKeys.QueueItem(sessionId, itemId), null);
        if (item.Images.Count > 0) PromptImages.DropUnreferenced(replica, sessionId);
        return true;
    }

    /// <summary>Moves the queued (not yet <see cref="Sending"/>) items <paramref name="itemIds"/> of <paramref name="fromSession"/>'s
    /// queue to the end of <paramref name="toSession"/>'s (M.ORCH-T5330), in their source order, each keeping its id, text, who and
    /// when and its images: each image's row is copied to the target's queue first, then the source item is tombstoned and the
    /// source's image rows no other item names are dropped. Ids not queued there (or already sending) are skipped. Answers the
    /// items as they now stand in the target queue; empty when nothing moved or both sessions are the same.</summary>
    public static IReadOnlyList<QueuedPrompt> Transfer(MeshUiReplica replica, string fromSession, string toSession, IEnumerable<string> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (string.Equals(fromSession, toSession, StringComparison.Ordinal)) return [];
        var wanted = itemIds.ToHashSet(StringComparer.Ordinal);
        var picked = Items(replica, fromSession).Where(i => !i.IsSending && wanted.Contains(i.Id)).ToList();
        if (picked.Count == 0) return [];
        var target = Items(replica, toSession);
        var last = target.Count > 0 ? target[^1].Order : null;
        var moved = new List<QueuedPrompt>(picked.Count);
        var images = false;
        foreach (var item in picked)
        {
            foreach (var image in item.Images)
            {
                var key = MeshUiKeys.QueueImageKey(toSession, image.Sha256);
                if (replica.Value(key) is null && replica.Value(MeshUiKeys.QueueImageKey(fromSession, image.Sha256)) is { Length: > 0 } bytes)
                    replica.Edit(key, bytes);
            }
            // A target item with the same id (one moved there before and back) would be overwritten; give this one a new id then.
            var id = Get(replica, toSession, item.Id) is null ? item.Id : Guid.NewGuid().ToString("N");
            last = FractionalIndex.After(last);
            var copy = item with { Id = id, Order = last, Node = null };
            Write(replica, toSession, copy);
            replica.Edit(MeshUiKeys.QueueItem(fromSession, item.Id), null);
            images |= item.Images.Count > 0;
            moved.Add(copy);
        }
        if (images) PromptImages.DropUnreferenced(replica, fromSession);
        return moved;
    }

    private static void Write(MeshUiReplica replica, string sessionId, QueuedPrompt prompt) =>
        replica.Edit(MeshUiKeys.QueueItem(sessionId, prompt.Id), ToJson(prompt));
}
