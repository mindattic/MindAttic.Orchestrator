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
    [Test]
    public void Lock_and_unlock_write_the_lock_book_never_for_the_api_key()
    {
        var (model, dirs) = NewModel();
        var logins = new LoginCommands(model, () => dirs);

        Assert.That(logins.Lock("jo@example.com", true), Is.True);
        Assert.That(LoginLocks.IsLocked(LoginLocks.Load(model.Store), "jo@example.com"), Is.True);
        Assert.That(logins.Lock("jo@example.com", false), Is.True);
        Assert.That(LoginLocks.IsLocked(LoginLocks.Load(model.Store), "jo@example.com"), Is.False);
        Assert.That(logins.Lock(ApiKeyPerson.Email, true), Is.False);
    }

    [Test]
    public async Task Delete_is_refused_while_the_login_runs_clis_and_moves_its_folder_otherwise()
    {
        var (model, dirs) = NewModel();
        model.Users.SetUsers([new UserRow("jo@example.com", "Jo", true, false, ["MindAttic.Orchestrator"])]);
        var refused = await model.Commands.InvokeAsync(DeleteLoginCommand.Name, new DeleteLoginCommand("jo@example.com"));
        Assert.That(refused.Ok, Is.False);
        Assert.That(refused.Problems, Has.Some.Contains("close it first"));

        model.Users.SetUsers([new UserRow("jo@example.com", "Jo", true, false, [])]);
        var folder = dirs.For("jo@example.com").Directory;
        Directory.CreateDirectory(folder);
        Assert.That(new LoginCommands(model, () => dirs).Delete("jo@example.com"), Is.True);
        Assert.That(Directory.Exists(folder), Is.False);
        Assert.That(Directory.GetDirectories(Path.Combine(dirs.Root, ".deleted")), Has.Length.EqualTo(1));
    }

    [Test]
    public void A_saved_credential_shows_as_saved_never_with_its_password()
    {
        var (model, dirs) = NewModel();
        var store = new RosterCredentialStore(temps.New());
        var logins = new LoginCommands(model, () => dirs) { CredentialStore = store };

        Assert.That(logins.SaveCredential("jo@example.com", "s3cret"), Is.True);
        var row = model.Users.Source.Value.Credentials.Single();
        Assert.That((row.HasCredential, row.Message), Is.EqualTo((true, "Saved.")));
        Assert.That(row.ToString(), Does.Not.Contain("s3cret"));
        Assert.That(new SaveCredentialCommand("jo@example.com", "s3cret").ToString(), Does.Not.Contain("s3cret"));
        Assert.That(logins.DeleteCredential("jo@example.com"), Is.True);
        Assert.That(model.Users.Source.Value.Credentials.Single().HasCredential, Is.False);
    }
}
