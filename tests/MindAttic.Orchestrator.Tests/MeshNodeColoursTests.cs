using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2957: each mesh node's presence colour, worked out the same on every node and distinct across nodes.</summary>
public sealed class MeshNodeColoursTests
{
    [Test]
    public void A_nodes_default_comes_from_its_name_alone_whatever_the_case_or_order()
    {
        var one = MeshNodeColours.Assign(["SnowCrash", "Omni"]);
        var other = MeshNodeColours.Assign(["omni", "snowcrash"]);

        Assert.That(one["snowcrash"], Is.EqualTo(other["SnowCrash"]));
        Assert.That(one["Omni"], Is.EqualTo(other["omni"]));
        Assert.That(MeshNodeColours.Preferred("SnowCrash"), Is.EqualTo(MeshNodeColours.Preferred(" snowcrash ")));
        Assert.That(MeshNodeColours.Assign(["SnowCrash"])["SnowCrash"], Is.EqualTo(MeshNodeColours.Palette[MeshNodeColours.Preferred("SnowCrash")]));
    }

    [Test]
    public void Two_nodes_never_share_a_default_while_the_palette_lasts()
    {
        var machines = Enumerable.Range(0, MeshNodeColours.Palette.Count).Select(i => $"node{i}").ToList();
        var colours = MeshNodeColours.Assign(machines);

        Assert.That(colours.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(machines.Count));
        Assert.That(colours.Values, Is.All.AnyOf(MeshNodeColours.Palette.ToArray()));
    }

    [Test]
    public void A_pinned_colour_wins_and_the_others_step_around_it()
    {
        var preferred = MeshNodeColours.Palette[MeshNodeColours.Preferred("Omni")];
        var colours = MeshNodeColours.Assign(["SnowCrash", "Omni"], $"snowcrash={preferred.ToLowerInvariant()}; bad=red; =#000000");

        Assert.That(colours["SnowCrash"], Is.EqualTo(preferred));
        Assert.That(colours["Omni"], Is.Not.EqualTo(preferred));
        Assert.That(MeshNodeColours.Parse("bad=red; =#000000; x=#12345"), Is.Empty);
    }

    [Test]
    public void Every_palette_colour_reads_on_the_dashboards_dark_surfaces()
    {
        foreach (var colour in MeshNodeColours.Palette)
        {
            Assert.That(MeshNodeColours.IsColour(colour), colour);
            Assert.That(Contrast(colour, "#2A2C33"), Is.GreaterThanOrEqualTo(3.0), $"{colour} on MaSurface");
            Assert.That(Contrast(colour, "#1E1F24"), Is.GreaterThanOrEqualTo(3.0), $"{colour} on MaChrome");
        }
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        var c = Convert.FromHexString(hex[1..]).Select(v => v / 255.0).Select(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
    }
}
