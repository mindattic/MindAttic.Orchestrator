using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The login commands run in Core (M.ORCH-T4036): UiHost answers them, a per-CLI login signs in through its own folder,
/// Sign in all goes through the roster, and the API key is never signed in, out or renamed.</summary>
[TestFixture]
public sealed class LoginCommandsTests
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
        return (model, new AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, "claude"), Path.Combine(dir, "claude.json")));
    }

    [Test]
    public void Core_runs_the_login_commands_and_the_usage_report()
    {
        var commands = NewModel().Model.Commands;

        Assert.That(new[] { AddLoginCommand.Name, SignInCommand.Name, SignOutCommand.Name, RenameLoginCommand.Name, WriteUsageReportCommand.Name }
            .Select(n => commands.Find(n)?.Handled), Has.All.EqualTo(true));
    }

    [Test]
    public void A_login_signs_in_through_its_own_folder_and_sign_in_all_through_the_roster()
    {
        var (model, dirs) = NewModel();
        var ran = new List<string>();
        var logins = new LoginCommands(model, () => dirs)
        {
            SignInOwn = (_, email) => { ran.Add($"own {email}"); return new(email, email, null, OwnLoginOutcome.SignedIn, "signed in", []); },
            SignInEvery = (_, rows) => { ran.Add($"all {rows.Count}"); return []; },
            SignInGlobal = email => { ran.Add($"global {email}"); return 0; },
            Rows = () => [],
        };

        Assert.That(logins.SignIn("someone@example.com"), Is.True);
        Assert.That(logins.SignIn(null), Is.True);
        Assert.That(ran, Is.EqualTo(new[] { "own someone@example.com", "all 0" }));
    }

    [Test]
    public void The_api_key_is_never_signed_in_out_or_renamed()
    {
        var (model, dirs) = NewModel();
        var ran = new List<string>();
        var logins = new LoginCommands(model, () => dirs)
        {
            SignInOwn = (_, email) => { ran.Add(email); return new(email, email, null, OwnLoginOutcome.SignedIn, "", []); },
            SignInGlobal = email => { ran.Add(email); return 0; },
        };

        Assert.That(logins.Add(ApiKeyPerson.Email, null), Is.False);
        Assert.That(logins.SignIn(ApiKeyPerson.Email), Is.False);
        Assert.That(logins.SignOut(ApiKeyPerson.Email), Is.False);
        Assert.That(logins.Rename(ApiKeyPerson.Email, "Key"), Is.False);
        Assert.That(ran, Is.Empty);
    }

    [Test]
    public void A_failed_sign_in_answers_false()
    {
        var (model, dirs) = NewModel();
        var logins = new LoginCommands(model, () => dirs)
        {
            SignInOwn = (_, email) => new(email, email, null, OwnLoginOutcome.Failed, "the browser was closed", []),
        };

        Assert.That(logins.Add("someone@example.com", "Someone"), Is.False);
    }
}
