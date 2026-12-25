using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Ui;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The chats each machine has open (M.ORCH-T4729, part of M.ORCH-T4728): each node writes its own <c>chats/{machine}</c> row through
/// its <see cref="MeshUiReplica"/>, so the other dashboards can list them, as a list of <c>{chatId, login, cwd, title, status, provider?}</c>.
/// It carries only what a sidebar row shows, never a chat's content. A node rewrites the row only when that list changes and
/// clears it once it has no chats.
/// </summary>
public static class MeshChats
{
    /// <summary>One chat of <see cref="Entry.Machine"/>'s; <see cref="Provider"/> is the engine it runs, left out for Claude and by
    /// an older node (M.ORCH-T5620).</summary>
    public sealed record Chat(string ChatId, string Login, string Cwd, string Title, ChatStatus Status,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null);

    /// <summary>One node's published chats.</summary>
    public sealed record Entry(string Machine, IReadOnlyList<Chat> Chats);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    /// <summary>The chats of <paramref name="rows"/> as the row holds them, in chat id order.</summary>
    public static IReadOnlyList<Chat> Of(IEnumerable<ChatRow> rows) =>
        [.. rows.Select(r => new Chat(r.ChatId, r.Login, r.Cwd, r.Title, r.Status, r.Provider)).DistinctBy(c => c.ChatId, StringComparer.Ordinal)
            .OrderBy(c => c.ChatId, StringComparer.Ordinal)];

    /// <summary>The row's JSON value for <paramref name="chats"/>.</summary>
    public static string Value(IEnumerable<Chat> chats) => JsonSerializer.Serialize(chats.ToArray(), json);

    /// <summary><paramref name="machine"/>'s entry from its row's value; null for none, a tombstone or one that doesn't parse.</summary>
    public static Entry? Parse(string machine, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return JsonSerializer.Deserialize<Chat[]>(value, json) is { } chats
                ? new(machine, [.. chats.Where(c => c is not null && !string.IsNullOrEmpty(c.ChatId))]) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Every other node's chats in <paramref name="rows"/> (a replica's, M.ORCH-T4730): not <paramref name="self"/> and,
    /// when <paramref name="members"/> is given, still in the mesh; in machine order. Whether that machine is online is the
    /// sidebar's own rule, as for its terminal CLIs.</summary>
    public static IReadOnlyList<Entry> Others(IReadOnlyDictionary<string, MeshUiState.Row> rows, string? self, IEnumerable<string>? members = null)
    {
        var inMesh = members?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. rows.Values
            .Where(r => !r.Deleted && r.Key.StartsWith(MeshUiKeys.Chats, StringComparison.Ordinal))
            .Select(r => Parse(r.Key[MeshUiKeys.Chats.Length..], r.Value))
            .OfType<Entry>()
            .Where(e => !string.Equals(e.Machine, self, StringComparison.OrdinalIgnoreCase) && (inMesh is null || inMesh.Contains(e.Machine)))
            .OrderBy(e => e.Machine, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The chats of <paramref name="chats"/> that belong under <paramref name="login"/>: ChatHost's global login "" is the API
    /// key's, as the renderer's <c>chatsOn</c> matches it.</summary>
    public static IEnumerable<Chat> On(IEnumerable<Chat> chats, string login)
    {
        var key = Billing.ApiKeyPerson.Is(login) ? "" : login;
        return chats.Where(c => string.Equals(c.Login, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Publishes <paramref name="source"/>'s chats now and on each change, when this machine is in a mesh
    /// (<see cref="MeshConfig.Load"/>), through <paramref name="ui"/>'s replica, then ticks it; the writes run on the thread pool,
    /// one after another in order. Never throws.
    /// </summary>
    public static void Follow(UiSliceValue<ChatsSlice> source, Func<MeshUiFollower> ui)
    {
        var gate = new Lock();
        var write = Task.CompletedTask;
        Publisher? publisher = null;
        void Changed()
        {
            lock (gate)
                write = write.ContinueWith(_ =>
                {
                    try
                    {
                        if (publisher is null)
                        {
                            if (MeshConfig.Load()?.Machine is not { Length: > 0 } machine) return;
                            publisher = new(ui().Replica, machine);
                        }
                        if (publisher.Publish(source.Value.Chats)) ui().Tick();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        OrchestratorLog.For("Dashboard").Error(ex, "Publishing this machine's chats to the mesh failed; contained");
                    }
                }, TaskScheduler.Default);
        }
        source.Changed += Changed;
        Changed();
    }

    /// <summary>Writes one machine's <c>chats/{machine}</c> row through a replica: only when its list of chats changed, and a
    /// tombstone once it has none (only when a row of its stands).</summary>
    public sealed class Publisher(MeshUiReplica replica, string machine)
    {
        private readonly Lock gate = new();
        private IReadOnlyList<Chat> chats = [];

        /// <summary>The key it writes.</summary>
        public string Key { get; } = MeshUiKeys.ChatsKey(machine);

        /// <summary>Publishes <paramref name="rows"/>, or clears the row when there are none; true when it wrote.</summary>
        public bool Publish(IEnumerable<ChatRow> rows)
        {
            var list = Of(rows);
            if (replica.KeptHere is { } kept) list = [.. list.Where(kept.Chat)];
            if (list.Count == 0) return Clear();
            lock (gate)
            {
                if (replica.Value(Key) is not null && list.SequenceEqual(chats)) return false;
                chats = list;
            }
            replica.Edit(Key, Value(list));
            return true;
        }

        /// <summary>Removes this machine's row; true when one stood.</summary>
        public bool Clear()
        {
            lock (gate)
            {
                chats = [];
                if (replica.Value(Key) is null) return false;
            }
            replica.Edit(Key, null);
            return true;
        }
    }
}
