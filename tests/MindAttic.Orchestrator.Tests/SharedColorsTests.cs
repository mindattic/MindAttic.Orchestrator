using NUnit.Framework;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Task colours in the shared UI state (M.ORCH-T2945): the colour picked on one node is the one every node paints.</summary>
[TestFixture]
public class SharedColorsTests
{
    private static MeshUiState.Row Row(string key, string? value, bool deleted = false) =>
        new(MeshUiState.OwnerScope, key, value, deleted, 1, Guid.NewGuid(), "SNOWCRASH", null, DateTime.UtcNow);

    [Test]
    public void A_logins_and_a_CLIs_colour_keys_are_registered_shared_keys()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SharedColors.LoginKey(" Amy@X.com "), Is.EqualTo("login/amy@x.com/color"));
            Assert.That(MeshUiKeys.IsShared(SharedColors.LoginKey("amy@x.com")), Is.True);
            Assert.That(SharedColors.LoginOf("login/amy@x.com/color"), Is.EqualTo("amy@x.com"));
            Assert.That(SharedColors.LoginOf("login/amy@x.com/lock"), Is.Null);
            Assert.That(SharedColors.TabKey("OMNI/42"), Is.EqualTo("tab/OMNI|42/color"));
            Assert.That(MeshUiKeys.IsShared(SharedColors.TabKey("OMNI/42")), Is.True);
            Assert.That(SharedColors.IsTabKey("tab/OMNI|42/color"), Is.True);
            Assert.That(SharedColors.IsTabKey("tab/OMNI|42/order"), Is.False);
        });
    }

    [Test]
    public void A_picked_colour_round_trips_and_no_row_differs_from_a_cleared_pick()
    {
        var key = SharedColors.TabKey("OMNI/42");
        Assert.Multiple(() =>
        {
            Assert.That(SharedColors.From(Row(key, SharedColors.ValueOf("#ad1457"))), Is.EqualTo((true, "#AD1457")));
            Assert.That(SharedColors.ValueOf(null), Is.Null);
            Assert.That(SharedColors.From(Row(key, null, deleted: true)), Is.EqualTo((true, (string?)null)));
            Assert.That(SharedColors.From(null), Is.EqualTo((false, (string?)null)));
            Assert.That(SharedColors.From(Row(key, "garbage")), Is.EqualTo((true, (string?)null)));
        });
    }
}
