using System.Globalization;
using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>A rectangle in a capture's pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>As <c>x,y,width,height</c>, the form <see cref="TryParse"/> reads.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{Width},{Height}");

    /// <summary><c>x,y,width,height</c> with a non-negative origin and a positive size, else null.</summary>
    public static PixelRect? TryParse(string? text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return null;
        var n = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
        return n[0] >= 0 && n[1] >= 0 && n[2] > 0 && n[3] > 0 ? new PixelRect(n[0], n[1], n[2], n[3]) : null;
    }
}

/// <summary>A capture's pixels: 32-bit BGRA, top row first, <c>Width * 4</c> bytes a row.</summary>
public sealed record Bgra32(int Width, int Height, byte[] Pixels)
{
    /// <summary>A <paramref name="width"/> by <paramref name="height"/> image filled with <paramref name="fill"/> (0xAARRGGBB).</summary>
    public static Bgra32 Filled(int width, int height, uint fill)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)fill, (byte)(fill >> 8), (byte)(fill >> 16), (byte)(fill >> 24));
        return new Bgra32(width, height, pixels);
    }
}

/// <summary>
/// <c>orchestrator mesh compare</c>'s pure parts (M.ORCH-T2792): two dashboards' captures put side by side, and how far apart
/// their sidebars are.
/// </summary>
public static class MeshCompare
{
    /// <summary><paramref name="left"/> and <paramref name="right"/> side by side, top-aligned, <paramref name="gap"/> pixels apart,
    /// on <paramref name="background"/> (0xAARRGGBB) wherever neither covers.</summary>
    public static Bgra32 SideBySide(Bgra32 left, Bgra32 right, int gap, uint background)
    {
        gap = Math.Max(0, gap);
        var result = Bgra32.Filled(left.Width + gap + right.Width, Math.Max(left.Height, right.Height), background);
        Blit(left, result, 0);
        Blit(right, result, left.Width + gap);
        return result;
    }

    private static void Blit(Bgra32 from, Bgra32 to, int x)
    {
        var row = from.Width * 4;
        for (var y = 0; y < from.Height; y++)
            Buffer.BlockCopy(from.Pixels, y * row, to.Pixels, (y * to.Width + x) * 4, row);
    }

    /// <summary>The mean difference, 0 (identical) to 100 (black against white everywhere), between <paramref name="a"/>'s
    /// <paramref name="regionA"/> and <paramref name="b"/>'s <paramref name="regionB"/>: their colour channels compared pixel for pixel
    /// from each region's own top left, over the size both share within their images. Null when they share no pixels.</summary>
    public static double? MeanDifference(Bgra32 a, PixelRect regionA, Bgra32 b, PixelRect regionB)
    {
        var width = Math.Min(Math.Min(regionA.Width, a.Width - regionA.X), Math.Min(regionB.Width, b.Width - regionB.X));
        var height = Math.Min(Math.Min(regionA.Height, a.Height - regionA.Y), Math.Min(regionB.Height, b.Height - regionB.Y));
        if (width <= 0 || height <= 0) return null;
        long total = 0;
        for (var y = 0; y < height; y++)
        {
            var ia = ((regionA.Y + y) * a.Width + regionA.X) * 4;
            var ib = ((regionB.Y + y) * b.Width + regionB.X) * 4;
            for (var x = 0; x < width; x++, ia += 4, ib += 4)
                for (var c = 0; c < 3; c++) total += Math.Abs(a.Pixels[ia + c] - b.Pixels[ib + c]);
        }
        return total * 100.0 / (255.0 * 3 * width * height);
    }

    /// <summary>The whole of <paramref name="image"/> as a region, for a capture whose sidebar wasn't reported.</summary>
    public static PixelRect Whole(Bgra32 image) => new(0, 0, image.Width, image.Height);

    /// <summary>Reads <c>orchestrator ui dump --json</c>'s output (M.ORCH-T2997), its first JSON object, so text around it (a warning on
    /// standard error the gateway appended) is passed over; null when it holds no such dump.</summary>
    public static UiDump? ParseDump(string? text)
    {
        var start = text?.IndexOf('{') ?? -1;
        if (start < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text![start..]));
            var dump = JsonSerializer.Deserialize<UiDump>(ref reader, DumpJson);
            return dump is { Scope: not null, Rows: not null } && dump.Rows.All(r => r is { Key: not null }) ? dump : null;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static readonly JsonSerializerOptions DumpJson = new(JsonSerializerDefaults.Web);

