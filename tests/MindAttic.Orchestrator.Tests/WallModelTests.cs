using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The team wall's terminal feed (M.ORCH-T4072): only watched tabs are read, each at most the set times a second, an
/// unwatched tab is dropped with its tile, and an unchanged screen publishes nothing.</summary>
public sealed class WallModelTests
{
    private static readonly DateTime Start = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private readonly List<string> reads = [];
    private readonly Dictionary<string, string> screens = new() { ["a"] = "one", ["b"] = "two", ["c"] = "three" };

    private WallModel Wall(int perSecond = 4) => new(new Inline(), () => perSecond, (id, _) =>
    {
        reads.Add(id);
        return Task.FromResult<TermScreenText?>(screens.TryGetValue(id, out var text) ? new(id == "b", 80, 24, [text]) : null);
    }, timed: false);

    [Test]
    public async Task Only_watched_tabs_are_read()
    {
        var wall = Wall();
        await wall.TickAsync(Start);
        Assert.That(reads, Is.Empty);

        Assert.That(wall.Watch(["a", "b"]), Is.True);
        await wall.TickAsync(Start);

        Assert.That(reads, Is.EqualTo(new[] { "a", "b" }));
        var tiles = wall.Source.Value.Tiles;
        Assert.That(tiles.Select(t => t.TabId), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(tiles[0].Lines, Is.EqualTo(new[] { "one" }));
        Assert.That(tiles.Select(t => t.Asking), Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public async Task A_tab_is_read_at_most_four_times_a_second()
    {
        var wall = Wall();
        wall.Watch(["a"]);
        for (var ms = 0; ms < 1000; ms += 50) await wall.TickAsync(Start.AddMilliseconds(ms));
        Assert.That(reads, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task The_rate_comes_from_the_setting()
    {
        var wall = Wall(perSecond: 2);
        wall.Watch(["a"]);
        for (var ms = 0; ms < 1000; ms += 50) await wall.TickAsync(Start.AddMilliseconds(ms));
        Assert.That(reads, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task An_unwatched_tab_is_dropped()
    {
        var wall = Wall();
        wall.Watch(["a", "b"]);
        await wall.TickAsync(Start);

        Assert.That(wall.Watch(["b"]), Is.True);
        Assert.That(wall.Source.Value.Tiles.Select(t => t.TabId), Is.EqualTo(new[] { "b" }));
        reads.Clear();
        await wall.TickAsync(Start.AddSeconds(1));
        Assert.That(reads, Is.EqualTo(new[] { "b" }));

        wall.Watch([]);
        await wall.TickAsync(Start.AddSeconds(2));
        Assert.That(reads, Has.Count.EqualTo(1));
        Assert.That(wall.Source.Value.Tiles, Is.Empty);
    }

    [Test]
    public async Task An_unchanged_screen_publishes_nothing()
    {
        var wall = Wall();
        wall.Watch(["a"]);
        await wall.TickAsync(Start);
        var published = 0;
        wall.Source.Changed += () => published++;

        await wall.TickAsync(Start.AddSeconds(1));
        Assert.That(published, Is.Zero);

        screens["a"] = "changed";
        await wall.TickAsync(Start.AddSeconds(2));
        Assert.That(published, Is.EqualTo(1));
        Assert.That(wall.Source.Value.Tiles[0].Lines, Is.EqualTo(new[] { "changed" }));
    }

    [Test]
    public async Task The_watch_ends_with_the_client_that_owns_it()
    {
        var wall = Wall();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        wall.EndWith(first.Token);
        wall.Watch(["a"]);
        wall.EndWith(second.Token);
        wall.Watch(["a", "b"]);

        first.Cancel();
        Assert.That(wall.WatchedTabs, Is.EqualTo(new[] { "a", "b" }), "an earlier owner leaving stops nothing");

        await wall.TickAsync(Start);
        second.Cancel();
        Assert.That(wall.WatchedTabs, Is.Empty);
        Assert.That(wall.Source.Value.Tiles, Is.Empty);
        reads.Clear();
        await wall.TickAsync(Start.AddSeconds(1));
        Assert.That(reads, Is.Empty);
    }

    private sealed class Inline : IUiScheduler
    {
        public void Post(Action work) => work();

        public void PostIdle(Action work) => work();
    }
}
