using System.Globalization;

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
}
