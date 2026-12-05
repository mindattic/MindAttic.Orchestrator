using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3025: order keys that sort between any two neighbours, and the tie-break that makes concurrent inserts agree.</summary>
public sealed class FractionalIndexTests
{
    private static void AssertOrdered(string a, string b) =>
        Assert.That(string.CompareOrdinal(a, b), Is.LessThan(0), $"'{a}' should sort before '{b}'");

    [Test]
    public void First_key_of_an_empty_list_is_valid()
    {
        var key = FractionalIndex.Between(null, null);
        Assert.That(FractionalIndex.IsValid(key), Is.True);
        Assert.That(FractionalIndex.Before(null), Is.EqualTo(key));
        Assert.That(FractionalIndex.After(null), Is.EqualTo(key));
    }

    [TestCase("1", "3")]
    [TestCase("1", "2")]
    [TestCase("a", "b")]
    [TestCase("a", "a1")]
    [TestCase("a1", "b")]
    [TestCase("V", "VV")]
    [TestCase("01", "02")]
    [TestCase("001", "1")]
    [TestCase("y", "z")]
    [TestCase("zzz", "zzzz")]
    public void Between_sorts_strictly_between_its_neighbours(string before, string after)
    {
        var key = FractionalIndex.Between(before, after);
        Assert.That(FractionalIndex.IsValid(key), Is.True, key);
        AssertOrdered(before, key);
        AssertOrdered(key, after);
    }

    [Test]
    public void Before_first_keeps_going_before()
    {
        var first = FractionalIndex.Between(null, null);
        for (var i = 0; i < 200; i++)
        {
            var key = FractionalIndex.Before(first);
            Assert.That(FractionalIndex.IsValid(key), Is.True, key);
            AssertOrdered(key, first);
            first = key;
        }
    }

    [Test]
    public void After_last_keeps_going_after()
    {
        var last = FractionalIndex.Between(null, null);
        for (var i = 0; i < 200; i++)
        {
            var key = FractionalIndex.After(last);
            Assert.That(FractionalIndex.IsValid(key), Is.True, key);
            AssertOrdered(last, key);
            last = key;
        }
        Assert.That(last.Length, Is.LessThan(60), "appending grows keys slowly");
    }

