using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Every number node admission adds (M.ORCH-T3155) is a Settings modal row, round-trips through the Vault settings,
/// is settable and validated by <c>orchestrator settings</c>, and is shown in the memory guard status line (M.ORCH-T3158).</summary>
public sealed class AdmissionSettingsTests
{
    private static readonly string[] Names =
    [
        nameof(OrchestratorSettings.AdmissionCommitTightPercent), nameof(OrchestratorSettings.AdmissionCommitCriticalPercent),
        nameof(OrchestratorSettings.AdmissionCommitEmergencyPercent), nameof(OrchestratorSettings.AdmissionHandleTightCount),
        nameof(OrchestratorSettings.AdmissionHandleCriticalCount), nameof(OrchestratorSettings.AdmissionHandleEmergencyCount),
        nameof(OrchestratorSettings.AdmissionResumeMarginHandles), nameof(OrchestratorSettings.AdmissionPerSubagentCommitGb),
        nameof(OrchestratorSettings.AdmissionPerSubagentHandles),
    ];

    private static OrchestratorSettings Custom() => new()
    {
        AdmissionCommitTightPercent = 90, AdmissionCommitCriticalPercent = 93, AdmissionCommitEmergencyPercent = 96,
        AdmissionHandleTightCount = 1_000_000, AdmissionHandleCriticalCount = 1_200_000, AdmissionHandleEmergencyCount = 1_400_000,
        AdmissionResumeMarginHandles = 50_000, AdmissionPerSubagentCommitGb = 2.5, AdmissionPerSubagentHandles = 30_000,
    };

    [Test]
    public void Each_is_a_settings_modal_row()
    {
        foreach (var name in Names)
        {
            var prop = typeof(OrchestratorVaultSettings).GetProperty(name);
            Assert.That(prop, Is.Not.Null, name);
            Assert.That(prop!.GetCustomAttributes(true).Select(a => a.GetType().Name), Does.Contain("SettingAttribute"), name);
        }
    }

    [Test]
    public void Each_round_trips_through_the_vault_settings()
    {
        var custom = Custom();
        var back = OrchestratorVaultSettings.From(custom).ApplyTo(new OrchestratorSettings(), null);
        foreach (var name in Names)
            Assert.That(typeof(OrchestratorSettings).GetProperty(name)!.GetValue(back),
                Is.EqualTo(typeof(OrchestratorSettings).GetProperty(name)!.GetValue(custom)), name);
    }

    [Test]
    public void The_cli_flags_set_each_and_leave_the_rest()
    {
        var flags = new SettingsCommand.Settings
        {
            AdmissionCommitTightPercent = 90, AdmissionCommitCriticalPercent = 93, AdmissionCommitEmergencyPercent = 96,
            AdmissionHandleTightCount = 1_000_000, AdmissionHandleCriticalCount = 1_200_000, AdmissionHandleEmergencyCount = 1_400_000,
            AdmissionResumeMarginHandles = 50_000, AdmissionPerSubagentCommitGb = 2.5, AdmissionPerSubagentHandles = 30_000,
        };
        var set = SettingsCommand.WithAdmission(new OrchestratorSettings(), flags);
        var custom = Custom();
        foreach (var name in Names)
            Assert.That(typeof(OrchestratorSettings).GetProperty(name)!.GetValue(set),
                Is.EqualTo(typeof(OrchestratorSettings).GetProperty(name)!.GetValue(custom)), name);

        var none = new OrchestratorSettings();
        Assert.That(SettingsCommand.WithAdmission(none, new SettingsCommand.Settings()), Is.SameAs(none));
        var one = SettingsCommand.WithAdmission(none, new SettingsCommand.Settings { AdmissionPerSubagentHandles = 5_000 });
        Assert.That((one.AdmissionPerSubagentHandles, one.AdmissionHandleTightCount), Is.EqualTo((5_000, 2_000_000)));
    }

    [Test]
    public void The_defaults_and_a_sane_custom_set_are_valid()
    {
        Assert.That(SettingsCommand.AdmissionError(new OrchestratorSettings()), Is.Null);
        Assert.That(SettingsCommand.AdmissionError(Custom()), Is.Null);
    }

    [Test]
    public void Out_of_order_or_out_of_range_numbers_are_refused()
    {
        var d = new OrchestratorSettings();
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionCommitTightPercent = 98 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionCommitEmergencyPercent = 101 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionCommitTightPercent = 0 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionHandleCriticalCount = 3_500_000 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionHandleTightCount = 5_000 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionResumeMarginHandles = -1 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionPerSubagentCommitGb = 0 }), Is.Not.Null);
        Assert.That(SettingsCommand.AdmissionError(d with { AdmissionPerSubagentHandles = 50 }), Is.Not.Null);
    }

    [Test]
    public void The_status_line_shows_each_number()
    {
        var line = SettingsCommand.AdmissionStatus(Custom());
        Assert.That(line, Does.Contain("90%").And.Contain("93%").And.Contain("96%").And.Contain("2.5 GB commit"));
        foreach (var n in new[] { 1_000_000, 1_200_000, 1_400_000, 50_000, 30_000 })
            Assert.That(line, Does.Contain(n.ToString("N0")), n.ToString());
    }
}
