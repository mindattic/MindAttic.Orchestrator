using System.ComponentModel;
using MindAttic.SideBar.Reminders;
using MindAttic.SideBar.Settings;
using NUnit.Framework;
using Serilog.Events;
using Spectre.Console;

namespace MindAttic.SideBar.Tests;

/// <summary>Reminders (M.ORCH-T477): <c>orchestrator remind</c> saves them, the daemon texts each one due through Psst.</summary>
[NonParallelizable] // the CLI tests set Ctx.StoreDirectory and AnsiConsole.Console, which are process-wide
public sealed class ReminderTests
{
    private readonly TempDirs temp = new();
    private string dir = "";
    private readonly List<(LogEventLevel Level, string Line)> said = [];
    private readonly List<(string Title, string Message, bool Urgent)> alerts = [];

    // A Monday morning.
    private static readonly DateTime Now = new(2026, 10, 19, 10, 0, 0);

    private const string PingOk = """
        MindAttic.Psst — config check
          Email-to-SMS:  configured (me@example.com)
          Recipient #:   +15555550101
          Recipient @ explicit:  <unset>
        """;

    [SetUp]
    public void SetUp()
    {
        dir = temp.New();
        said.Clear();
        alerts.Clear();
    }

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    private JsonStore Store => new(dir);

