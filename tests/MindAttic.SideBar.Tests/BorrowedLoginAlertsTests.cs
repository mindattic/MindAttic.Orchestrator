using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A login folder signed in as another account is said once, and again only after it was put right (M.ORCH-T5535).</summary>
public sealed class BorrowedLoginAlertsTests
{
    private string root = "";

    [SetUp]
    public void MakeRoot() => root = Directory.CreateTempSubdirectory("borrowed-login-").FullName;

    [TearDown]
    public void DropRoot() => Directory.Delete(root, recursive: true);

    private AccountDir SignIn(string folder, string? as_)
    {
        var dir = new AccountDir(folder, Path.Combine(root, folder));
        Directory.CreateDirectory(dir.Directory);
        File.WriteAllText(dir.ConfigPath, as_ is null ? "{}" :
            $$$"""{"oauthAccount":{"accountUuid":"id-{{{as_}}}","emailAddress":"{{{as_}}}"}}""");
        return dir;
    }

    [Test]
    public void A_folder_signed_in_as_itself_or_signed_out_says_nothing() =>
        Assert.That(new BorrowedLoginAlerts(null).Check([SignIn("a@x.com", "A@x.com"), SignIn("b@x.com", null)]), Is.Empty);

    [Test]
    public void A_wrong_account_is_in_the_inbox_with_the_command_that_fixes_it()
    {
        var inputs = new Status.OwnerInboxInputs(null!, null!, DateTime.UtcNow) { WrongAccounts = new Dictionary<string, string> { ["a@x.com"] = "other@x.com" } };
        var item = Status.OwnerInbox.Build(inputs, [Status.OwnerInbox.WrongAccounts]).Single();
        Assert.That(item.Kind, Is.EqualTo(Status.OwnerInbox.WrongAccount));
        Assert.That(item.Title, Does.Contain("other@x.com"));
        Assert.That(item.Action, Is.EqualTo("orchestrator login --account a@x.com"));
    }

    [Test]
    public void The_owners_own_login_on_the_api_key_folder_is_no_mix_up_and_another_members_is()
    {
        var alerts = new BorrowedLoginAlerts(null) { Members = () => [new() { Email = "sam@work.com", Name = "Sam", Role = "primary-owner" },
            new() { Email = "sam@home.com", Name = "Sam" }, new() { Email = "amy@work.com", Name = "Amy" }] };
        Assert.That(alerts.Check([SignIn(Billing.ApiKeyPerson.Email, "amy@work.com")]), Has.Count.EqualTo(1));
        Assert.That(alerts.Check([SignIn(Billing.ApiKeyPerson.Email, "sam@home.com")]), Is.Empty);
        Assert.That(alerts.Check([SignIn(Billing.ApiKeyPerson.Email, "amy@work.com")]), Has.Count.EqualTo(1), "said again: the owner's login put it right in between");
    }

    [Test]
    public void Another_account_is_said_once_until_it_is_put_right()
    {
        var alerts = new BorrowedLoginAlerts(null);
        var said = alerts.Check([SignIn("a@x.com", "other@x.com")]);
        Assert.That(said, Has.Count.EqualTo(1));
        Assert.That(said[0].SignedInAs, Is.EqualTo("other@x.com"));
        Assert.That(said[0].Text, Does.Contain("orchestrator login --account a@x.com"));
        Assert.That(alerts.Check([SignIn("a@x.com", "other@x.com")]), Is.Empty, "the same mix-up again");
        Assert.That(alerts.Check([SignIn("a@x.com", null)]), Is.Empty);
        Assert.That(alerts.Check([SignIn("a@x.com", "other@x.com")]), Is.Empty, "a sign-out in between isn't a fix");
        Assert.That(alerts.Check([SignIn("a@x.com", "third@x.com")]), Has.Count.EqualTo(1), "yet another account");
        Assert.That(alerts.Check([SignIn("a@x.com", "a@x.com")]), Is.Empty);
        Assert.That(alerts.Check([SignIn("a@x.com", "third@x.com")]), Has.Count.EqualTo(1), "wrong again after it was put right");
    }
}
