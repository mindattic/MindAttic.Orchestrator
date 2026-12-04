using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2792: mesh compare's side-by-side composition and its sidebar difference score.</summary>
public sealed class MeshCompareTests
{
    private const uint Black = 0xFF000000, White = 0xFFFFFFFF, Red = 0xFFFF0000, Grey = 0xFF808080;

    private static uint At(Bgra32 image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (uint)(image.Pixels[i] | image.Pixels[i + 1] << 8 | image.Pixels[i + 2] << 16 | image.Pixels[i + 3] << 24);
    }

    [Test]
    public void Side_by_side_places_both_top_aligned_with_the_gap_and_background_between()
    {
        var joined = MeshCompare.SideBySide(Bgra32.Filled(3, 2, Red), Bgra32.Filled(2, 4, White), 1, Grey);

        Assert.That((joined.Width, joined.Height), Is.EqualTo((6, 4)));
        Assert.That(joined.Pixels, Has.Length.EqualTo(6 * 4 * 4));
        Assert.That(At(joined, 0, 0), Is.EqualTo(Red));
        Assert.That(At(joined, 2, 1), Is.EqualTo(Red));
        Assert.That(At(joined, 3, 0), Is.EqualTo(Grey), "the gap");
        Assert.That(At(joined, 0, 3), Is.EqualTo(Grey), "below the shorter one");
        Assert.That(At(joined, 4, 0), Is.EqualTo(White));
        Assert.That(At(joined, 5, 3), Is.EqualTo(White));
    }

    [Test]
    public void Side_by_side_with_no_gap_abuts()
    {
        var joined = MeshCompare.SideBySide(Bgra32.Filled(1, 1, Black), Bgra32.Filled(1, 1, White), -5, Grey);
        Assert.That(joined.Width, Is.EqualTo(2));
        Assert.That((At(joined, 0, 0), At(joined, 1, 0)), Is.EqualTo((Black, White)));
    }

    [Test]
    public void Identical_regions_score_zero_and_black_against_white_scores_a_hundred()
    {
        var black = Bgra32.Filled(4, 4, Black);
        Assert.That(MeshCompare.MeanDifference(black, MeshCompare.Whole(black), Bgra32.Filled(4, 4, Black), MeshCompare.Whole(black)), Is.EqualTo(0));
        Assert.That(MeshCompare.MeanDifference(black, MeshCompare.Whole(black), Bgra32.Filled(4, 4, White), MeshCompare.Whole(black)), Is.EqualTo(100).Within(1e-9));
    }

    [Test]
    public void Regions_are_compared_from_their_own_origins_over_the_size_they_share()
    {
        // a: left half black, right half white; b: all white. a's right half against b's top left 2x2 matches exactly.
        var a = Bgra32.Filled(4, 2, White);
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 2; x++)
                Array.Copy(new byte[] { 0, 0, 0, 255 }, 0, a.Pixels, (y * 4 + x) * 4, 4);
        var b = Bgra32.Filled(5, 5, White);

        Assert.That(MeshCompare.MeanDifference(a, new PixelRect(2, 0, 2, 2), b, new PixelRect(0, 0, 9, 9)), Is.EqualTo(0));
        Assert.That(MeshCompare.MeanDifference(a, new PixelRect(0, 0, 4, 2), b, new PixelRect(0, 0, 4, 2)), Is.EqualTo(50).Within(1e-9));
    }

    [Test]
    public void Only_colour_channels_count_not_alpha()
    {
        var opaque = Bgra32.Filled(2, 2, 0xFF123456);
        var clear = Bgra32.Filled(2, 2, 0x00123456);
        Assert.That(MeshCompare.MeanDifference(opaque, MeshCompare.Whole(opaque), clear, MeshCompare.Whole(clear)), Is.EqualTo(0));
    }

    [Test]
    public void Regions_sharing_no_pixels_have_no_score()
    {
        var image = Bgra32.Filled(2, 2, Black);
        Assert.That(MeshCompare.MeanDifference(image, new PixelRect(5, 0, 2, 2), image, MeshCompare.Whole(image)), Is.Null);
    }

    [TestCase("10,20,300,400", 10, 20, 300, 400)]
    [TestCase(" 0, 0, 1, 1 ", 0, 0, 1, 1)]
    public void Sidebar_rectangles_round_trip(string text, int x, int y, int w, int h)
    {
        var rect = PixelRect.TryParse(text);
        Assert.That(rect, Is.EqualTo(new PixelRect(x, y, w, h)));
        Assert.That(PixelRect.TryParse(rect!.Value.ToString()), Is.EqualTo(rect));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("1,2,3")]
    [TestCase("1,2,0,4")]
    [TestCase("-1,2,3,4")]
    [TestCase("a,b,c,d")]
    public void Malformed_rectangles_are_refused(string? text) => Assert.That(PixelRect.TryParse(text), Is.Null);
}