    private sealed class FakePsst(Func<IReadOnlyList<string>, ProcessResult> run) : IProcessRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout)
        {
            Calls.Add(args);
            return run(args);
        }
    }

    private static ProcessResult Ok(string output = "") => new(0, output, "", false);

    private static FakePsst Psst(Func<IReadOnlyList<string>, ProcessResult>? sms = null, string ping = PingOk) =>
        new(args => args[0] == "ping" ? Ok(ping) : (sms ?? (_ => Ok("✓ sent")))(args));

    private ReminderSender Sender(IProcessRunner runner) =>
        new(Store, new OwnerMessages(Store, runner, (level, line) => said.Add((level, line)), (title, message, urgent) => alerts.Add((title, message, urgent))), (level, line) => said.Add((level, line)));

    // ---- --at ----

    [TestCase("9am", "2026-10-20 09:00")]            // already past today: tomorrow's
    [TestCase("5pm", "2026-10-19 17:00")]
    [TestCase("5:30 PM", "2026-10-19 17:30")]
    [TestCase("21:00", "2026-10-19 21:00")]
    [TestCase("noon", "2026-10-19 12:00")]
    [TestCase("tomorrow", "2026-10-20 09:00")]
    [TestCase("tomorrow 8am", "2026-10-20 08:00")]
    [TestCase("tomorrow at 3:15pm", "2026-10-20 15:15")]
    [TestCase("tonight", "2026-10-19 20:00")]
    [TestCase("today 3pm", "2026-10-19 15:00")]
    [TestCase("fri 5pm", "2026-10-23 17:00")]
    [TestCase("Friday", "2026-10-23 09:00")]
    [TestCase("mon 9am", "2026-10-26 09:00")]        // said Monday after 9: next Monday
    [TestCase("mon 11am", "2026-10-19 11:00")]
    [TestCase("in 2h", "2026-10-19 12:00")]
    [TestCase("30m", "2026-10-19 10:30")]
    [TestCase("in 1h30m", "2026-10-19 11:30")]
    [TestCase("2 days", "2026-10-21 10:00")]
    [TestCase("now", "2026-10-19 10:00")]
    [TestCase("2026-10-25 14:00", "2026-10-25 14:00")]
    [TestCase("2026-10-25", "2026-10-25 09:00")]
    public void At_reads_clock_times_days_spans_and_dates(string text, string expected)
    {
        Assert.That(ReminderTime.TryParse(text, Now, out var local), Is.True, text);
        Assert.That(local, Is.EqualTo(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Test]
    public void Now_in_the_ambiguous_hour_is_now_utc()
    {
        // M.ORCH-T724: 1:30 AM EST (second pass, 06:30 UTC) on the night clocks fall back; local time alone reads it as EDT.
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var nowUtc = new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc);
        Assert.That(ReminderTime.TryParseUtc("now", nowUtc, eastern, out var utc, out _), Is.True);
        Assert.That(utc, Is.EqualTo(nowUtc));
    }

    [Test]
    public void A_span_across_a_dst_change_is_that_long_from_now()
    {
        // M.ORCH-T552: 1:30 AM EDT on the night clocks fall back (06:00 UTC). "in 2h" added to the wall clock read 3:30 AM
        // EST, 08:30 UTC: three hours away. It's 07:30 UTC.
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var nowUtc = new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc);
        Assert.That(ReminderTime.TryParseUtc("in 2h", nowUtc, eastern, out var utc, out var local), Is.True);
        Assert.That(utc, Is.EqualTo(nowUtc.AddHours(2)));
        Assert.That(local, Is.EqualTo(new DateTime(2026, 11, 1, 2, 30, 0)), "1:30 EDT, 1:30 EST, 2:30 EST");

        // Spring forward, 1:30 AM EST (06:30 UTC) on 2027-03-14: "30m" is 07:00 UTC, 3:00 AM EDT.
        nowUtc = new DateTime(2027, 3, 14, 6, 30, 0, DateTimeKind.Utc);
        Assert.That(ReminderTime.TryParseUtc("30m", nowUtc, eastern, out utc, out local), Is.True);
        Assert.That(utc, Is.EqualTo(nowUtc.AddMinutes(30)));
        Assert.That(local, Is.EqualTo(new DateTime(2027, 3, 14, 3, 0, 0)));

        // A clock time is still read on the wall clock.
        Assert.That(ReminderTime.TryParseUtc("tomorrow 9am", nowUtc, eastern, out utc, out _), Is.True);
        Assert.That(utc, Is.EqualTo(new DateTime(2027, 3, 15, 13, 0, 0, DateTimeKind.Utc)));
    }

    [TestCase("")]
    [TestCase("today")]
    [TestCase("whenever")]
    [TestCase("tomorrow at lunch")]
    [TestCase("in 0m")]
    public void At_refuses_what_it_cant_read(string text) => Assert.That(ReminderTime.TryParse(text, Now, out _), Is.False);

    // ---- Psst ----

    [Test]
    public void Ping_gives_the_owners_number_and_whether_psst_can_send()
    {
        var ok = PsstClient.Parse(PingOk);
        Assert.That((ok.Configured, ok.OwnerNumber, ok.Problem), Is.EqualTo((true, "+15555550101", (string?)null)));

        var off = PsstClient.Parse("  Email-to-SMS:  not configured\n  Recipient #:   <unset>\n");
        Assert.That(off.Configured, Is.False);
        Assert.That(off.OwnerNumber, Is.Null);
        Assert.That(off.Problem, Does.Contain("isn't configured"));
    }

    [Test]
    public void A_missing_psst_exe_reads_as_not_installed()
    {
        var status = new PsstClient(new FakePsst(_ => throw new Win32Exception(2))).Probe();
        Assert.That(status.Installed, Is.False);
        Assert.That(status.Problem, Does.Contain("isn't installed"));
    }

    [Test]
    public void To_takes_a_us_number_or_a_contact_in_psst_s_book()
    {
        var contacts = Path.Combine(dir, "contacts.json");
        File.WriteAllText(contacts, """{ "contacts": [ { "name": "Jordan", "phone": "+15555550123" } ] }""");
        Assert.That(PsstClient.Addressable("jordan", contacts), Is.True);
        Assert.That(PsstClient.Addressable("(555) 555-0101", contacts), Is.True);
        Assert.That(PsstClient.Addressable("+1 555 555 0101", contacts), Is.True);
        Assert.That(PsstClient.Addressable("jordna", contacts), Is.False);
        Assert.That(PsstClient.Addressable("555-0101", contacts), Is.False);
        Assert.That(PsstClient.Addressable("jordan", Path.Combine(dir, "missing.json")), Is.False);
    }

    // ---- the daemon ----

    [Test]
    public void A_due_reminder_is_texted_to_the_owner_and_marked_sent_and_a_later_one_waits()
    {
        var utc = DateTime.UtcNow;
        var due = ReminderBook.Add(Store, "call the dentist", utc.AddMinutes(-1), null, utc.AddHours(-1));
        var later = ReminderBook.Add(Store, "stand-up", utc.AddHours(1), "jordan", utc);
        var psst = Psst();

        Sender(psst).Tick(utc);

        Assert.That(psst.Calls, Has.Some.EqualTo(new[] { "sms", "+15555550101", "Reminder: call the dentist" }));
        Assert.That(psst.Calls.Count(c => c[0] == "sms"), Is.EqualTo(1));
        Assert.That(ReminderBook.Pending(Store).Select(r => r.Id), Is.EqualTo(new[] { later.Id }));
        Assert.That(Store.Load<List<Reminder>>(ReminderBook.Name).Single(r => r.Id == due.Id).SentUtc, Is.EqualTo(utc));
        Assert.That(alerts, Is.Empty);
    }

    [Test]
    public void One_missed_while_the_machine_slept_is_sent_at_the_next_tick_and_said_late()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "take the bins out", utc.AddHours(-8), "jordan", utc.AddDays(-1));
        var psst = Psst();

        Sender(psst).Tick(utc);

        Assert.That(psst.Calls, Has.Some.EqualTo(new[] { "sms", "jordan", "Reminder: take the bins out" }));
        Assert.That(said, Has.Some.Matches<(LogEventLevel Level, string Line)>(x => x.Line.Contains("sent late")));
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
    }

    [Test]
    public void A_failed_send_is_counted_alerted_once_and_retried_next_tick()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "pay rent", utc.AddMinutes(-1), null, utc.AddHours(-1));
        var fail = true;
        var psst = Psst(sms: _ => fail ? new ProcessResult(1, "", "all 8 recipients failed — smtp down", false) : Ok());
        var sender = Sender(psst);

        sender.Tick(utc);
        sender.Tick(utc.AddSeconds(15));
        var pending = ReminderBook.Pending(Store).Single();
        Assert.That(pending.Failures, Is.EqualTo(2));
        Assert.That(pending.LastError, Does.Contain("smtp down"));
        Assert.That(alerts.Count(a => a.Title == "Reminder not sent"), Is.EqualTo(1));

        fail = false;
        sender.Tick(utc.AddSeconds(30));
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
        Assert.That(psst.Calls.Count(c => c[0] == "sms"), Is.EqualTo(3));
    }

    [Test]
    public void A_send_that_times_out_isnt_tried_again_every_tick()
    {
        // M.ORCH-T508: a hung psst held the daemon's tick for 2 minutes per due reminder, every tick, past the gates' stale line.
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "one", utc.AddMinutes(-2), null, utc.AddHours(-1));
        ReminderBook.Add(Store, "two", utc.AddMinutes(-1), null, utc.AddHours(-1));
        var hang = true;
        var psst = Psst(sms: _ => hang ? new ProcessResult(-1, "", "", true) : Ok());
        var sender = Sender(psst);

        sender.Tick(utc);
        Assert.That(psst.Calls.Count(c => c[0] == "sms"), Is.EqualTo(1), "the second isn't tried behind one that hung");
        sender.Tick(utc.AddSeconds(15));
        Assert.That(psst.Calls, Has.Count.EqualTo(2), "nothing run at all on the next tick");
        Assert.That(ReminderBook.Pending(Store).Single(r => r.Text == "one").Failures, Is.EqualTo(1));

        hang = false;
        sender.Tick(utc + ReminderSender.AfterTimeout);
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
    }

    [Test]
    public void Psst_not_installed_or_not_configured_holds_them_and_alerts_once()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "water the plants", utc.AddMinutes(-1), null, utc.AddHours(-1));
        var missing = Sender(new FakePsst(_ => throw new Win32Exception(2)));
        missing.Tick(utc);
        missing.Tick(utc.AddSeconds(15));
        Assert.That(alerts.Count, Is.EqualTo(1));
        Assert.That(alerts[0].Message, Does.Contain("isn't installed"));
        Assert.That(alerts[0].Urgent, Is.True);
        Assert.That(ReminderBook.Pending(Store), Has.Count.EqualTo(1));

        alerts.Clear();
        var unconfigured = Psst(ping: "  Email-to-SMS:  not configured\n  Recipient #:   <unset>\n");
        Sender(unconfigured).Tick(utc);
        Assert.That(alerts.Single().Message, Does.Contain("isn't configured"));
        Assert.That(unconfigured.Calls.Any(c => c[0] == "sms"), Is.False);
        Assert.That(ReminderBook.Pending(Store), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_reminder_for_the_owner_waits_when_psst_has_no_number_of_its_own()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "mine", utc.AddMinutes(-1), null, utc.AddHours(-1));
        ReminderBook.Add(Store, "theirs", utc.AddMinutes(-1), "jordan", utc.AddHours(-1));
        var psst = Psst(ping: "  Email-to-SMS:  configured (me@example.com)\n  Recipient #:   <unset>\n");

        Sender(psst).Tick(utc);

        Assert.That(ReminderBook.Pending(Store).Single().Text, Is.EqualTo("mine"));
        Assert.That(alerts.Single().Message, Does.Contain("no number of its own"));
    }

    [Test]
    public void Nothing_due_runs_no_psst_at_all()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "later", utc.AddHours(1), null, utc);
        var psst = Psst();
        Sender(psst).Tick(utc);
        Assert.That(psst.Calls, Is.Empty);
    }

    [Test]
    public void Cancel_drops_a_pending_reminder_by_id_in_any_case()
    {
        var utc = DateTime.UtcNow;
        var r = ReminderBook.Add(Store, "x", utc.AddHours(1), null, utc);
        Assert.That(ReminderBook.Cancel(Store, "nope"), Is.False);
        Assert.That(ReminderBook.Cancel(Store, r.Id.ToUpperInvariant()), Is.True);
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
    }

    // ---- gateway token renewals (M.ORCH-T5694) ----

    private const string Member = "a.b@example.com";

    /// <summary>A file about a scheduled job, as <c>psst remind</c> writes it, for a token expiring in <paramref name="expiresIn"/> days.</summary>
    private string PsstJob(string scheduled, int days, int expiresIn, string? message = null)
    {
        var expires = DateTime.Now.Date.AddDays(expiresIn);
        var name = $"gateway-token-a-b-example-com-{days}d";
        Directory.CreateDirectory(scheduled);
        File.WriteAllText(Path.Combine(scheduled, name + ".json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            id = name,
            fireTime = expires.AddDays(-days).AddHours(9).ToString("yyyy-MM-ddTHH:mm:ss"),
            recipient = "default recipient",
            message = message ?? $"Renew the Orchestrator gateway token for {Member}: it expires {expires:yyyy-MM-dd} (in {days} {(days == 1 ? "day" : "days")}). Run: orchestrator gateway token {Member}",
        }));
        return name;
    }

    private ReminderSender Takeover(IProcessRunner runner, string scheduled) =>
        new(Store, new OwnerMessages(Store, runner, (level, line) => said.Add((level, line)), (_, _, _) => { }), (level, line) => said.Add((level, line)), scheduled);

    [Test]
    public void Minting_again_replaces_only_that_members_pending_renewals()
    {
        var utc = DateTime.UtcNow;
        ReminderBook.Add(Store, "mine", utc.AddDays(1), null, utc);
        GatewayTokenReminders.Schedule(Store, "other@example.com", utc.AddDays(365), utc);
        GatewayTokenReminders.Schedule(Store, Member, utc.AddDays(365), utc);
        Assert.That(GatewayTokenReminders.Schedule(Store, Member, utc.AddDays(400), utc), Is.EqualTo(7));

        var pending = ReminderBook.Pending(Store);
        Assert.That(pending, Has.Count.EqualTo(15));
        var expires = utc.AddDays(400).ToLocalTime();
        Assert.That(pending.Where(r => r.Text.Contains(Member)).Select(r => r.Text).Distinct().Single(), Does.Contain($"{expires:yyyy-MM-dd}"));
    }

    [Test]
    public void A_renewal_psst_holds_moves_to_the_book_and_is_cancelled_there()
    {
        var scheduled = Path.Combine(dir, "scheduled");
        var name = PsstJob(scheduled, 7, 60);
        PsstJob(scheduled, 3, 60, "Renew my passport"); // the name alone isn't enough
        var psst = Psst();
        var sender = Takeover(psst, scheduled);
        sender.Tick(DateTime.UtcNow);
        sender.Tick(DateTime.UtcNow);
        Assert.That(psst.Calls.Single(), Is.EqualTo(new[] { "scheduled", "cancel", name }));
        var r = ReminderBook.Pending(Store).Single();
        Assert.That(r.DueUtc, Is.EqualTo(DateTime.Now.Date.AddDays(53).AddHours(9).ToUniversalTime()));
    }

    [Test]
    public void A_renewal_from_before_a_new_mint_is_cancelled_and_not_kept()
    {
        var scheduled = Path.Combine(dir, "scheduled");
        PsstJob(scheduled, 7, 60);
        var utc = DateTime.UtcNow;
        GatewayTokenReminders.Schedule(Store, Member, utc.AddDays(365), utc);
        var psst = Psst();
        Takeover(psst, scheduled).Tick(utc);
        Assert.That(psst.Calls, Has.Count.EqualTo(1));
        Assert.That(ReminderBook.Pending(Store), Has.Count.EqualTo(7));
    }

    [Test]
    public void A_renewal_psst_cant_cancel_is_said_and_kept_in_the_book_once()
    {
        var scheduled = Path.Combine(dir, "scheduled");
        PsstJob(scheduled, 7, 60);
        var psst = Psst(sms: _ => new ProcessResult(1, "", "error: access denied", false));
        Takeover(psst, scheduled).Tick(DateTime.UtcNow);
        Takeover(psst, scheduled).Tick(DateTime.UtcNow); // the daemon restarted
        Assert.That(ReminderBook.Pending(Store), Has.Count.EqualTo(1));
        Assert.That(said.Where(s => s.Level == LogEventLevel.Warning).Select(s => s.Line), Has.All.Contain("access denied"));
        Assert.That(said, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_renewal_already_past_is_left_to_psst()
    {
        var scheduled = Path.Combine(dir, "scheduled");
        PsstJob(scheduled, 7, 5);
        var psst = Psst();
        Takeover(psst, scheduled).Tick(DateTime.UtcNow);
        Assert.That(psst.Calls, Is.Empty);
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
    }

    // ---- orchestrator remind ----

    private string RunCli(out int code, params string[] args)
    {
        var previousStore = Ctx.StoreDirectory;
        var previousConsole = AnsiConsole.Console;
        var previousPsst = RemindCommand.Psst;
        var previousContacts = RemindCommand.ContactsPath;
        var output = new StringWriter();
        try
        {
            Ctx.StoreDirectory = dir;
            RemindCommand.Psst = () => new PsstClient(Psst());
            var contacts = Path.Combine(dir, "contacts.json");
            File.WriteAllText(contacts, """{ "contacts": [ { "name": "Jordan", "phone": "+15555550123" } ] }""");
            RemindCommand.ContactsPath = contacts;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(output),
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Interactive = InteractionSupport.No,
            });
            code = CliApp.Create().Run(args);
            return output.ToString();
        }
        finally
        {
            Ctx.StoreDirectory = previousStore;
            AnsiConsole.Console = previousConsole;
            RemindCommand.Psst = previousPsst;
            RemindCommand.ContactsPath = previousContacts;
        }
    }

    [Test]
    public void Remind_saves_one_lists_it_and_cancels_it()
    {
        var said = RunCli(out var code, "remind", "call the dentist", "--at", "in 2h");
        Assert.That(code, Is.EqualTo(0), said);
        var r = ReminderBook.Pending(Store).Single();
        Assert.That(r.Text, Is.EqualTo("call the dentist"));
        Assert.That(r.To, Is.Null);
        Assert.That(r.DueUtc, Is.EqualTo(DateTime.UtcNow.AddHours(2)).Within(TimeSpan.FromMinutes(1)));
        Assert.That(said, Does.Contain(r.Id));

        Assert.That(RunCli(out code, "remind", "--list"), Does.Contain("call the dentist"));
        RunCli(out code, "remind", "--cancel", r.Id);
        Assert.That(code, Is.EqualTo(0));
        Assert.That(ReminderBook.Pending(Store), Is.Empty);
    }

    [Test]
    public void Remind_refuses_no_time_an_unreadable_time_a_past_one_and_an_unknown_contact()
    {
        RunCli(out var code, "remind", "x");
        Assert.That(code, Is.EqualTo(1));
        RunCli(out code, "remind", "x", "--at", "whenever");
        Assert.That(code, Is.EqualTo(1));
        RunCli(out code, "remind", "x", "--at", "2020-01-01 09:00");
        Assert.That(code, Is.EqualTo(1));
        Assert.That(RunCli(out code, "remind", "x", "--at", "5m", "--to", "jordna"), Does.Contain("isn't a Psst contact"));
        Assert.That(code, Is.EqualTo(1));
        Assert.That(ReminderBook.Pending(Store), Is.Empty);

        RunCli(out code, "remind", "x", "--at", "5m", "--to", "jordan");
        Assert.That(code, Is.EqualTo(0));
        Assert.That(ReminderBook.Pending(Store).Single().To, Is.EqualTo("jordan"));
    }

    // ---- Psst on a cutoff alert (M.ORCH-T742) ----

    [Test]
    public void An_alert_is_texted_to_the_recipient()
    {
        var psst = Psst();
        var alerts = new PsstAlerts(new PsstClient(psst), (level, line) => said.Add((level, line)));
        var s = new OrchestratorSettings();
        Assert.That(s.PsstAlertTo, Is.EqualTo("ryan"));

        alerts.Send("cutoff|a@x.com|False", "ryan", "Orchestrator: Jordan's 5-hour window is at 98%.", "Jordan reached its 5-hour cutoff")!.Wait();
        Assert.That(psst.Calls.Single(), Is.EqualTo(new[] { "sms", "ryan", "Orchestrator: Jordan's 5-hour window is at 98%." }));
        Assert.That(said.Single(), Is.EqualTo((LogEventLevel.Information, "psst: texted ryan that Jordan reached its 5-hour cutoff")));
    }

    [Test]
    public void A_failed_alert_text_is_logged_as_a_warning()
    {
        var psst = Psst(sms: _ => new ProcessResult(1, "", "no such contact", false));
        var alerts = new PsstAlerts(new PsstClient(psst), (level, line) => said.Add((level, line)));
        alerts.Send("cutoff|a@x.com|False", "ryan", "Orchestrator: Jordan's 5-hour window is at 98%.", "Jordan reached its 5-hour cutoff")!.Wait();
        Assert.That(said.Single().Level, Is.EqualTo(LogEventLevel.Warning));
        Assert.That(said.Single().Line, Does.Contain("couldn't text ryan that Jordan reached its 5-hour cutoff").And.Contain("no such contact"));
    }
}
