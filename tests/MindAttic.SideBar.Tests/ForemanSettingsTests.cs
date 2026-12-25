using System.Reflection;
using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5547: the Foreman is off until it's switched on, and its mode and every number is listed by the settings cog,
/// round-trips through the Vault settings and is set and checked by <c>orchestrator settings</c>.</summary>
public sealed class ForemanSettingsTests
{
    private static readonly PropertyInfo[] Foreman = [.. typeof(OrchestratorSettings).GetProperties().Where(p => p.Name.StartsWith("Foreman", StringComparison.Ordinal))];

    private static OrchestratorSettings Custom() => new()
    {
        ForemanMode = ForemanModes.Watch,
        ForemanIdleLimitSeconds = 61,
        ForemanActAfterSeconds = 41,
        ForemanTickSeconds = 6,
        ForemanStartsPerMinute = 3,
        ForemanCooldownSeconds = 121,
        ForemanBackoffSeconds = 601,
        ForemanBackoffMaxSeconds = 3601,
        ForemanTypingQuietSeconds = 121,
        ForemanWakeWaitSeconds = 301,
        ForemanReviewHours = 7,
        ForemanParkAfterMinutes = 45,
        ForemanReviewMinMinutes = 31,
        ForemanReviewTimeoutSeconds = 601,
        ForemanJudgeHours = 25,
        ForemanCloseMax = 11,
        ForemanJudgeMax = 41,
        ForemanDoneQuietHours = 25,
        ForemanStaleDays = 31,
        ForemanJudgeModel = "claude-haiku-5-5",
    };

    [Test]
    public void It_is_off_by_default()
    {
        Assert.That(new OrchestratorSettings().ForemanMode, Is.EqualTo("off"));
        Assert.That(new OrchestratorVaultSettings { ForemanMode = "nonsense" }.ApplyTo(new OrchestratorSettings(), null).ForemanMode, Is.EqualTo("off"));
    }

    [Test]
    public void Each_is_listed_and_round_trips()
    {
        var listed = SettingChange.List(new OrchestratorSettings()).Select(r => r.Name).ToList();
        var custom = Custom();
        var back = OrchestratorVaultSettings.From(custom).ApplyTo(new OrchestratorSettings(), null);
        Assert.That(Foreman, Has.Length.EqualTo(20));
        foreach (var p in Foreman)
        {
            Assert.That(listed, Does.Contain(p.Name));
            Assert.That(p.GetValue(back), Is.EqualTo(p.GetValue(custom)), p.Name);
        }
    }

    [Test]
    public void The_cli_sets_what_is_given_and_refuses_what_is_out_of_range()
    {
        var none = new OrchestratorSettings();
        Assert.That(SettingsCommand.WithForeman(none, new SettingsCommand.Settings()), Is.SameAs(none));
        var set = SettingsCommand.WithForeman(none, new SettingsCommand.Settings { ForemanMode = "Watch", ForemanTickSeconds = 7 });
        Assert.That((set.ForemanMode, set.ForemanTickSeconds, set.ForemanIdleLimitSeconds), Is.EqualTo(("watch", 7, 60)));
        Assert.That(SettingsCommand.ForemanError(new SettingsCommand.Settings { ForemanMode = "ON", ForemanTickSeconds = 7 }), Is.Null);
        Assert.That(SettingsCommand.ForemanError(new SettingsCommand.Settings { ForemanMode = "always" }), Is.Not.Null);
        Assert.That(SettingsCommand.ForemanError(new SettingsCommand.Settings { ForemanTickSeconds = 0 }), Is.Not.Null);
    }
}