    /// <summary>Every key whose value, revision or deleted flag differs between <paramref name="here"/> and <paramref name="peer"/>, or
    /// that only one of them holds (M.ORCH-T2997), in key order. Empty when the two have converged.</summary>
    public static IReadOnlyList<StateDifference> DiffState(IEnumerable<MeshUiState.Row> here, IEnumerable<MeshUiState.Row> peer)
    {
        var mine = Latest(here);
        var theirs = Latest(peer);
        var differences = new List<StateDifference>();
        foreach (var key in mine.Keys.Union(theirs.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            mine.TryGetValue(key, out var a);
            theirs.TryGetValue(key, out var b);
            var fields = new List<string>();
            if (a is null || b is null) fields.Add(a is null ? "missing here" : "missing on peer");
            else
            {
                if (!string.Equals(a.Value, b.Value, StringComparison.Ordinal)) fields.Add("value");
                if (a.Rev != b.Rev) fields.Add("rev");
                if (a.Deleted != b.Deleted) fields.Add("deleted");
            }
            if (fields.Count > 0) differences.Add(new StateDifference(key, fields, a, b));
        }
        return differences;
    }

    /// <summary>Where a running dashboard's <paramref name="live"/> replica falls short of <paramref name="store"/>, its node's fresh
    /// catch-up (M.ORCH-T3042): another restore epoch (key <see cref="EpochKey"/>), every row that differs as <see cref="DiffState"/>
    /// names it (here is the store, peer the dashboard), and each edit still waiting in its outbox (<c>pending</c>, the store's row as
    /// here and the edit as peer), in key order. Empty when the dashboard holds what the store does.</summary>
    public static IReadOnlyList<StateDifference> DiffLive(UiDump store, UiDump live)
    {
        var differences = new List<StateDifference>();
        if (store.Epoch != live.Epoch) differences.Add(new StateDifference(EpochKey, ["epoch"], null, null));
        var rows = DiffState(store.Rows, live.Rows).ToList();
        var current = Latest(store.Rows);
        foreach (var op in live.Outbox ?? [])
        {
            current.TryGetValue(op.Key, out var standing);
            rows.Add(new StateDifference(op.Key, ["pending"], standing,
                new MeshUiState.Row(live.Scope, op.Key, op.Value, op.Deleted, op.BaseRev, op.OpId, "", null, op.At)));
        }
        differences.AddRange(rows.OrderBy(d => d.Key, StringComparer.Ordinal));
        return differences;
    }

    /// <summary>The key <see cref="DiffLive"/> names a restore-epoch difference under.</summary>
    public const string EpochKey = "(epoch)";

    private static Dictionary<string, MeshUiState.Row> Latest(IEnumerable<MeshUiState.Row> rows)
    {
        var byKey = new Dictionary<string, MeshUiState.Row>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (!byKey.TryGetValue(row.Key, out var seen) || row.Rev > seen.Rev) byKey[row.Key] = row;
        return byKey;
    }
}

/// <summary>A node's shared UI state as <c>orchestrator ui dump --json</c> prints it: its scope, restore epoch, watermark and every row,
/// tombstones included; a running dashboard's replica (<c>orchestrator mesh replica</c>, M.ORCH-T3042) adds the edits it hasn't had
/// the store's answer for.</summary>
public sealed record UiDump(string Scope, long Epoch, long Watermark, IReadOnlyList<MeshUiState.Row> Rows, IReadOnlyList<MeshUiReplica.Op>? Outbox = null);

/// <summary>A key two nodes disagree on (M.ORCH-T2997): which of <c>value</c>, <c>rev</c> and <c>deleted</c> differ, or
/// <c>missing here</c>/<c>missing on peer</c>, with each node's row (null where it has none).</summary>
public sealed record StateDifference(string Key, IReadOnlyList<string> Fields, MeshUiState.Row? Here, MeshUiState.Row? Peer);
