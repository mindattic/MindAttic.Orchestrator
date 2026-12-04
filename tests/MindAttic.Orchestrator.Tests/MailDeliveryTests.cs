using System.Diagnostics;
using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

public sealed class MailDeliveryTests
{
    [Test]
    public void What_was_left_survives_a_daemon_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var written = new DateTime(2026, 12, 4, 7, 0, 0, DateTimeKind.Utc);
            var left = new Dictionary<int, Daemon.MailLeft>
            {
                [26468] = new("agt-45230caddf8f4def", ["msg-1", "msg-2"], written),
            };
            File.WriteAllText(Path.Combine(dir, Daemon.MailLeftFile), Daemon.MailLeftText(left));

            var loaded = Daemon.LoadMailLeft(new ContextCycler(dir));

            Assert.That(loaded.Keys, Is.EquivalentTo(new[] { 26468 }));
            Assert.That(loaded[26468].Agent, Is.EqualTo("agt-45230caddf8f4def"));
            Assert.That(loaded[26468].Ids, Is.EquivalentTo(new[] { "msg-1", "msg-2" }));
            Assert.That(loaded[26468].WrittenUtc, Is.EqualTo(written));
            Assert.That(loaded[26468].WrittenUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void An_unreadable_or_missing_record_starts_empty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.That(Daemon.LoadMailLeft(new ContextCycler(dir)), Is.Empty);
            File.WriteAllText(Path.Combine(dir, Daemon.MailLeftFile), "{not json");
            Assert.That(Daemon.LoadMailLeft(new ContextCycler(dir)), Is.Empty);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void A_running_CLI_of_any_product_is_live_and_a_reused_pid_is_not()
    {
        using var me = Process.GetCurrentProcess();
        var started = me.StartTime.ToUniversalTime();
        Assert.That(ContextCycler.IsCliRunning(me.Id, DateTime.UtcNow), Is.True, "not a claude process, still a running CLI");
        Assert.That(ContextCycler.IsCliRunning(me.Id, DateTime.MinValue), Is.False, "no turn to date it by, and not named as a CLI");
        Assert.That(ContextCycler.IsCliRunning(me.Id, started - TimeSpan.FromHours(1)), Is.False, "started after the turn that named it");
        Assert.That(ContextCycler.IsCliRunning(0, DateTime.UtcNow), Is.False);
    }

    [Test]
    public void Mail_says_it_is_not_from_the_user()
    {
        var text = Mailbox.Nudge([new AgentMessage { Id = "msg-1", To = "agt-a", From = "agt-b", Body = "hello", SentUtc = DateTime.UtcNow }]);
        Assert.That(text, Does.Contain("not from your user"));
        Assert.That(text, Does.Contain("[msg-1] from agt-b: hello"));
    }
}
