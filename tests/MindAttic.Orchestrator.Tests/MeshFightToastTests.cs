using NUnit.Framework;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Which lost key fights raise a toast (M.ORCH-T3539): a field a person set does; the dashboard's own last-seen time and a
/// shared toast's row never do.</summary>
[TestFixture]
public class MeshFightToastTests
{
    [Test]
    public void Last_seen_is_written_by_every_dashboard_so_losing_it_raises_no_toast() =>
        Assert.That(MainViewModel.ToastsOnFight(MainViewModel.LastSeenKey), Is.False);

    [Test]
    public void A_shared_toasts_row_raises_no_toast() =>
        Assert.That(MainViewModel.ToastsOnFight(SharedToasts.Key("abc123")), Is.False);

    [Test]
    public void A_field_a_person_set_still_raises_one() =>
        Assert.That(MainViewModel.ToastsOnFight("tab/ryan/name"), Is.True);
}
