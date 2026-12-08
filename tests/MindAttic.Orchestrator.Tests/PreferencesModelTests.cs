using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The preferences slice and its two commands (M.ORCH-T4086): the theme and font the settings come to, the cog's answer
/// when the Vault opens, isn't installed or throws, and what a tab's Change Color refuses.</summary>
public sealed class PreferencesModelTests
{
    [Test]
    public void The_slice_holds_the_settings_theme_and_font()
    {
        var slice = PreferencesModel.Of(new OrchestratorSettings { Theme = "Light", Font = "Consolas" });
        Assert.That(slice.Theme, Is.EqualTo("Light"));
        Assert.That(slice.Font, Is.EqualTo("Consolas"));
    }

    [Test]
    public void Anything_but_Light_is_Dark_and_a_blank_font_is_the_default()
    {
        var slice = PreferencesModel.Of(new OrchestratorSettings { Theme = "", Font = " " });
        Assert.That(slice.Theme, Is.EqualTo("Dark"));
        Assert.That(slice.Font, Is.EqualTo(OrchestratorSettings.DefaultFont));
    }

    [Test]
    public void The_cog_answers_whether_the_Vault_opened()
    {
        Assert.That(PreferencesModel.OpenVault(() => true), Is.True);
        Assert.That(PreferencesModel.OpenVault(() => false), Is.False);
        Assert.That(PreferencesModel.OpenVault(() => throw new InvalidOperationException("no")), Is.False);
    }

    [Test]
    public void A_tab_colour_is_RRGGBB_or_none()
    {
        Assert.That(PreferencesModel.TabColourProblems(new("t1", "#12AB34")), Is.Empty);
        Assert.That(PreferencesModel.TabColourProblems(new("t1", null)), Is.Empty);
        Assert.That(PreferencesModel.TabColourProblems(new("t1", "red")), Has.Exactly(1).Contains("Not a colour"));
        Assert.That(PreferencesModel.TabColourProblems(new(" ", null)), Has.Exactly(1).Contains("blank"));
    }
}
