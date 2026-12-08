using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Blazor.Host;

/// <summary>
/// The contract slices the pages show (M.ORCH-T4204, docs/electron/protocol.md section 4): each watched state path's last
/// value, kept current from <c>state.snapshot</c> and <c>state.patch</c>. A path is wanted while something watches it and
/// dropped when nothing does, so a hidden page costs nothing. A watcher hears of changes at most once per
/// <see cref="OrchestratorClientOptions.UiPatchBatchMs"/>. The RFC 6902 patching is written here until the MAUI kit has it
/// (M.COMP-T503).
/// </summary>
public sealed class SliceStore(OrchestratorClientOptions options) : IDisposable
{
    private sealed class Entry
    {
        public readonly List<Action> Watchers = [];
        public JsonNode? Value;
        public long Seq;
        public bool Held;
        public object? Typed;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    private Timer? _flush;
    private bool _armed;
    private bool _disposed;

    /// <summary>A path got its first watcher.</summary>
    public event Action<string>? Wanted;

    /// <summary>A path lost its last watcher; its value is dropped.</summary>
    public event Action<string>? Unwanted;

    /// <summary>A patch for a path did not follow the value held; the path needs a fresh snapshot.</summary>
    public event Action<string>? Gap;

    /// <summary>The epoch of the host the values came from; null when none is held.</summary>
    public string? Epoch { get; private set; }

    /// <summary>Every path watched now.</summary>
    public IReadOnlyList<string> Paths
    {
        get { lock (_gate) return [.. _entries.Keys]; }
    }

    /// <summary>The seq of every watched path whose value is held, for <c>state.resume</c>.</summary>
    public IReadOnlyDictionary<string, long> Seqs
    {
        get { lock (_gate) return _entries.Where(e => e.Value.Held).ToDictionary(e => e.Key, e => e.Value.Seq, StringComparer.Ordinal); }
    }

    /// <summary>
    /// Watches a state path until the result is disposed. <paramref name="changed"/> runs on a pool thread, at most once
    /// per <see cref="OrchestratorClientOptions.UiPatchBatchMs"/>; a component passes its own
    /// <c>InvokeAsync(StateHasChanged)</c>.
    /// </summary>
    public IDisposable Watch(string path, Action changed)
    {
        bool first;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            first = !_entries.TryGetValue(path, out var entry);
            if (first) _entries[path] = entry = new Entry();
            entry!.Watchers.Add(changed);
        }
        if (first) Wanted?.Invoke(path);
        return new Watching(this, path, changed);
    }

