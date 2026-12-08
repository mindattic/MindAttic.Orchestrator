using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Unattended;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The unattended slice (M.ORCH-T3876): each state from fixture usage rows on a fake clock, the API key never listed,
/// the cutoffs reported as set, the bulk switches, and <c>orchestrator unattended</c>'s lines matching the slice.</summary>
[TestFixture]
public sealed class UnattendedTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

    private static AccountRow Row(string email, double week, double five) => new()
    {
        Account = email, Email = email, WeekPercent = week, WeekResetUtc = Now.AddDays(2), FiveHourPercent = five,
        FiveHourResetUtc = Now.AddHours(2), ReadUtc = Now.AddMinutes(-5),
    };

    private static UnattendedRead Read(MemoryState? memory = null, IReadOnlyList<UsageCutoff>? cutoffs = null) => new(
        [
            new("locked@x.com", "Lock", true), new("off@x.com", "Off", false), new("week@x.com", "Week", true),
            new("five@x.com", "Five", true), new("busy@x.com", "Busy", true), new("idle@x.com", "Idle", true),
            new(ApiKeyPerson.Email, ApiKeyPerson.Name, true),
        ],
        [Row("locked@x.com", 10, 10), Row("off@x.com", 10, 10), Row("week@x.com", 91, 10), Row("five@x.com", 50, 98.5),
         Row("busy@x.com", 20, 20), Row("idle@x.com", 20, 20)],
        new OrchestratorSettings { Allocate = true },
        cutoffs ?? [],
        [],
        [new LoginLock { Email = "locked@x.com", Name = "Lock", Reason = LoginLocks.ReasonManual, SinceUtc = Now.AddHours(-1), By = "you" }],
        memory,
        [new CliRow(11, "s-busy", "Repo", null, null, true, true, ["Repo"], false, Now), new CliRow(12, "s-none", "Other", null, null, true, false, [], true, Now)],
        session => session == "s-busy" ? "Busy@x.com" : null,
        [new("A-T1", "A", "open", "One", null, "task", null, 0, "approved", "idle@x.com", null, null, ""),
         new("A-T2", "A", "open", "Two", null, "task", null, 0, "approved", "busy@x.com", "busy@x.com", null, "")]);

    private static UnattendedLogin Login(UnattendedSlice slice, string email) => slice.Logins.Single(l => l.Email == email);

    [Test]
    public void Each_login_is_in_its_state()
    {
        var slice = UnattendedModel.Of(Read(), Now);

        Assert.Multiple(() =>
        {
            Assert.That(slice.Logins.Select(l => l.Email), Does.Not.Contain(ApiKeyPerson.Email));
            Assert.That(Login(slice, "locked@x.com").State, Is.EqualTo(UnattendedState.Locked));
            Assert.That(Login(slice, "off@x.com").State, Is.EqualTo(UnattendedState.Off));
            Assert.That((Login(slice, "week@x.com").State, Login(slice, "week@x.com").Until), Is.EqualTo((UnattendedState.WeeklyCutoff, (DateTime?)Now.AddDays(2))));
            Assert.That((Login(slice, "five@x.com").State, Login(slice, "five@x.com").Until), Is.EqualTo((UnattendedState.WaitingReset, (DateTime?)Now.AddHours(2))));
            Assert.That(Login(slice, "busy@x.com").State, Is.EqualTo(UnattendedState.Working));
            Assert.That(Login(slice, "busy@x.com").Working, Is.EqualTo(new[] { "A-T2" }));
            Assert.That(Login(slice, "busy@x.com").Clis.Single().Allocate, Is.True);
            Assert.That(Login(slice, "idle@x.com").State, Is.EqualTo(UnattendedState.Idle));
            Assert.That(Login(slice, "idle@x.com").Queued, Is.EqualTo(new[] { "A-T1" }));
            Assert.That(slice.Unplaced.Single().Repo, Is.EqualTo("Other"));
            Assert.That((Login(slice, "idle@x.com").FiveHourCutoffPercent, Login(slice, "idle@x.com").WeeklyCutoffPercent), Is.EqualTo((98, 90)));
        });
    }

    [Test]
    public void A_login_waiting_for_its_five_hour_reset_says_when_its_work_resumes()
    {
        // M.ORCH-T3908: the reset plus the resume delay, as LimitWaker resumes it.
        var r = Read();
        var slice = UnattendedModel.Of(r with { Settings = r.Settings with { LimitResumeDelayMinutes = 2 } }, Now);
        var five = Login(slice, "five@x.com");
        Assert.That(five.Until, Is.EqualTo((DateTime?)Now.AddHours(2)), "Until stays the reset");
        Assert.That(five.Line, Does.EndWith($"work resumes at {WeeklyAllowances.When(Now.AddHours(2).AddMinutes(2))}"));
    }

    [Test]
    public void A_window_whose_reset_passed_on_the_clock_lifts_its_wait()
    {
        var later = Now.AddHours(3);
        Assert.That(Login(UnattendedModel.Of(Read(), later), "five@x.com").State, Is.EqualTo(UnattendedState.Idle));
    }

    [Test]
    public void The_memory_guard_holds_logins_with_room()
    {
        var slice = UnattendedModel.Of(Read(new MemoryState(MemoryLevel.Tight, new MemoryReading(3, 50, true), "")), Now);
        Assert.Multiple(() =>
        {
            Assert.That(Login(slice, "idle@x.com").State, Is.EqualTo(UnattendedState.MemoryHold));
            Assert.That(Login(slice, "five@x.com").State, Is.EqualTo(UnattendedState.WaitingReset));
            Assert.That(slice.Memory, Is.EqualTo(MemoryLevel.Tight));
        });
    }

    [Test]
    public void A_login_s_own_cutoff_is_reported_and_judged_by()
    {
        var slice = UnattendedModel.Of(Read(cutoffs: [new UsageCutoff { Email = "busy@x.com", WeeklyPercent = 15, FiveHourPercent = 95 }]), Now);
        Assert.That((Login(slice, "busy@x.com").State, Login(slice, "busy@x.com").WeeklyCutoffPercent), Is.EqualTo((UnattendedState.WeeklyCutoff, 15)));
    }

    [Test]
    public void Pacing_is_the_setting()
    {
        var on = Read();
        var off = on with { Settings = on.Settings with { Pacing = false } };
        Assert.Multiple(() =>
        {
            Assert.That(UnattendedModel.Of(on, Now).Pacing, Is.True);
            Assert.That(UnattendedModel.Of(off, Now).Pacing, Is.False);
            Assert.That(UnattendedModel.Lines(UnattendedModel.Of(off, Now))[0], Does.Contain("pacing: off"));
        });
    }

    [Test]
    public void The_cli_prints_the_slice()
    {
        var slice = UnattendedModel.Of(Read(), Now);
        var lines = UnattendedModel.Lines(slice);
        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Does.StartWith("/allocate: on"));
            foreach (var login in slice.Logins) Assert.That(lines.Any(l => l.StartsWith($"{login.Name} ({login.Email}): {login.Line}")), login.Email);
            Assert.That(lines, Has.Some.Contains("Repo (pid 11): /allocate on for Repo, busy"));
            Assert.That(lines, Has.Some.Contains("Other (pid 12): /allocate off, idle"));
        });
    }

    [Test]
    public void Pause_all_and_resume_all_switch_allocate_and_the_locks_they_set()
    {
        var dir = Directory.CreateTempSubdirectory("unattended").FullName;
        try
        {
            var store = new JsonStore(dir);
            var slice = UnattendedModel.Of(Read(), Now);
            Assert.That(UnattendedCommands.PauseAll(store, slice, lockLogins: true, Now), Is.True);
            var locks = LoginLocks.Load(store);
            Assert.Multiple(() =>
            {
                Assert.That(store.LoadSettings().Allocate, Is.False);
                Assert.That(locks.Where(l => l.By == UnattendedCommands.PausedBy).Select(l => l.Email), Does.Not.Contain(ApiKeyPerson.Email));
                Assert.That(locks, Has.Count.EqualTo(slice.Logins.Count(l => l.State != UnattendedState.Locked)));
            });

            Assert.That(UnattendedCommands.ResumeAll(store, Now), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(store.LoadSettings().Allocate, Is.True);
                Assert.That(LoginLocks.Load(store), Is.Empty);
            });
        }
        finally { Directory.Delete(dir, true); }
    }
}
