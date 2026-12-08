using System.Windows.Media;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Toasts shared across the mesh (M.ORCH-T3118): each toast a dashboard raises is published as <c>banner/toast-{id}</c>, a JSON
/// <see cref="ToastRow"/>, through the shared UI replica, and the menu bar's Notifications badge and list (<see cref="MainViewModel.AllToasts"/>)
/// are built from those rows, so the badge and list read the same on every node; dismissing, opening or pruning one deletes its row
/// everywhere. The rows' rules live in Core's <see cref="SharedToastRows"/> (M.ORCH-T3684); this adds the palette and the toast view models.
/// </summary>
public static class SharedToasts
{
    /// <summary>The prefix of every shared toast's key under <see cref="MeshUiKeys.Banner"/>.</summary>
    public const string Prefix = SharedToastRows.Prefix;

    /// <summary>The shared key toast <paramref name="id"/> is kept under.</summary>
    public static string Key(string id) => SharedToastRows.Key(id);

    /// <summary>Whether <paramref name="key"/> is a shared toast's.</summary>
    public static bool IsKey(string key) => SharedToastRows.IsKey(key);

    /// <summary>The toast id in <paramref name="key"/>; null when it isn't a toast's key.</summary>
    public static string? IdOf(string key) => SharedToastRows.IdOf(key);

    /// <summary><paramref name="row"/> as the JSON a key holds.</summary>
    public static string ValueOf(ToastRow row) => SharedToastRows.ValueOf(row);

    /// <summary>The row in <paramref name="json"/>; null when it is missing or not a toast row.</summary>
    public static ToastRow? Parse(string? json) => SharedToastRows.Parse(json);

    /// <summary>Whether <paramref name="row"/> is still within its lifetime at <paramref name="nowUtc"/>.</summary>
    public static bool Alive(ToastRow row, DateTime nowUtc, TimeSpan defaultLifetime) => SharedToastRows.Alive(row, nowUtc, defaultLifetime);

    /// <summary>The toasts to show from the shared <paramref name="rows"/>: <see cref="SharedToastRows.Live"/>.</summary>
    public static List<(string Id, ToastRow Row)> Live(IEnumerable<KeyValuePair<string, MeshUiState.Row>> rows, DateTime nowUtc, TimeSpan defaultLifetime,
        int max, out List<string> expired) => SharedToastRows.Live(rows, nowUtc, defaultLifetime, max, out expired);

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
    public static ToastRow RowOf(ToastViewModel toast) =>
        new(toast.RawTitle, toast.Body, KindOf(toast.Accent), toast.CreatedUtc, toast.Lifetime?.TotalSeconds, toast.Target?.Name, toast.TicketId, toast.Tab, toast.PeerKey);

    /// <summary>A toast another node (or an earlier run) published: built from its <paramref name="row"/>, opening <paramref name="target"/>
    /// (the repo card of that name here, if any).</summary>
    public static ToastViewModel ToastOf(string id, ToastRow row, RepoTileViewModel? target) =>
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
