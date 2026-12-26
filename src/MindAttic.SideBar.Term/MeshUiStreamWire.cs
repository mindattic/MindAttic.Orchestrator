using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Term;

/// <summary>One shared UI field as <c>GET /mesh/ui/stream</c> carries it (M.ORCH-T3030): the store's <c>mesh_ui_state</c> row, its
/// JSON value null on a tombstone.</summary>
public sealed record MeshUiWireRow
{
    [JsonPropertyName("scope")] public string Scope { get; init; } = "";
    [JsonPropertyName("key")] public string Key { get; init; } = "";
    [JsonPropertyName("value")] public string? Value { get; init; }
    [JsonPropertyName("deleted")] public bool Deleted { get; init; }
    [JsonPropertyName("rev")] public long Rev { get; init; }
    [JsonPropertyName("opId")] public Guid OpId { get; init; }
    [JsonPropertyName("setBy")] public string SetBy { get; init; } = "";
    [JsonPropertyName("setByUser")] public string? SetByUser { get; init; }
    [JsonPropertyName("setAt")] public DateTime SetAt { get; init; }
}

/// <summary>The client's opening message: the restore epoch and the highest revision it holds (0: none, so a snapshot).</summary>
public sealed record MeshUiStreamHello
{
    [JsonPropertyName("epoch")] public long Epoch { get; init; }
    [JsonPropertyName("watermark")] public long Watermark { get; init; }

    /// <summary>Whether the client reads topics messages (M.ORCH-T5753); an older one, which would take them for batches, never says so.</summary>
    [JsonPropertyName("topics")] public bool Topics { get; init; }
}

/// <summary>Every message the server sends: the rows above <see cref="From"/> up to <see cref="To"/> in restore epoch
/// <see cref="Epoch"/>, in revision order. <see cref="From"/> 0 is a whole snapshot, which replaces the client's replica rather than
/// merging into it (the shape of the store's own batch, so the catch-up and the live rows are one path).</summary>
public sealed record MeshUiStreamBatch
{
    [JsonPropertyName("epoch")] public long Epoch { get; init; }
    [JsonPropertyName("from")] public long From { get; init; }
    [JsonPropertyName("to")] public long To { get; init; }
    [JsonPropertyName("rows")] public IReadOnlyList<MeshUiWireRow> Rows { get; init; } = [];

    [JsonIgnore] public bool IsSnapshot => From == 0;
}

/// <summary>
/// The wire of <c>GET /mesh/ui/stream</c> (docs/research/MESH_UI_SYNC.md 3.5 stage 2, M.ORCH-T3030): a WebSocket of UTF-8 JSON text
/// messages. The client sends one <see cref="MeshUiStreamHello"/>; the server answers with the catch-up from it, then a
/// <see cref="MeshUiStreamBatch"/> each time rows above what it last sent commit, a snapshot whenever the restore epoch changed.
/// Between them, to a client whose hello asks for <see cref="MeshUiStreamHello.Topics"/>, it sends topics messages (M.ORCH-T5753,
/// Core's <c>PeerTopics</c>); the client may send the same after its hello, with its own machine's.
/// </summary>
public static class MeshUiStreamWire
{
    /// <summary>The endpoint's path.</summary>
    public const string Path = "/mesh/ui/stream";

    /// <summary>The longest hello the server reads, in bytes.</summary>
    public const int MaxHelloBytes = 4096;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Write(MeshUiStreamHello hello) => JsonSerializer.Serialize(hello, Options);

    public static string Write(MeshUiStreamBatch batch) => JsonSerializer.Serialize(batch, Options);

    /// <summary>The hello <paramref name="json"/> holds; null when it isn't one or names a negative epoch or watermark.</summary>
    public static MeshUiStreamHello? ParseHello(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<MeshUiStreamHello>(json, Options) is { Epoch: >= 0, Watermark: >= 0 } hello ? hello : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The batch <paramref name="json"/> holds; null when it isn't one.</summary>
    public static MeshUiStreamBatch? ParseBatch(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<MeshUiStreamBatch>(json, Options); }
        catch (JsonException) { return null; }
    }
}
