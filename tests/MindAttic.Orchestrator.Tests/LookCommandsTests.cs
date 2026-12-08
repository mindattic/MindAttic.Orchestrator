using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Change Color and the org switch run in Core (M.ORCH-T4044): with no WPF, a shown login's colour is written to its
/// login folder and a known org is shown; an unknown login, the API key or an unknown org is refused.</summary>
[TestFixture]
public sealed class LookCommandsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private (DashboardModel Model, AccountDirs Dirs) NewModel()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadLoginCards = _ => null,
        };
        model.Logins.Update([new Ui.Dashboard.Logins.LoginCard("jo@example.com", "Jo", null, true, false, false, new(10, null), new(20, null), null, null)], []);
        return (model, new AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, "claude"), Path.Combine(dir, "claude.json")));
    }

    [Test]
    public void Both_commands_are_run_by_core()
    {
        var commands = NewModel().Model.Commands;

        Assert.That(new[] { SetLoginColourCommand.Name, SwitchOrgCommand.Name }.Select(n => commands.Find(n)?.Handled), Has.All.EqualTo(true));
    }

    [Test]
    public void A_shown_logins_colour_is_written_and_an_unknown_login_or_the_api_key_is_refused()
    {
        var (model, dirs) = NewModel();
        var folder = dirs.For("jo@example.com").Directory;
        Directory.CreateDirectory(folder);

        Assert.That(LookCommands.SetColour(model, "jo@example.com", "#336699", dirs), Is.True);
        Assert.That(LoginLook.For(folder, "jo@example.com").TabColor, Is.EqualTo("#336699"));
        Assert.That(LookCommands.SetColour(model, "nobody@example.com", "#336699", dirs), Is.False);
        Assert.That(LookCommands.SetColour(model, ApiKeyPerson.Email, "#336699", dirs), Is.False);
    }

    [Test]
    public void A_known_org_is_shown_and_an_unknown_one_refused()
    {
        var (model, _) = NewModel();
        model.Orgs.Apply(new OrgDirectory([new Organization("sales", "Sales", 1)], []));

        Assert.That(LookCommands.SwitchOrg(model, "sales"), Is.True);
        Assert.That((model.Orgs.SelectedId, model.Orgs.Source.Value.SelectedId), Is.EqualTo(("sales", "sales")));
        Assert.That(LookCommands.SwitchOrg(model, "nowhere"), Is.False);
    }
}
