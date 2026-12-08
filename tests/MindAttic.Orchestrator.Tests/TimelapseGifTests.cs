using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The timelapse's GIF made in Core with no WPF (M.ORCH-T4067): PNG frames of the kinds a capture saves stitched into a
/// looping GIF that WPF's own decoder reads back frame for frame, the colours kept, a frame that won't decode skipped.</summary>
public sealed class TimelapseGifTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Directory.CreateTempSubdirectory("orch-timelapse-gif-").FullName;

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private string Png(string name, int width, int height, PixelFormat format, Func<int, int, (byte R, byte G, byte B)> colour)
    {
        var bpp = format.BitsPerPixel / 8;
        var pixels = new byte[width * height * bpp];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = colour(x, y);
                var at = (y * width + x) * bpp;
                if (format == PixelFormats.Rgb24) (pixels[at], pixels[at + 1], pixels[at + 2]) = (r, g, b);
                else (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (b, g, r, 255);
            }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, format, null, pixels, width * bpp)));
        var path = Path.Combine(dir, name);
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private static (byte R, byte G, byte B) Pixel(BitmapSource frame, int x, int y)
    {
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        bgra.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (pixel[2], pixel[1], pixel[0]);
    }

    [Test]
    public void Frames_are_stitched_into_a_gif_with_their_colours_and_a_bad_frame_is_skipped()
    {
        var red = Png("1.png", 40, 20, PixelFormats.Bgra32, (_, _) => (255, 0, 0));
        var bad = Path.Combine(dir, "2.png");
        File.WriteAllBytes(bad, [1, 2, 3]);
        var split = Png("3.png", 40, 20, PixelFormats.Rgb24, (x, _) => x < 20 ? ((byte)0, (byte)0, (byte)255) : ((byte)0, (byte)200, (byte)0));
        var gif = Path.Combine(dir, "out.gif");

        Assert.That(TimelapseGif.Write([red, bad, split], gif, 8), Is.True);

        var decoder = new GifBitmapDecoder(new MemoryStream(File.ReadAllBytes(gif)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.Multiple(() =>
        {
            Assert.That(decoder.Frames, Has.Count.EqualTo(2));
            Assert.That((decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight), Is.EqualTo((40, 20)));
            Assert.That(Pixel(decoder.Frames[0], 5, 5), Is.EqualTo(((byte)255, (byte)0, (byte)0)));
            Assert.That(Pixel(decoder.Frames[1], 5, 5), Is.EqualTo(((byte)0, (byte)0, (byte)255)));
            Assert.That(Pixel(decoder.Frames[1], 30, 5), Is.EqualTo(((byte)0, (byte)200, (byte)0)));
            Assert.That(File.Exists(gif + ".tmp"), Is.False);
        });
    }

    [Test]
    public void A_frame_of_many_colours_fills_and_clears_the_code_table_and_still_decodes()
    {
        var noise = new Random(7);
        var png = Png("noise.png", 300, 200, PixelFormats.Bgra32, (_, _) => ((byte)noise.Next(256), (byte)noise.Next(256), (byte)noise.Next(256)));
        var gif = Path.Combine(dir, "noise.gif");

        Assert.That(TimelapseGif.Write([png], gif, 4), Is.True);

        var decoder = new GifBitmapDecoder(new MemoryStream(File.ReadAllBytes(gif)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.That((decoder.Frames.Count, decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight), Is.EqualTo((1, 300, 200)));
    }

    [Test]
    public void No_frame_that_decodes_writes_nothing()
    {
        var bad = Path.Combine(dir, "bad.png");
        File.WriteAllBytes(bad, [0x89, 0x50, 0x4E, 0x47]);
        var gif = Path.Combine(dir, "none.gif");

        Assert.Multiple(() =>
        {
            Assert.That(TimelapseGif.Write([bad, Path.Combine(dir, "missing.png")], gif, 4), Is.False);
            Assert.That(File.Exists(gif), Is.False);
        });
    }

    [Test]
    public void The_lzw_codes_start_with_a_clear_and_end_with_the_end_code()
    {
        var data = TimelapseGif.Lzw([1, 1, 1, 1]);

        Assert.Multiple(() =>
        {
            Assert.That(data[0], Is.EqualTo(8), "the minimum code size");
            Assert.That(data[^1], Is.EqualTo(0), "the terminator");
            Assert.That(data[2] | (data[3] & 1) << 8, Is.EqualTo(256), "the first 9-bit code is a clear");
        });
    }
}
