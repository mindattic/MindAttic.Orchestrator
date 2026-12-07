using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Toasts shared across the mesh (M.ORCH-T3118): each toast a dashboard raises is published as <c>banner/toast-{id}</c>, a JSON
/// <see cref="Row"/>, through the shared UI replica, and the menu bar's Notifications badge and list (<see cref="MainViewModel.AllToasts"/>)
/// are built from those rows, so the badge and list read the same on every node; dismissing, opening or pruning one deletes its row
/// everywhere. Every node applies the same rule to the same rows (<see cref="Live"/>: alive by its lifetime, newest first, capped),
/// so they agree without talking to each other.
/// </summary>
public static class SharedToasts
{
    /// <summary>The prefix of every shared toast's key under <see cref="MeshUiKeys.Banner"/>.</summary>
    public const string Prefix = "toast-";

    /// <summary>One shared toast as stored: its title (without the tab tag), text, palette kind (<see cref="KindOf"/>), when it was
    /// raised (UTC), its lifetime in seconds (null: the default), the repo whose card it opens, the one ticket it is about, and the
    /// dashboard tab (login) it was raised on.</summary>
    public sealed record Row(
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("at")] DateTime At,
        [property: JsonPropertyName("lifetime")] double? LifetimeSeconds = null,
        [property: JsonPropertyName("repo")] string? Repo = null,
        [property: JsonPropertyName("ticket")] string? Ticket = null,
        [property: JsonPropertyName("tab")] string? Tab = null,
        [property: JsonPropertyName("peer")] string? Peer = null);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The shared key toast <paramref name="id"/> is kept under.</summary>
    public static string Key(string id) => MeshUiKeys.BannerKey(Prefix + id);

    /// <summary>Whether <paramref name="key"/> is a shared toast's.</summary>
    public static bool IsKey(string key) => key.StartsWith(MeshUiKeys.Banner + Prefix, StringComparison.Ordinal);

    /// <summary>The toast id in <paramref name="key"/>; null when it isn't a toast's key.</summary>
    public static string? IdOf(string key) => IsKey(key) ? key[(MeshUiKeys.Banner.Length + Prefix.Length)..] : null;

    /// <summary><paramref name="row"/> as the JSON a key holds.</summary>
    public static string ValueOf(Row row) => JsonSerializer.Serialize(row, Json);

    /// <summary>The row in <paramref name="json"/>; null when it is missing or not a toast row.</summary>
    public static Row? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<Row>(json, Json) is { Title: not null, Text: not null } row ? row with { Kind = row.Kind ?? "waiting" } : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Whether <paramref name="row"/> is still within its lifetime at <paramref name="nowUtc"/>.</summary>
    public static bool Alive(Row row, DateTime nowUtc, TimeSpan defaultLifetime) =>
        nowUtc - row.At <= (row.LifetimeSeconds is { } s ? TimeSpan.FromSeconds(s) : defaultLifetime);

    /// <summary>The toasts to show from the shared <paramref name="rows"/> (tombstones and other keys skipped): those alive, newest
    /// first (ties by id, so every node orders them the same), at most <paramref name="max"/>; <paramref name="expired"/> gets the ids of
    /// rows past their lifetime or the cap, whose rows can go.</summary>
    public static List<(string Id, Row Row)> Live(IEnumerable<KeyValuePair<string, MeshUiState.Row>> rows, DateTime nowUtc, TimeSpan defaultLifetime,
        int max, out List<string> expired)
    {
        expired = [];
        var all = new List<(string Id, Row Row)>();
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

    /// <summary>The palette kind of <paramref name="accent"/>: working, waiting, tickets, quiet, over or other (waiting when none matches).</summary>
    public static string KindOf(Brush accent)
    {
        foreach (var (kind, brush) in Kinds())
            if (ReferenceEquals(accent, brush) || accent is SolidColorBrush a && brush is SolidColorBrush b && a.Color == b.Color) return kind;
        return "waiting";
    }

    /// <summary>The brush of palette kind <paramref name="kind"/>; <see cref="Palette.Waiting"/> for an unknown one.</summary>
    public static Brush BrushOf(string? kind) => Kinds().FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase)).Brush ?? Palette.Waiting;

    private static IEnumerable<(string Kind, Brush Brush)> Kinds() =>
    [
        ("over", Palette.Over), ("waiting", Palette.Waiting), ("working", Palette.Working),
        ("tickets", Palette.Tickets), ("other", Palette.Other), ("quiet", Palette.Quiet),
    ];

    /// <summary><paramref name="toast"/> as its shared row.</summary>
    public static Row RowOf(ToastViewModel toast) =>
        new(toast.RawTitle, toast.Body, KindOf(toast.Accent), toast.CreatedUtc, toast.Lifetime?.TotalSeconds, toast.Target?.Name, toast.TicketId, toast.Tab, toast.PeerKey);

    /// <summary>A toast another node (or an earlier run) published: built from its <paramref name="row"/>, opening <paramref name="target"/>
    /// (the repo card of that name here, if any).</summary>
    public static ToastViewModel ToastOf(string id, Row row, RepoTileViewModel? target) =>
        new(row.Title, row.Text, BrushOf(row.Kind), target)
        {
            Id = id,
            IsShared = true,
            CreatedUtc = row.At,
            Lifetime = row.LifetimeSeconds is { } s ? TimeSpan.FromSeconds(s) : null,
            Tab = row.Tab,
            SharedTicketId = row.Ticket,
            PeerKey = row.Peer,
        };
}
