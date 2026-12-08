using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3027: the shared UI key registry names every family and its shapes; any other key, and every piece of
/// machine-local state (the selected or open CLI, focus, scroll, window geometry), is refused by the registry, the store and the
/// replica.</summary>
public sealed class MeshUiKeysTests
{
    [Test]
    public void The_registry_lists_exactly_the_shared_families() =>
        Assert.That(MeshUiKeys.Families, Is.EqualTo(new[] { "sidebar/", "login/", "tab/", "group/", "setting/", "banner/", "badge/", "presence/", "queue/", "queueimg/" }));

    private static readonly string[] SharedKeys =
    [
        MeshUiKeys.SidebarExpand("rig", "ryan@example.com"),
        MeshUiKeys.SidebarExpandNode("rig"),
        MeshUiKeys.SidebarPanel("users", "collapsed"),
        MeshUiKeys.SidebarPanel("users", "order"),
        MeshUiKeys.LoginLock("ryan@example.com"),
        MeshUiKeys.TabField("4f2a", "name"),
        MeshUiKeys.TabField("4f2a", "color"),
        MeshUiKeys.TabField("4f2a", "tabcolor"),
        MeshUiKeys.TabField("4f2a", "alias"),
        MeshUiKeys.TabField("4f2a", "order"),
        MeshUiKeys.GroupField("g1", "name"),
        MeshUiKeys.GroupField("g1", "color"),
        MeshUiKeys.GroupField("g1", "order"),
        MeshUiKeys.GroupField("g1", "collapsed"),
        MeshUiKeys.GroupMember("g1", "4f2a"),
        MeshUiKeys.SettingKey("MeshUiOpsSeenDays"),
        MeshUiKeys.BannerKey("weekly-90"),
        MeshUiKeys.BadgeKey("ryan@example.com", "limit"),
        MeshUiKeys.PresenceKey("rig"),
        MeshUiKeys.QueueItem("4f2a", "9c1e"),
        MeshUiKeys.QueueImageKey("4f2a", "ab12cd"),
        MeshUiKeys.SidebarLoginOrder("rig", "ryan@example.com"),
        MeshUiKeys.SidebarWidth,
        MeshUiKeys.SidebarCompact,
    ];

    [Test]
    public void Every_family_shape_is_shared()
    {
        Assert.That(SharedKeys, Is.All.Matches<string>(MeshUiKeys.IsShared));
        Assert.That(MeshUiKeys.Families, Is.All.Matches<string>(f => SharedKeys.Any(k => k.StartsWith(f, StringComparison.Ordinal))),
            "every family has a shape in the list above");
        Assert.That(MeshUiKeys.TabField("s1", "name"), Is.EqualTo("tab/s1/name"), "j.5's tab key");
        Assert.That(MeshUiKeys.QueueItem("s1", "i1"), Is.EqualTo("queue/s1/i1"), "j.5's queue key (M.ORCH-T3132)");
    }

    [TestCase("")]
    [TestCase("a")]
    [TestCase("x/y")]
    [TestCase("tab/s1")]
    [TestCase("tab//name")]
    [TestCase("tab/s1/name/extra")]
    [TestCase("tab/s1/title")]
    [TestCase("sidebar/expand/rig")]
    [TestCase("sidebar/expand/rig|")]
    [TestCase("sidebar/expand/rig|a|b")]
    [TestCase("sidebar/expand-node/rig|a")]
    [TestCase("sidebar/panel/users/width")]
    [TestCase("sidebar/width/rig")]
    [TestCase("sidebar/compact/rig")]
    [TestCase("login/a@b/limit")]
    [TestCase("group/g1/members")]
    [TestCase("setting/")]
    [TestCase("setting/1Bad")]
    [TestCase("setting/a b")]
    [TestCase("banner/ id")]
    [TestCase("badge/target")]
    [TestCase("presence/")]
    [TestCase("presence/rig/selected")]
    [TestCase("queue/")]
    [TestCase("queue/4f2a")]
    [TestCase("queue/4f2a/")]
    [TestCase("queue//9c1e")]
    [TestCase("queue/4f2a/9c1e/text")]
    [TestCase("queue/4f2a/ 9c1e")]
    [TestCase("queueimg/")]
    [TestCase("queueimg/4f2a")]
    [TestCase("queueimg/4f2a/ab12/extra")]
    [TestCase("sidebar/family/rig")]
    public void Any_other_key_is_refused(string key) => Assert.That(MeshUiKeys.IsShared(key), Is.False);

    [Test]
    public void A_key_longer_than_the_column_is_refused() =>
        Assert.That(MeshUiKeys.IsShared(MeshUiKeys.BannerKey(new string('b', MeshUiKeys.MaxLength))), Is.False);

    /// <summary>Selection, open tabs, focus, scroll and window geometry, in every place a family has a field.</summary>
    private static IEnumerable<string> LocalKeys() => MeshUiKeys.Local.SelectMany(f => new[]
    {
        f, $"{f}/rig", $"sidebar/{f}", $"sidebar/{f}/rig", $"sidebar/panel/users/{f}", $"login/a@b/{f}",
        $"tab/4f2a/{f}", $"tab/{f}", $"group/g1/{f}", $"window/{f}", $"ui/{f}",
    });

    [Test]
    public void Machine_local_state_is_never_a_key()
    {
        Assert.That(MeshUiKeys.Local, Is.SupersetOf(new[] { "selected", "open", "active", "focus", "scroll", "window", "geometry", "size", "position" }));
        Assert.That(LocalKeys(), Is.All.Matches<string>(k => !MeshUiKeys.IsShared(k)));
    }

    [Test]
    public void The_store_refuses_a_key_outside_the_registry_before_touching_the_database()
    {
        var state = new MeshUiState(new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "rig"));
        Assert.Throws<ArgumentException>(() => state.Set("tab/4f2a/selected", "true", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => state.Delete("window/geometry", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => state.SetIfUnchanged("sidebar/focus", "1", 0, Guid.NewGuid()));
    }

    [Test]
    public void The_replica_refuses_rows_outside_the_registry()
    {
        static MeshUiState.Row Row(string key, long rev) =>
            new(MeshUiState.OwnerScope, key, "true", false, rev, Guid.NewGuid(), "rig", null, DateTime.UtcNow);
        var replica = new MeshUiReplica(null);
        var changes = replica.Apply(new MeshUiState.Batch(1, 0, 3, [Row("tab/4f2a/name", 1), Row("tab/4f2a/open", 2), Row("selected", 3)]));
        Assert.That(changes.Select(c => c.Key), Is.EqualTo(new[] { "tab/4f2a/name" }));
        Assert.That(replica.Apply(Row("tab/4f2a/active", 4)), Is.Empty);
        Assert.That(replica.Apply(new MeshUiState.Batch(1, 3, 5, [Row("window/size", 5)])), Is.Empty);
        Assert.That(replica.Rows.Keys, Is.EqualTo(new[] { "tab/4f2a/name" }));
    }
}
