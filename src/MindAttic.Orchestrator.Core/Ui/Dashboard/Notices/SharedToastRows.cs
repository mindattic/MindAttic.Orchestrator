using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>One shared toast as stored (M.ORCH-T3118): its title (without the tab tag), text, palette kind (working, waiting,
/// tickets, quiet, over or other), when it was raised (UTC), its lifetime in seconds (null: the default), the repo whose card it
/// opens, the one ticket it is about, the dashboard tab (login) it was raised on, and the peer CLI it opens.</summary>
public sealed record ToastRow(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("at")] DateTime At,
    [property: JsonPropertyName("lifetime")] double? LifetimeSeconds = null,
    [property: JsonPropertyName("repo")] string? Repo = null,
    [property: JsonPropertyName("ticket")] string? Ticket = null,
    [property: JsonPropertyName("tab")] string? Tab = null,
    [property: JsonPropertyName("peer")] string? Peer = null);

/// <summary>
/// Toasts shared across the mesh (M.ORCH-T3118): each toast a dashboard raises is published as <c>banner/toast-{id}</c>, a JSON
/// <see cref="ToastRow"/>, through the shared UI replica. Every node applies the same rule to the same rows (<see cref="Live"/>:
/// alive by its lifetime, newest first, capped), so the Notifications badge and list agree without the nodes talking.
/// </summary>
public static class SharedToastRows
{
    /// <summary>How long a toast with no lifetime of its own stays up.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(2);

    /// <summary>The prefix of every shared toast's key under <see cref="MeshUiKeys.Banner"/>.</summary>
    public const string Prefix = "toast-";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The shared key toast <paramref name="id"/> is kept under.</summary>
    public static string Key(string id) => MeshUiKeys.BannerKey(Prefix + id);

    /// <summary>Whether <paramref name="key"/> is a shared toast's.</summary>
    public static bool IsKey(string key) => key.StartsWith(MeshUiKeys.Banner + Prefix, StringComparison.Ordinal);

    /// <summary>The toast id in <paramref name="key"/>; null when it isn't a toast's key.</summary>
    public static string? IdOf(string key) => IsKey(key) ? key[(MeshUiKeys.Banner.Length + Prefix.Length)..] : null;

    /// <summary><paramref name="row"/> as the JSON a key holds.</summary>
    public static string ValueOf(ToastRow row) => JsonSerializer.Serialize(row, Json);

    /// <summary>The row in <paramref name="json"/>; null when it is missing or not a toast row.</summary>
    public static ToastRow? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<ToastRow>(json, Json) is { Title: not null, Text: not null } row ? row with { Kind = row.Kind ?? "waiting" } : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Whether <paramref name="row"/> is still within its lifetime at <paramref name="nowUtc"/>.</summary>
    public static bool Alive(ToastRow row, DateTime nowUtc, TimeSpan defaultLifetime) =>
        nowUtc - row.At <= (row.LifetimeSeconds is { } s ? TimeSpan.FromSeconds(s) : defaultLifetime);

    /// <summary>The toasts to show from the shared <paramref name="rows"/> (tombstones and other keys skipped): those alive, newest
    /// first (ties by id, so every node orders them the same), at most <paramref name="max"/>; <paramref name="expired"/> gets the ids of
    /// rows past their lifetime or the cap, whose rows can go.</summary>
    public static List<(string Id, ToastRow Row)> Live(IEnumerable<KeyValuePair<string, MeshUiState.Row>> rows, DateTime nowUtc, TimeSpan defaultLifetime,
        int max, out List<string> expired)
    {
        expired = [];
        var all = new List<(string Id, ToastRow Row)>();
        foreach (var (key, stored) in rows)
        {
            if (stored.Deleted || IdOf(key) is not { Length: > 0 } id) continue;
            if (Parse(stored.Value) is not { } row) continue;
            if (Alive(row, nowUtc, defaultLifetime)) all.Add((id, row));
            else expired.Add(id);
        }
        var ordered = all.OrderByDescending(t => t.Row.At).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        foreach (var over in ordered.Skip(Math.Max(0, max))) expired.Add(over.Id);
        return [.. ordered.Take(Math.Max(0, max))];
    }
}
