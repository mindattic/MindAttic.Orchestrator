using System.Text.Json;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2117: a locked login (<see cref="LoginLocks"/>, M.ORCH-T2122) is paced to a stop by <see cref="AccountPacer"/>
/// to a stop (<see cref="AccountPacer.LockedPace"/>) until it's unlocked.</summary>
public sealed class AccountPacerLockTests
{
    private readonly TempDirs temps = new();
    private string dir = "";
    private AccountDirs dirs = null!;

    [SetUp]
    public void SetUp()
    {
        dir = temps.New();
        dirs = new AccountDirs(Path.Combine(dir, ".claude-accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static void SignIn(AccountDir account, string uuid = "acct-b") =>
        File.WriteAllText(account.ConfigPath, JsonSerializer.Serialize(new { oauthAccount = new { accountUuid = uuid, emailAddress = account.Email } }));

    [Test]
    public void A_locked_login_is_paced_to_a_stop_until_unlocked()
    {
        var b = dirs.For("b@example.com");
        Directory.CreateDirectory(b.Directory);
        SignIn(b);
        var now = DateTime.UtcNow;

        static TranscriptSession Session(string id, long fresh, DateTime at) =>
            new(id, @"D:\W\A", at, default, null) { Events = [new UsageEvent(at, new TokenUsage(fresh, 0, 0, 0))] };
        var sessions = new[] { Session("own", 1_000, now.AddMinutes(-2)) };
        var map = new Dictionary<string, string> { ["own"] = b.Directory };

        LoginLock? locked = new LoginLock { Email = "b@example.com", Name = "Bee Dee", Reason = LoginLocks.ReasonManual, SinceUtc = now, By = "you" };
        var pacer = new AccountPacer { Dirs = dirs, Probe = false, ProjectsDir = Path.Combine(dir, "no-projects"), Locks = () => locked is null ? [] : [locked] };

        var paces = pacer.Tick(sessions, map, new OrchestratorSettings(), now, now.AddHours(-1), write: true);
        var pace = paces.Single();
        Assert.That((pace.Pace.Stop, pace.Pace.SubagentAllowance), Is.EqualTo((true, 0)), "locked: stopped, no subagents");
        Assert.That(pace.Pace.Note, Does.Contain("locked").And.Contain("orchestrator org unlock b@example.com"));

        locked = null;
        var unlocked = pacer.Tick(sessions, map, new OrchestratorSettings(), now, now.AddHours(-1), write: true).Single();
        Assert.That(unlocked.Pace.Stop, Is.False, "unlocked: normal pacing again");
    }

    [Test]
    public void The_api_key_folder_runs_on_the_owners_own_login_but_never_on_another_members()
    {
        var key = dirs.For(Billing.ApiKeyPerson.Email);
        Directory.CreateDirectory(key.Directory);
        var now = DateTime.UtcNow;
        Member[] members = [new() { Email = "sam@work.com", Name = "Sam", Role = "primary-owner" }, new() { Email = "sam@home.com", Name = "Sam" },
            new() { Email = "amy@work.com", Name = "Amy" }];
        LoginLock[] locks = [];
        var readable = true;
        var pacer = new AccountPacer { Dirs = dirs, Probe = false, ProjectsDir = Path.Combine(dir, "no-projects"), Locks = () => locks,
            Members = () => readable ? members : throw new IOException("down") };
        Pace On(string email)
        {
            File.WriteAllText(key.ConfigPath, JsonSerializer.Serialize(new { oauthAccount = new { accountUuid = "id-" + email, emailAddress = email } }));
            return pacer.Tick([], new Dictionary<string, string>(), new OrchestratorSettings(), now, now.AddHours(-1), write: false).Single().Pace;
        }

        Assert.That(On("amy@work.com").StopKind, Is.EqualTo("borrowed"), "another member's allowance is never spent through it");
        Assert.That(On("stranger@x.com").StopKind, Is.EqualTo("borrowed"), "nor an account nobody on the roster has");
        readable = false;
        Assert.That(On("sam@home.com").StopKind, Is.EqualTo("borrowed"), "members that can't be read vouch for nobody");
        readable = true;
        Assert.That(On("sam@home.com").Stop, Is.False, "the owner's other login: their choice, seen once the members can be read");
        Assert.That(On("sam@work.com").Stop, Is.False, "and their own");
        locks = [new LoginLock { Email = "sam@home.com", Name = "Sam", Reason = LoginLocks.ReasonManual, SinceUtc = now, By = "you" }];
        Assert.That(On("sam@home.com").Note, Does.Contain("org unlock sam@home.com"), "that login's own lock still holds it");
        Assert.That(On("amy@work.com").StopKind, Is.EqualTo("borrowed"), "and a later wrong login is caught again");
    }

    [Test]
    public void A_members_own_folder_signed_in_as_the_owner_is_still_borrowed()
    {
        Member[] members = [new() { Email = "sam@work.com", Name = "Sam", Role = "primary-owner" }];
        Assert.That(Billing.ApiKeyPerson.OwnerSignedIn("amy@work.com", "sam@work.com", members), Is.False);
    }
}
