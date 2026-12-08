using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Settings menu's Provider, Model and Project settings commands (M.ORCH-T4083): the Launcher's providers listed with
/// their models and the default, a model written and cleared, the default changed only to a provider the Launcher has, and Project
/// settings' answer for a project on the roster, one off it and an editor that didn't open.</summary>
public sealed class ProviderCommandsTests
{
    private string dir = "";
    private string settings = "";

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-providers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        settings = Path.Combine(dir, "agent-settings.json");
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private DashboardModel Model() => new(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });

    [Test]
    public void The_list_holds_each_provider_with_its_models_and_Claude_as_the_default()
    {
        var choices = ProviderCommands.List(Model(), settings);
        Assert.That(choices.Default, Is.EqualTo(Providers.Claude));
        Assert.That(choices.Providers.Select(p => p.Key), Is.EquivalentTo(Sessions.LauncherProviders.Defaults.Select(p => p.Key)));
    }

    [Test]
    public void A_set_model_is_listed_first_and_a_cleared_one_is_gone()
    {
        var model = Model();
        Assert.That(ProviderCommands.SetModel(new(Providers.Claude, "some-model"), settings), Is.True);
        var claude = ProviderCommands.List(model, settings).Providers.Single(p => p.Key == Providers.Claude);
        Assert.That(claude.Model, Is.EqualTo("some-model"));
        Assert.That(claude.Models[0], Is.EqualTo("some-model"));
        Assert.That(ProviderCommands.SetModel(new(Providers.Claude, " "), settings), Is.True);
        Assert.That(ProviderCommands.List(model, settings).Providers.Single(p => p.Key == Providers.Claude).Model, Is.Null);
    }

    [Test]
    public void A_model_for_a_provider_the_Launcher_lacks_is_refused()
    {
        Assert.That(ProviderCommands.SetModel(new("NoSuchProvider", "m"), settings), Is.False);
    }

    [Test]
    public void The_default_changes_only_to_another_provider_the_Launcher_has()
    {
        var model = Model();
        var other = Sessions.LauncherProviders.Defaults.First(p => p.Key != Providers.Claude).Key;
        Assert.That(ProviderCommands.SetDefault(model, "NoSuchProvider", settings), Is.False);
        Assert.That(ProviderCommands.SetDefault(model, Providers.Claude, settings), Is.False);
        Assert.That(ProviderCommands.SetDefault(model, other.ToLowerInvariant(), settings), Is.True);
        Assert.That(ProviderCommands.List(model, settings).Default, Is.EqualTo(other));
    }

    [Test]
    public void Project_settings_opens_the_file_for_a_roster_project_and_says_why_not_otherwise()
    {
        string? openedFile = null;
        var opened = ProviderCommands.ProjectSettings("Repo", "prefix:projects:0:tabAlias", f => { openedFile = f; return true; }, settings);
        Assert.That(opened.Opened, Is.True);
        Assert.That(opened.Reason, Is.Null);
        Assert.That(openedFile, Is.EqualTo(settings));

        var offRoster = ProviderCommands.ProjectSettings("Repo", null, _ => throw new AssertionException("opened"), settings);
        Assert.That(offRoster.Opened, Is.False);
        Assert.That(offRoster.Reason, Does.Contain("Repo isn't on the Launcher's project roster"));
        Assert.That(ProviderCommands.ProjectSettings(null, null, _ => true, settings).Reason, Does.StartWith("Select a project's CLI tab first"));

        Assert.That(ProviderCommands.ProjectSettings("Repo", "s", _ => false, settings).Reason, Does.Contain(settings));
        Assert.That(ProviderCommands.ProjectSettings("Repo", "s", _ => throw new InvalidOperationException("no"), settings).Opened, Is.False);
    }
}
