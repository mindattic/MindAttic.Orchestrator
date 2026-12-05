using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The UI apply slice (M.ORCH-T3013) is the <see cref="OrchestratorSettings.UiApplySliceMs"/> setting (M.ORCH-T3034):
/// 16 ms by default, kept to 1 to 1000 ms, taken up at each refresh through <see cref="DashboardTimings.Apply"/>.</summary>
public sealed class ApplySliceSettingTests
{
    [Test]
    public void The_default_is_a_frame()
    {
        Assert.That(new OrchestratorSettings().UiApplySliceMs, Is.EqualTo(16));
        Assert.That(new OrchestratorVaultSettings().UiApplySliceMs, Is.EqualTo(16));
        Assert.That(DashboardTimings.ApplySliceOf(new OrchestratorSettings()), Is.EqualTo(TimeSpan.FromMilliseconds(16)));
    }

    [TestCase(8d, 8d)]
    [TestCase(0d, 1d)]
    [TestCase(-5d, 1d)]
    [TestCase(5000d, 1000d)]
    [TestCase(double.NaN, 16d)]
    public void The_slice_is_kept_in_range(double setting, double ms) =>
        Assert.That(DashboardTimings.ApplySliceOf(new OrchestratorSettings { UiApplySliceMs = setting }), Is.EqualTo(TimeSpan.FromMilliseconds(ms)));

    [Test]
    public void A_refresh_takes_the_setting_up()
    {
        try
        {
            DashboardTimings.Apply(new OrchestratorSettings { UiApplySliceMs = 40 });
            Assert.That(DashboardTimings.ApplySlice, Is.EqualTo(TimeSpan.FromMilliseconds(40)));
        }
        finally { DashboardTimings.Apply(new OrchestratorSettings()); }
    }

    [Test]
    public void The_vault_value_is_clamped_into_the_settings()
    {
        var vault = new OrchestratorVaultSettings { UiApplySliceMs = 0 };
        Assert.That(vault.ApplyTo(new OrchestratorSettings(), null).UiApplySliceMs, Is.EqualTo(1));
        Assert.That(OrchestratorVaultSettings.From(new OrchestratorSettings { UiApplySliceMs = 25 }).UiApplySliceMs, Is.EqualTo(25));
    }
}