    /// <summary>The path's value as its contract record; default until its first snapshot or when nothing watches it.</summary>
    public T? Get<T>(string path)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(path, out var entry) || !entry.Held) return default;
            if (entry.Typed is T typed) return typed;
            var value = entry.Value.Deserialize<T>(OrchestratorClient.Json);
            entry.Typed = value;
            return value;
        }
    }

    /// <summary>The path's seq, or null when no value is held.</summary>
    public long? Seq(string path)
    {
        lock (_gate) return _entries.TryGetValue(path, out var entry) && entry.Held ? entry.Seq : null;
    }

    /// <summary>Takes a <c>state.snapshot</c>; one for a path nothing watches is ignored.</summary>
    public void Snapshot(string path, string epoch, long seq, JsonNode? value)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(path, out var entry)) return;
            if (Epoch != epoch)
            {
                foreach (var other in _entries.Values) other.Held = false;
                Epoch = epoch;
            }
            entry.Value = value;
            entry.Seq = seq;
            entry.Held = true;
            entry.Typed = null;
            Dirty(path);
        }
    }

    /// <summary>
    /// Takes a <c>state.patch</c>. One at or before the seq held is dropped; one that skips a seq, or that does not apply,
    /// raises <see cref="Gap"/> and the value is held back until its snapshot.
    /// </summary>
    public void Patch(string path, long seq, JsonArray ops)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(path, out var entry) || !entry.Held || seq <= entry.Seq) return;
            var applied = seq == entry.Seq + 1;
            if (applied)
            {
                try
                {
                    entry.Value = Apply(entry.Value, ops);
                    entry.Seq = seq;
                    entry.Typed = null;
                    Dirty(path);
                }
                catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or NullReferenceException)
                {
                    applied = false;
                }
            }
            if (applied) return;
            entry.Held = false;
        }
        Gap?.Invoke(path);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _entries.Clear();
            _dirty.Clear();
            _flush?.Dispose();
            _flush = null;
        }
    }

    private void Dirty(string path)
    {
        _dirty.Add(path);
        if (_armed || _disposed) return;
        _armed = true;
        _flush ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _flush.Change(Math.Max(0, options.UiPatchBatchMs), Timeout.Infinite);
    }

    private void Flush()
    {
        List<Action> watchers;
        lock (_gate)
        {
            _armed = false;
            watchers = [.. _dirty.SelectMany(path => _entries.TryGetValue(path, out var entry) ? entry.Watchers : [])];
            _dirty.Clear();
        }
        foreach (var watcher in watchers) watcher();
    }

    private void Unwatch(string path, Action changed)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(path, out var entry) || !entry.Watchers.Remove(changed) || entry.Watchers.Count > 0) return;
            _entries.Remove(path);
            if (_entries.Count == 0) Epoch = null;
        }
        Unwanted?.Invoke(path);
    }

    private sealed class Watching(SliceStore store, string path, Action changed) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) store.Unwatch(path, changed);
        }
    }

    /// <summary>Applies RFC 6902 operations to <paramref name="root"/> in place and returns the new root.</summary>
    internal static JsonNode? Apply(JsonNode? root, JsonArray ops)
    {
        foreach (var item in ops)
        {
            var op = item as JsonObject ?? throw new InvalidOperationException("A patch operation is not an object.");
            var kind = op["op"]?.GetValue<string>();
            var path = op["path"]?.GetValue<string>() ?? throw new InvalidOperationException("A patch operation has no path.");
            switch (kind)
            {
                case "add":
                    root = Put(root, path, op["value"]?.DeepClone(), insert: true);
                    break;
                case "replace":
                    root = Put(root, path, op["value"]?.DeepClone(), insert: false);
                    break;
                case "remove":
                    Take(ref root, path);
                    break;
                case "move":
                    var moved = Take(ref root, From(op));
                    root = Put(root, path, moved, insert: true);
                    break;
                case "copy":
                    root = Put(root, path, At(root, From(op))?.DeepClone(), insert: true);
                    break;
                case "test":
                    if (!JsonNode.DeepEquals(At(root, path), op["value"])) throw new InvalidOperationException($"The test at {path} failed.");
                    break;
                default:
                    throw new InvalidOperationException($"Unknown patch operation {kind}.");
            }
        }
        return root;
    }

    private static string From(JsonObject op) =>
        op["from"]?.GetValue<string>() ?? throw new InvalidOperationException("A patch operation has no from.");

    private static JsonNode? Put(JsonNode? root, string pointer, JsonNode? value, bool insert)
    {
        if (pointer.Length == 0) return value;
        var (parent, key) = Parent(root, pointer);
        switch (parent)
        {
            case JsonObject parentObject:
                if (!insert && !parentObject.ContainsKey(key)) throw new InvalidOperationException($"Nothing is at {pointer}.");
                parentObject[key] = value;
                break;
            case JsonArray array when insert && key == "-":
                array.Add(value);
                break;
            case JsonArray array when insert:
                array.Insert(Index(key), value);
                break;
            case JsonArray array:
                array[Index(key)] = value;
                break;
            default:
                throw new InvalidOperationException($"Nothing holds {pointer}.");
        }
        return root;
    }

    private static JsonNode? Take(ref JsonNode? root, string pointer)
    {
        if (pointer.Length == 0)
        {
            var all = root;
            root = null;
            return all;
        }
        var (parent, key) = Parent(root, pointer);
        switch (parent)
        {
            case JsonObject parentObject when parentObject.TryGetPropertyValue(key, out var taken):
                parentObject.Remove(key);
                return taken;
            case JsonArray array:
                var index = Index(key);
                var item = array[index];
                array.RemoveAt(index);
                return item;
            default:
                throw new InvalidOperationException($"Nothing is at {pointer}.");
        }
    }

    private static (JsonNode? Parent, string Key) Parent(JsonNode? root, string pointer)
    {
        var cut = pointer.LastIndexOf('/');
        if (cut < 0) throw new InvalidOperationException($"{pointer} is not a JSON pointer.");
        return (At(root, pointer[..cut]), Unescape(pointer[(cut + 1)..]));
    }

    private static JsonNode? At(JsonNode? root, string pointer)
    {
        if (pointer.Length == 0) return root;
        if (pointer[0] != '/') throw new InvalidOperationException($"{pointer} is not a JSON pointer.");
        var node = root;
        foreach (var token in pointer[1..].Split('/'))
        {
            node = node switch
            {
                JsonObject o when o.TryGetPropertyValue(Unescape(token), out var child) => child,
                JsonArray a => a[Index(token)],
                _ => throw new InvalidOperationException($"Nothing is at {pointer}."),
            };
        }
        return node;
    }

    private static int Index(string token) => int.Parse(token, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string Unescape(string token) => token.Replace("~1", "/").Replace("~0", "~");
}
