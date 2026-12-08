using System.Buffers.Binary;
using System.IO.Compression;

namespace MindAttic.Orchestrator;

/// <summary>
/// Stitches the timelapse's PNG frames into one looping animated GIF (M.ORCH-T1941), with no WPF (M.ORCH-T4067), so any host
/// that saves frames into <see cref="TimelapseFrames.FramesDir"/> can make the GIFs. Each frame is decoded here, reduced to its own
/// 256-colour palette (the most used colours, each the mean of the pixels it stands for) and LZW-coded into a GIF89a that carries
/// the delay, a full clear between frames, and the NETSCAPE2.0 loop.
/// </summary>
public static class TimelapseGif
{
    /// <summary>Writes <paramref name="pngs"/>, in order, to <paramref name="path"/> at <paramref name="fps"/> frames a second,
    /// through a temp file so a half-written GIF is never left under its name; frames that won't decode are skipped. False, and
    /// nothing written, with no frame to stitch.</summary>
    public static bool Write(IReadOnlyList<string> pngs, string path, int fps)
    {
        var frames = new List<GifImage>();
        foreach (var png in pngs)
        {
            try { frames.Add(Encode(Png.Decode(File.ReadAllBytes(png)))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                           or IndexOutOfRangeException or OverflowException) { }
        }
        if (frames.Count == 0) return false;

        // The GIF delay unit is 1/100s, so 100 fps is the fastest this format can carry; above that, Math.Round would floor
        // the delay to the same 1 (10ms) silently, so the fps is clamped here first and the clamp is logged once (M.ORCH-T2337).
        var clampedFps = Math.Min(Math.Max(1, fps), 100);
        if (clampedFps < fps) OrchestratorLog.For("Timelapse").Warning("TimelapseGif: {Fps} fps exceeds the GIF format's 100 fps limit; writing at {ClampedFps} fps instead", fps, clampedFps);
        var delay = (ushort)Math.Max(1, (int)Math.Round(100.0 / clampedFps));
        var width = (ushort)frames.Max(f => f.Width);
        var height = (ushort)frames.Max(f => f.Height);
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var w = new BinaryWriter(file))
        {
            w.Write("GIF89a"u8);
            w.Write(width); w.Write(height);
            w.Write((byte)0x70); w.Write((byte)0); w.Write((byte)0); // no global colour table
            w.Write(new byte[] { 0x21, 0xFF, 0x0B }); w.Write("NETSCAPE2.0"u8); w.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }); // loop forever
            foreach (var f in frames)
            {
                w.Write(new byte[] { 0x21, 0xF9, 0x04, 0x08 }); w.Write(delay); w.Write(new byte[] { 0x00, 0x00 }); // restore to background, no transparency
                w.Write((byte)0x2C); w.Write((ushort)0); w.Write((ushort)0); w.Write(f.Width); w.Write(f.Height);
                w.Write((byte)(0x80 | 7)); // a local table of 256 colours, not interlaced
                w.Write(f.ColorTable);
                w.Write(f.Data);
            }
            w.Write((byte)0x3B);
        }
        File.Move(temp, path, overwrite: true);
        return true;
    }

    private sealed record GifImage(ushort Width, ushort Height, byte[] ColorTable, byte[] Data);

    /// <summary>A frame's pixels as one GIF image: its 256-colour table and its LZW data (the minimum code size, the sub-blocks and
    /// their terminator).</summary>
    private static GifImage Encode(Png.Image image)
    {
        if (image.Width > ushort.MaxValue || image.Height > ushort.MaxValue) throw new InvalidDataException("A frame too large for a GIF");
        var (table, indices) = Quantize(image.Rgb);
        return new GifImage((ushort)image.Width, (ushort)image.Height, table, Lzw(indices));
    }

    /// <summary>The 256 most used colours at 5 bits a channel, each the mean of its pixels, and every pixel's nearest of them.</summary>
    internal static (byte[] Table, byte[] Indices) Quantize(byte[] rgb)
    {
        var pixels = rgb.Length / 3;
        var keys = new ushort[pixels];
        var counts = new int[32768];
        var sums = new long[32768 * 3];
        for (var p = 0; p < pixels; p++)
        {
            int r = rgb[p * 3], g = rgb[p * 3 + 1], b = rgb[p * 3 + 2];
            var key = (r >> 3) << 10 | (g >> 3) << 5 | b >> 3;
            keys[p] = (ushort)key;
            counts[key]++;
            sums[key * 3] += r; sums[key * 3 + 1] += g; sums[key * 3 + 2] += b;
        }
        var used = Enumerable.Range(0, 32768).Where(k => counts[k] > 0).OrderByDescending(k => counts[k]).Take(256).ToArray();
        var table = new byte[256 * 3];
        for (var i = 0; i < used.Length; i++)
            for (var c = 0; c < 3; c++)
                table[i * 3 + c] = (byte)(sums[used[i] * 3 + c] / counts[used[i]]);

        var nearest = new short[32768];
        Array.Fill(nearest, (short)-1);
        for (var i = 0; i < used.Length; i++) nearest[used[i]] = (short)i;
        var indices = new byte[pixels];
        for (var p = 0; p < pixels; p++)
        {
            var key = keys[p];
            if (nearest[key] < 0) nearest[key] = (short)Nearest(table, used.Length, (key >> 10) << 3 | 4, ((key >> 5) & 31) << 3 | 4, (key & 31) << 3 | 4);
            indices[p] = (byte)nearest[key];
        }
        return (table, indices);
    }

    private static int Nearest(byte[] table, int count, int r, int g, int b)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            int dr = table[i * 3] - r, dg = table[i * 3 + 1] - g, db = table[i * 3 + 2] - b;
            var distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance) (best, bestDistance) = (i, distance);
        }
        return best;
    }

    /// <summary>GIF's variable-width LZW over 8-bit <paramref name="indices"/>: the minimum code size, the codes in sub-blocks of
    /// up to 255 bytes, and the zero-length terminator. The table is cleared when it fills at 4096 codes.</summary>
    internal static byte[] Lzw(byte[] indices)
    {
        const int clear = 256, end = 257, maxCodes = 4096;
        var codes = new LzwWriter();
        var table = new Dictionary<int, int>();
        var size = 9;
        var maxCode = (1 << size) - 1;
        var free = clear + 2;
        var clearing = false;

        void Output(int code)
        {
            codes.Write(code, size);
            if (free <= maxCode && !clearing) return;
            if (clearing) { size = 9; clearing = false; }
            else size++;
            maxCode = size == 12 ? maxCodes : (1 << size) - 1;
        }

        Output(clear);
        if (indices.Length > 0)
        {
            int prefix = indices[0];
            for (var i = 1; i < indices.Length; i++)
            {
                int next = indices[i];
                var key = prefix << 8 | next;
                if (table.TryGetValue(key, out var code)) { prefix = code; continue; }
                Output(prefix);
                prefix = next;
                if (free < maxCodes) table[key] = free++;
                else
                {
                    table.Clear();
                    free = clear + 2;
                    clearing = true;
                    Output(clear);
                }
            }
            Output(prefix);
        }
        Output(end);
        return codes.Finish(minCodeSize: 8);
    }

    private sealed class LzwWriter
    {
        private readonly MemoryStream bytes = new();
        private int bits;
        private int count;

        public void Write(int code, int size)
        {
            bits |= code << count;
            count += size;
            while (count >= 8)
            {
                bytes.WriteByte((byte)bits);
                bits >>= 8;
                count -= 8;
            }
        }

        public byte[] Finish(byte minCodeSize)
        {
            if (count > 0) bytes.WriteByte((byte)bits);
            var data = bytes.ToArray();
            var output = new MemoryStream(data.Length + data.Length / 255 + 3);
            output.WriteByte(minCodeSize);
            for (var at = 0; at < data.Length; at += 255)
            {
                var length = Math.Min(255, data.Length - at);
                output.WriteByte((byte)length);
                output.Write(data, at, length);
            }
            output.WriteByte(0);
            return output.ToArray();
        }
    }

    /// <summary>The PNGs a timelapse saves: 8 bits a channel, grey, RGB, palette, grey and alpha or RGBA, not interlaced; alpha is
    /// dropped. Anything else is <see cref="InvalidDataException"/>.</summary>
    internal static class Png
    {
        internal sealed record Image(int Width, int Height, byte[] Rgb);

        private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        public static Image Decode(byte[] png)
        {
            if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG");
            int width = 0, height = 0, colourType = -1;
            byte[]? palette = null;
            var idat = new MemoryStream();
            var pos = 8;
            while (pos + 12 <= png.Length)
            {
                var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos)));
                var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
                var data = png.AsSpan(pos + 8, length);
                pos += 12 + length;
                switch (type)
                {
                    case "IHDR":
                        width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data));
                        height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
                        if (data[8] != 8 || data[12] != 0) throw new InvalidDataException("Only 8-bit, non-interlaced PNGs");
                        colourType = data[9];
                        break;
                    case "PLTE": palette = data.ToArray(); break;
                    case "IDAT": idat.Write(data); break;
                    case "IEND": pos = png.Length; break;
                }
            }
            var channels = colourType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException("An unknown PNG colour type") };
            if (width <= 0 || height <= 0) throw new InvalidDataException("A PNG with no size");
            if (colourType == 3 && palette is null) throw new InvalidDataException("A palette PNG with no palette");

            var stride = checked(width * channels);
            var raw = new byte[checked((stride + 1) * height)];
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
                z.ReadExactly(raw);
            var rows = Unfilter(raw, stride, height, channels);

            var rgb = new byte[checked(width * height * 3)];
            for (var p = 0; p < width * height; p++)
            {
                var at = p * channels;
                switch (colourType)
                {
                    case 0: case 4: rgb[p * 3] = rgb[p * 3 + 1] = rgb[p * 3 + 2] = rows[at]; break;
                    case 3: palette!.AsSpan(rows[at] * 3, 3).CopyTo(rgb.AsSpan(p * 3)); break;
                    default: rows.AsSpan(at, 3).CopyTo(rgb.AsSpan(p * 3)); break;
                }
            }
            return new Image(width, height, rgb);
        }

        /// <summary>The scanlines of <paramref name="raw"/> with each row's filter (none, sub, up, average, Paeth) undone.</summary>
        private static byte[] Unfilter(byte[] raw, int stride, int height, int bpp)
        {
            var output = new byte[stride * height];
            for (var y = 0; y < height; y++)
            {
                var filter = raw[y * (stride + 1)];
                var src = raw.AsSpan(y * (stride + 1) + 1, stride);
                var row = output.AsSpan(y * stride, stride);
                var up = y > 0 ? output.AsSpan((y - 1) * stride, stride) : new byte[stride];
                for (var x = 0; x < stride; x++)
                {
                    int a = x >= bpp ? row[x - bpp] : 0, b = up[x], c = x >= bpp ? up[x - bpp] : 0;
                    row[x] = (byte)(src[x] + filter switch
                    {
                        0 => 0,
                        1 => a,
                        2 => b,
                        3 => (a + b) / 2,
                        4 => Paeth(a, b, c),
                        _ => throw new InvalidDataException("An unknown PNG filter"),
                    });
                }
            }
            return output;
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
