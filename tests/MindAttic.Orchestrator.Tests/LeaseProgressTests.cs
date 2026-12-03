using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2633: a mesh claim's lease is renewed only while the CLI working it shows progress, and never past the lease cap.</summary>
public sealed class LeaseProgressTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    private static Assignment Claim(DateTime started, string? session = null) =>
        new("A-T1", "A", @"D:\W\A", "Claude", started, Worktree: true) { Cli = 4242, CliSession = session };

    private static Snapshot With(params TranscriptSession[] sessions) =>
        new(Now, [new RepoStatus("A", @"D:\W\A", RepoState.Working, [], sessions, [], null, default)], []);

    private static TranscriptSession Session(string id, DateTime lastWrite, string? ticket) =>
        new(id, @"D:\W\A", lastWrite, default, null) { TicketId = ticket };

    [Test]
    public void A_transcript_working_the_ticket_is_progress()
    {
        var last = LeaseProgress.LastUtc(Claim(Now.AddHours(-3)), With(Session("s1", Now.AddMinutes(-5), "A-T1")), Now.AddMinutes(-45), _ => null);
        Assert.That(last, Is.EqualTo(Now.AddMinutes(-5)));
    }

    [Test]
    public void Another_tickets_transcript_in_the_shared_checkout_is_not()
    {
        var last = LeaseProgress.LastUtc(Claim(Now.AddHours(-3)), With(Session("s9", Now.AddMinutes(-1), "A-T2")), Now.AddMinutes(-45), _ => null);
        Assert.That(last, Is.EqualTo(Now.AddHours(-3)), "only the start: nothing of its own since");
    }

    [Test]
    public void The_claiming_session_counts_even_without_the_ticket_in_its_opening_prompt()
    {
        var last = LeaseProgress.LastUtc(Claim(Now.AddHours(-3), "s1"), With(Session("s1", Now.AddMinutes(-2), null)), Now.AddMinutes(-45), _ => null);
        Assert.That(last, Is.EqualTo(Now.AddMinutes(-2)));
    }

    [Test]
    public void A_commit_naming_the_ticket_is_progress_and_git_is_asked_only_when_the_transcripts_are_quiet()
    {
        var asked = 0;
        DateTime? Commit(Assignment _) { asked++; return Now.AddMinutes(-10); }
        var quiet = LeaseProgress.LastUtc(Claim(Now.AddHours(-3)), With(), Now.AddMinutes(-45), Commit);
        Assert.That(quiet, Is.EqualTo(Now.AddMinutes(-10)));
        Assert.That(asked, Is.EqualTo(1));
        LeaseProgress.LastUtc(Claim(Now.AddHours(-3)), With(Session("s1", Now.AddMinutes(-5), "A-T1")), Now.AddMinutes(-45), Commit);
        Assert.That(asked, Is.EqualTo(1), "recent transcript progress: no git call");
    }

    [Test]
    public void Quiet_thinking_inside_the_window_keeps_the_lease()
    {
        Assert.That(LeaseProgress.Stall(Claim(Now.AddHours(-2)), Now.AddMinutes(-44), Now, 45, 12), Is.Null);
    }

    [Test]
    public void No_progress_for_the_window_stalls_the_lease()
    {
        Assert.That(LeaseProgress.Stall(Claim(Now.AddHours(-2)), Now.AddMinutes(-45), Now, 45, 12), Does.Contain("no progress").And.Contain("MeshLeaseProgressMinutes"));
    }

    [Test]
    public void The_lease_cap_stalls_even_a_busy_cli()
    {
        Assert.That(LeaseProgress.Stall(Claim(Now.AddHours(-12)), Now, Now, 45, 12), Does.Contain("MeshMaxLeaseHours"));
    }

    [Test]
    public void Zero_turns_either_check_off()
    {
        Assert.That(LeaseProgress.Stall(Claim(Now.AddDays(-30)), Now.AddDays(-30), Now, 0, 0), Is.Null);
    }

    [Test]
    public void The_daemons_check_with_defaults_spares_a_cli_quiet_for_half_an_hour()
    {
        var settings = new OrchestratorSettings();
        Assert.That(settings.MeshLeaseProgressMinutes, Is.EqualTo(45));
        Assert.That(settings.MeshMaxLeaseHours, Is.EqualTo(12));
        var check = LeaseProgress.For(settings, With(Session("s1", Now.AddMinutes(-30), "A-T1")), () => Now);
        Assert.That(check(Claim(Now.AddHours(-1))), Is.Null);
    }
}
