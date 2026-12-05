using System.Text;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Each mesh node's presence colour (M.ORCH-T2957, epic M.ORCH-T2912): the colour every dashboard marks that node with (its sidebar
/// pane's swatch, later the CLI it has open). A node's default comes from its own name alone, so every node works out the same colour
/// for it from the shared <c>mesh_members</c> list without storing anything; the owner may pin any node's colour with the
/// <c>MeshNodeColours</c> setting ("SnowCrash=#4FC3F7; Omni=#FFB74D").
/// </summary>
public static class MeshNodeColours
{
    /// <summary>The default colours, each 3:1 or better against the dashboard theme's MaSurface (#2A2C33) and MaChrome (#1E1F24), so a
    /// small swatch reads on either (WCAG 2.2 non-text contrast). No two nodes get the same default while the mesh has no more nodes
    /// than this.</summary>
    public static readonly IReadOnlyList<string> Palette =
    [
        "#4FC3F7", "#FFB74D", "#81C784", "#F06292", "#BA68C8", "#FFF176",
        "#4DB6AC", "#E57373", "#7986CB", "#AED581", "#FF8A65", "#9575CD",
    ];

    /// <summary>The palette slot <paramref name="machine"/>'s name hashes to (FNV-1a over its trimmed lower-case name): the same on every
    /// node and in every run.</summary>
    public static int Preferred(string machine)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(Key(machine)))
            hash = (hash ^ b) * 16777619u;
        return (int)(hash % (uint)Palette.Count);
    }

    /// <summary>Every one of <paramref name="machines"/>' colour as <c>#RRGGBB</c>, keyed case-insensitively. A colour the owner pinned in
    /// <paramref name="setting"/> is used as given; every other machine, in name order, takes its <see cref="Preferred"/> slot, or the
    /// next slot no machine has yet, so two nodes differ while the palette lasts.</summary>
    public static IReadOnlyDictionary<string, string> Assign(IEnumerable<string> machines, string? setting = null)
    {
        var pinned = Parse(setting);
        var keys = machines.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim())
            .DistinctBy(Key).OrderBy(Key, StringComparer.Ordinal).ToList();
        var colours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var machine in keys)
            if (pinned.TryGetValue(machine, out var colour)) colours[machine] = colour;
        var taken = new HashSet<string>(colours.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var machine in keys.Where(m => !colours.ContainsKey(m)))
        {
            var start = Preferred(machine);
            var slot = Enumerable.Range(0, Palette.Count).Select(i => Palette[(start + i) % Palette.Count]).FirstOrDefault(c => !taken.Contains(c))
                ?? Palette[start];
            colours[machine] = slot;
            taken.Add(slot);
        }
        return colours;
    }

    /// <summary>The colours pinned in a <c>MeshNodeColours</c> setting: <c>machine=#RRGGBB</c> entries split by <c>;</c> or <c>,</c>,
    /// upper-cased; an entry that isn't one is skipped.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? setting)
    {
        var pinned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (setting ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = entry.IndexOf('=');
            if (at <= 0) continue;
            var machine = entry[..at].Trim();
            var colour = entry[(at + 1)..].Trim();
            if (machine.Length > 0 && IsColour(colour)) pinned[machine] = colour.ToUpperInvariant();
        }
        return pinned;
    }

    /// <summary>Whether <paramref name="colour"/> is <c>#RRGGBB</c>.</summary>
    public static bool IsColour(string? colour) =>
        colour is { Length: 7 } && colour[0] == '#' && colour.Skip(1).All(Uri.IsHexDigit);

    private static string Key(string machine) => machine.Trim().ToLowerInvariant();
}