    [Test]
    public void Many_inserts_at_one_spot_stay_between_and_ordered()
    {
        var low = FractionalIndex.Between(null, null);
        var high = FractionalIndex.After(low);
        var list = new List<string> { low, high };
        for (var i = 0; i < 500; i++)
        {
            var key = FractionalIndex.Between(low, high);
            AssertOrdered(low, key);
            AssertOrdered(key, high);
            list.Insert(1, key);
            high = key;
        }
        Assert.That(list, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
        Assert.That(list.Distinct().Count(), Is.EqualTo(list.Count));
    }

    [Test]
    public void Inserts_after_a_moving_item_stay_ordered()
    {
        var list = new List<string> { FractionalIndex.Between(null, null) };
        list.Add(FractionalIndex.After(list[0]));
        for (var i = 0; i < 500; i++)
        {
            var key = FractionalIndex.Between(list[^2], list[^1]);
            list.Insert(list.Count - 1, key);
        }
        Assert.That(list, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
        Assert.That(list.All(FractionalIndex.IsValid), Is.True);
    }

    [Test]
    public void Random_inserts_keep_every_key_unique_and_ordered()
    {
        var random = new Random(3025);
        var list = new List<string>();
        for (var i = 0; i < 1000; i++)
        {
            var at = random.Next(list.Count + 1);
            var key = FractionalIndex.Between(at > 0 ? list[at - 1] : null, at < list.Count ? list[at] : null);
            list.Insert(at, key);
        }
        Assert.That(list, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
        Assert.That(list.Distinct().Count(), Is.EqualTo(list.Count));
        Assert.That(list.All(FractionalIndex.IsValid), Is.True);
    }

    [Test]
    public void Same_neighbours_give_the_same_key()
    {
        Assert.That(FractionalIndex.Between("a", "c"), Is.EqualTo(FractionalIndex.Between("a", "c")));
        Assert.That(FractionalIndex.After("V"), Is.EqualTo(FractionalIndex.After("V")));
    }

    [Test]
    public void Two_nodes_inserting_at_the_same_spot_sort_the_same_everywhere()
    {
        var a = FractionalIndex.Between(null, null);
        var c = FractionalIndex.After(a);
        var onLaptop = (Key: "tab-laptop", Order: FractionalIndex.Between(a, c));
        var onDesktop = (Key: "tab-desktop", Order: FractionalIndex.Between(a, c));
        Assert.That(onLaptop.Order, Is.EqualTo(onDesktop.Order));

        var rows = new[] { ("tab-a", a), ("tab-c", c), onLaptop, onDesktop };
        var laptopView = FractionalIndex.Sort(rows, r => r.Item2, r => r.Item1).Select(r => r.Item1);
        var desktopView = FractionalIndex.Sort(rows.Reverse(), r => r.Item2, r => r.Item1).Select(r => r.Item1);

        Assert.That(laptopView, Is.EqualTo(new[] { "tab-a", "tab-desktop", "tab-laptop", "tab-c" }));
        Assert.That(desktopView, Is.EqualTo(laptopView));
    }

    [Test]
    public void Compare_orders_by_order_key_then_item_key()
    {
        Assert.That(FractionalIndex.Compare("a", "z", "b", "a"), Is.LessThan(0));
        Assert.That(FractionalIndex.Compare("b", "a", "a", "z"), Is.GreaterThan(0));
        Assert.That(FractionalIndex.Compare("V", "group-1", "V", "group-2"), Is.LessThan(0));
        Assert.That(FractionalIndex.Compare("V", "group-1", "V", "group-1"), Is.Zero);
    }

    [Test]
    public void A_tied_item_moved_after_its_twin_breaks_the_tie()
    {
        var a = FractionalIndex.Between(null, null);
        var c = FractionalIndex.After(a);
        var tied = FractionalIndex.Between(a, c);
        var moved = FractionalIndex.Between(tied, c);
        var between = FractionalIndex.Between(tied, moved);
        AssertOrdered(tied, between);
        AssertOrdered(between, moved);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(100)]
    public void Sequence_gives_ascending_unique_keys(int count)
    {
        var keys = FractionalIndex.Sequence(count);
        Assert.That(keys, Has.Count.EqualTo(count));
        Assert.That(keys, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
        Assert.That(keys.Distinct().Count(), Is.EqualTo(count));
        Assert.That(keys.All(FractionalIndex.IsValid), Is.True);
        Assert.That(keys.All(k => k.Length <= 2), Is.True, "a fresh list of 100 keeps short keys");
    }

    [TestCase(null, false)]
    [TestCase("", false)]
    [TestCase("a0", false)]
    [TestCase("0", false)]
    [TestCase("a-b", false)]
    [TestCase("a.", false)]
    [TestCase("V", true)]
    [TestCase("01", true)]
    [TestCase("zz", true)]
    public void IsValid_accepts_only_base62_keys_without_a_trailing_zero(string? key, bool valid) =>
        Assert.That(FractionalIndex.IsValid(key), Is.EqualTo(valid));

    [TestCase("b", "a")]
    [TestCase("a", "a")]
    [TestCase("a0", "b")]
    [TestCase("a", "b0")]
    [TestCase("", "b")]
    [TestCase("a", "b!")]
    public void Between_refuses_bad_or_unordered_neighbours(string before, string after) =>
        Assert.Throws<ArgumentException>(() => FractionalIndex.Between(before, after));

    [Test]
    public void Sequence_refuses_a_negative_count() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FractionalIndex.Sequence(-1));
}
