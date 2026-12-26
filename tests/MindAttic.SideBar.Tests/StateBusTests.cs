using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Reminders;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>The roster, orgs, settings, pause and reminders on the status bus (M.ORCH-T891): each change written is pushed whole,
/// as its own kind, once a process turns publishing on; the daemon keeps only its own store's for subscribers that connect later.</summary>
[NonParallelizable] // swaps AppBusClient.Send and the store's change hook, which are process-wide
public sealed class StateBusTests
{
    private static readonly DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempDirs temps = new();
    private readonly List<StatusEnvelope> sent = [];
    private Func<StatusEnvelope, bool> wasSend = null!;

    [SetUp]
    public void SetUp()
    {
        sent.Clear();
        wasSend = AppBusClient.Send;
        AppBusClient.Send = e => { lock (sent) sent.Add(e); return true; };
    }

    [TearDown]
    public void TearDown()
    {
        StateBus.Disable();
        StateBus.Says = StateBus.IsLiveStore;
        AppBusClient.Send = wasSend;
        temps.DeleteAll();
    }

    private JsonStore Scratch()
    {
        var dir = temps.New();
        return new JsonStore(dir, new OrchestratorDb(Path.Combine(dir, "data", "orchestrator.db")));
    }

    private T Last<T>(string kind) where T : class =>
        sent.LastOrDefault(e => e.Kind == kind)?.PayloadAs<T>() ?? throw new AssertionException($"no {kind} message was sent");

    [Test]
    public void Each_store_change_is_its_own_kind_and_any_other_is_none()
    {
        var store = Scratch();
        Assert.That(StateBus.KindOf(new StoreChange(JsonStore.SettingsName, store.Db, store)), Is.EqualTo(StateBus.Settings));
        Assert.That(StateBus.KindOf(new StoreChange(ReminderBook.Name, store.Db, store)), Is.EqualTo(StateBus.Reminders));
        Assert.That(StateBus.KindOf(new StoreChange(StoreChanges.Members, store.Db, null)), Is.EqualTo(StateBus.Members));
        Assert.That(StateBus.KindOf(new StoreChange(StoreChanges.Orgs, store.Db, null)), Is.EqualTo(StateBus.Orgs));
        Assert.That(StateBus.KindOf(new StoreChange(Budget.UsageCutoffs.StateName, store.Db, store)), Is.EqualTo(StateBus.Cutoffs));
        Assert.That(StateBus.KindOf(new StoreChange(Budget.WeeklyAllowances.StateName, store.Db, store)), Is.EqualTo(StateBus.Allowances));
        Assert.That(StateBus.KindOf(new StoreChange(LoginLocks.StateName, store.Db, store)), Is.EqualTo(StateBus.Locks));
        Assert.That(StateBus.KindOf(new StoreChange(JsonStore.AssignmentsName, store.Db, store)), Is.Null);
        Assert.That(StateBus.KindOf(new StoreChange(StoreChanges.Members, store.Db, store)), Is.Null, "a state row named members is no table");
    }

    [Test]
    public void Nothing_is_pushed_until_a_process_turns_publishing_on()
    {
        var store = Scratch();
        store.SaveSettings(new OrchestratorSettings { WarnPercent = 70 });
        ReminderBook.Add(store, "call", Now.AddHours(1), null, Now);
        Assert.That(sent.Where(e => StateBus.IsStateKind(e.Kind)), Is.Empty);
    }

    [Test]
    public void Each_change_is_pushed_whole_as_it_commits_with_its_store_and_full_precision()
    {
        var store = Scratch();
        StateBus.Enable(background: false);

        store.SaveSettings(new OrchestratorSettings { WarnPercent = 70, DiskWarnGb = 12.345678901234567, PaceCurveK = 0.1 + 0.2 });
        var settings = Last<SettingsPayload>(StateBus.Settings);
        Assert.That(settings.Store, Is.EqualTo(store.Db.Path));
        Assert.That(settings.Settings.WarnPercent, Is.EqualTo(70));
        Assert.That(settings.Settings.DiskWarnGb, Is.EqualTo(12.345678901234567));
        Assert.That(settings.Settings.PaceCurveK, Is.EqualTo(0.1 + 0.2));

        var later = ReminderBook.Add(store, "later", Now.AddHours(2), "ryan", Now);
        var sooner = ReminderBook.Add(store, "sooner", Now.AddHours(1), null, Now);
        Assert.That(Last<RemindersPayload>(StateBus.Reminders).Pending.Select(r => r.Id), Is.EqualTo(new[] { sooner.Id, later.Id }));
        ReminderBook.Cancel(store, sooner.Id);
        Assert.That(Last<RemindersPayload>(StateBus.Reminders).Pending.Select(r => r.Text), Is.EqualTo(new[] { "later" }));

        MemberRoster.Add(store.Db, "amy@example.com", "Amy", "member", "standard", null, Now);
        MemberRoster.Add(store.Db, "bo@example.com", "Bo", "admin", "premium", null, Now);
        Assert.That(Last<MembersPayload>(StateBus.Members).Members.Select(m => m.Email), Is.EqualTo(new[] { "amy@example.com", "bo@example.com" }));
        var before = sent.Count(e => e.Kind == StateBus.Members);
        MemberRoster.Set(store.Db, "amy@example.com", "Amy", null, null, null, Now);
        Assert.That(sent.Count(e => e.Kind == StateBus.Members), Is.EqualTo(before), "a set that changes nothing pushes nothing");
        MemberRoster.Remove(store.Db, "bo@example.com");
        Assert.That(Last<MembersPayload>(StateBus.Members).Members.Select(m => m.Email), Is.EqualTo(new[] { "amy@example.com" }));

        store.Db.SaveOrg(new Organization("sales", "Sales", 1));
        store.Db.SetMember(new OrgMember("sales", "Amy", "amy@example.com"));
        var orgs = Last<OrgsPayload>(StateBus.Orgs).ToDirectory();
        Assert.That(orgs.Orgs.Select(o => o.Id), Is.EqualTo(new[] { Organization.DefaultId, "sales" }));
        Assert.That(orgs.OrgOfClaude("amy@example.com"), Is.EqualTo("sales"));

        Assert.That(sent.Where(e => StateBus.IsStateKind(e.Kind)).Select(e => e.V), Is.All.EqualTo(StateBus.Version));
    }

    /// <summary>The topics said since the last call.</summary>
    private string[] Topics()
    {
        lock (sent)
        {
            string[] topics = [.. sent.Where(e => e.Kind == AppBus.Changed).Select(e => e.PayloadAs<ChangeNotice>()!.Topic)];
            sent.Clear();
            return topics;
        }
    }

    [Test]
    public void A_state_row_saved_updated_or_deleted_says_its_topic_once_and_an_unchanged_one_nothing()
    {
        var store = Scratch();
        StateBus.Says = db => db == store.Db;
        StateBus.Enable(background: false);

        store.Db.SaveState("machine-care", "{\"a\":1}");
        Assert.That(Topics(), Is.EqualTo(new[] { "store:machine-care" }));
        store.Db.SaveState("machine-care", "{\"a\":1}");
        Assert.That(Topics(), Is.Empty);
        store.Db.SaveState("machine-care", "{\"a\":2}");
        Assert.That(Topics(), Is.EqualTo(new[] { "store:machine-care" }));
        store.Db.DeleteState("machine-care");
        Assert.That(Topics(), Is.EqualTo(new[] { "store:machine-care" }));
        store.Db.DeleteState("machine-care");
        Assert.That(Topics(), Is.Empty);
        store.Db.SaveState(Health.DaemonTick.StateName, "{}");
        Assert.That(Topics(), Is.EqualTo(new[] { ChangeBus.StoreRow(Health.DaemonTick.StateName) }), "a machine-local row too");

        store.Save("notes", new List<string> { "a" });
        Assert.That(Topics(), Is.EqualTo(new[] { "store:notes" }));
        store.Save("notes", new List<string> { "a" });
        store.Update<List<string>>("notes", _ => { });
        store.UpdateIfChanged<List<string>>("notes", _ => { });
        Assert.That(Topics(), Is.Empty);
        store.Update<List<string>>("notes", n => n.Add("b"));
        Assert.That(Topics(), Is.EqualTo(new[] { "store:notes" }));
    }

    [Test]
    public void The_assignments_and_the_agents_each_say_their_own_topic()
    {
        var store = Scratch();
        StateBus.Says = db => db == store.Db;
        StateBus.Enable(background: false);

        store.UpdateAssignments(a => a.Add(new Assignment("M.ORCH-T1", "MindAttic.Orchestrator", "", "claude", Now, false)));
        Assert.That(Topics(), Is.EqualTo(new[] { ChangeBus.Assignments }));
        store.SaveAssignments(store.LoadAssignments());
        Assert.That(Topics(), Is.Empty);
        store.SaveAssignments([]);
        Assert.That(Topics(), Is.EqualTo(new[] { ChangeBus.Assignments }));

        var book = new AgentBook(store.Db);
        var agent = book.New("builder", "amy@example.com", Now);
        Assert.That(Topics(), Is.EqualTo(new[] { ChangeBus.Agents }));
        Assert.That(book.SetState(agent.Id, AgentBook.Paused, Now).Problem, Is.Null);
        Assert.That(Topics(), Is.EqualTo(new[] { ChangeBus.Agents }));
        Assert.That(book.SetState(agent.Id, AgentBook.Paused, Now).Problem, Is.Not.Null);
        Assert.That(Topics(), Is.Empty);
    }

    [Test]
    public void The_settings_members_and_orgs_leave_their_topic_to_the_hub_and_a_scratch_store_says_none()
    {
        var store = Scratch();
        StateBus.Enable(background: false);
        store.Db.SaveState("machine-care", "{}");
        store.Save("notes", new List<string> { "a" });
        store.SaveAssignments([new Assignment("M.ORCH-T1", "MindAttic.Orchestrator", "", "claude", Now, false)]);
        Assert.That(sent, Is.Empty, "a scratch store publishes nothing the hub couldn't tell from the live one's");

        StateBus.Says = db => db == store.Db;
        store.SaveSettings(new OrchestratorSettings { WarnPercent = 70 });
        MemberRoster.Add(store.Db, "amy@example.com", "Amy", "member", "standard", null, Now);
        store.Db.SaveOrg(new Organization("sales", "Sales", 1));
        Assert.That(sent.Select(e => e.Kind), Does.Contain(StateBus.Settings).And.Contain(StateBus.Members).And.Contain(StateBus.Orgs));
        Assert.That(Topics(), Is.Empty);
    }

    [Test]
    public void A_lock_or_unlock_is_pushed_whole_as_the_login_locks_kind()
    {
        // M.ORCH-T2123: every open dashboard sees a lock change live, the same way usage-cutoffs/weekly-allowances are.
        var store = Scratch();
        StateBus.Enable(background: false);

        LoginLocks.Lock(store, "erin@example.com", "Erin", LoginLocks.ReasonManual, "you", null, Now);
        var locked = Last<LoginLocksPayload>(StateBus.Locks);
        Assert.That(locked.Store, Is.EqualTo(store.Db.Path));
        var only = locked.Locks.Single();
        Assert.That((only.Email, only.Reason, only.By), Is.EqualTo(("erin@example.com", LoginLocks.ReasonManual, "you")));

        LoginLocks.Unlock(store, "erin@example.com", "Erin", "you", Now.AddMinutes(1));
        Assert.That(Last<LoginLocksPayload>(StateBus.Locks).Locks, Is.Empty);
    }

    [Test]
    public void A_login_rename_is_pushed_once_at_once_even_when_the_members_table_is_unchanged()
    {
        // M.ORCH-T1438: User Settings' Name and Prefix live in the login's own file, which nothing watches; each Save is said as a
        // roster change so the daemon re-plans (new names on its agent cards) and every dashboard retitles its tabs right away.
        var store = Scratch();
        var home = temps.New();
        var dirs = new AccountDirs(Path.Combine(home, ".claude-accounts"), Path.Combine(home, ".claude"), Path.Combine(home, ".claude.json"));
        var folder = dirs.For("amy@example.com").Directory;
        Directory.CreateDirectory(folder);
        StateBus.Enable(background: false);
        int Pushed() => sent.Count(e => e.Kind == StateBus.Members);

        var before = Pushed();
        LoginLook.Rename(dirs, folder, "amy@example.com", "Amy", "AR", store.Db);
        Assert.That(Pushed(), Is.EqualTo(before + 1), "a login that isn't a member is still said");
        Assert.That(LoginLook.For(folder, "amy@example.com").Initials, Is.EqualTo("AR"), "written before it's said");

        MemberRoster.Add(store.Db, "amy@example.com", "Amy", "member", "standard", null, Now);
        before = Pushed();
        LoginLook.Rename(dirs, folder, "amy@example.com", "Amy", "AY", store.Db);
        Assert.That(Pushed(), Is.EqualTo(before + 1), "a Prefix-only change leaves the members table alone, and is still said");

        before = Pushed();
        LoginLook.Rename(dirs, folder, "amy@example.com", "Amy Reed", null, store.Db);
        Assert.That(Pushed(), Is.EqualTo(before + 1), "a member renamed is said once, by the roster's own write");
        Assert.That(Last<MembersPayload>(StateBus.Members).Members.Single().Name, Is.EqualTo("Amy Reed"));
    }

    [Test]
    public void A_write_never_fails_for_a_publish_that_does()
    {
        var store = Scratch();
        StateBus.Enable(background: false);
        AppBusClient.Send = _ => throw new IOException("no daemon");
        Assert.DoesNotThrow(() => store.SaveSettings(new OrchestratorSettings { WarnPercent = 60 }));
        Assert.That(store.LoadSettings().WarnPercent, Is.EqualTo(60));
    }

    [Test]
    public void The_daemon_keeps_only_its_own_store_s_state_for_subscribers_that_connect_later()
    {
        var own = Scratch();
        var other = Scratch();
        using var stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid() };
        var changed = 0;
        var hub = new AppBusHub(stream, new Tickets.TicketActivityFeed()) { OwnStore = StateBus.StoreOf(own.Db), StateChanged = () => changed++ };

        hub.Take(StatusEnvelope.Of(StateBus.Settings, Warn(own, 71), StateBus.Version));
        Assert.That(stream.Retained(StateBus.Settings), Does.Contain("\"WarnPercent\":71"));
        Assert.That(changed, Is.EqualTo(1));

        hub.Take(StatusEnvelope.Of(StateBus.Settings, Warn(other, 73), StateBus.Version));
        Assert.That(stream.Retained(StateBus.Settings), Does.Contain("\"WarnPercent\":71"), "a scratch store's settings can't stand in for the daemon's");
        Assert.That(changed, Is.EqualTo(1));
    }

    [Test]
    public void The_daemon_drops_a_state_message_older_than_the_one_it_holds()
    {
        // M.ORCH-T1002: two quick changes can reach the inbox in either order.
        var own = Scratch();
        using var stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid() };
        var changed = 0;
        var hub = new AppBusHub(stream, new Tickets.TicketActivityFeed()) { OwnStore = StateBus.StoreOf(own.Db), StateChanged = () => changed++ };
        var at = DateTime.UtcNow;
        hub.Take(StatusEnvelope.Of(StateBus.Settings, Warn(own, 71) with { AtUtc = at }, StateBus.Version));
        hub.Take(StatusEnvelope.Of(StateBus.Settings, Warn(own, 73) with { AtUtc = at.AddSeconds(-1) }, StateBus.Version));
        Assert.That(stream.Retained(StateBus.Settings), Does.Contain("\"WarnPercent\":71"), "the newer settings stay held");
        Assert.That(changed, Is.EqualTo(1));
        hub.Take(StatusEnvelope.Of(StateBus.Settings, Warn(own, 73) with { AtUtc = at.AddSeconds(1) }, StateBus.Version));
        Assert.That(stream.Retained(StateBus.Settings), Does.Contain("\"WarnPercent\":73"));
    }

    private static SettingsPayload Warn(JsonStore store, int percent) =>
        new() { Store = StateBus.StoreOf(store.Db), Settings = new OrchestratorSettings { WarnPercent = percent } };

    [Test]
    public void A_payload_round_trips_and_names_its_store()
    {
        var store = Scratch();
        var line = StatusStream.Serialize(StatusEnvelope.Of(StateBus.Members,
            new MembersPayload { Store = StateBus.StoreOf(store.Db), AtUtc = Now, Members = [new Member { Email = "amy@example.com", Name = "Amy", JoinedUtc = Now }] },
            StateBus.Version));
        Assert.That(line, Does.Contain("\"kind\":\"members\"").And.Contain("\"store\":"));
        var envelope = StatusStream.Deserialize(line)!;
        Assert.That(StateBus.SameStore(StateBus.StoreOf(envelope), store.Db.Path.ToUpperInvariant()), Is.True);
        Assert.That(envelope.PayloadAs<MembersPayload>()!.Members.Single(), Has.Property(nameof(Member.Name)).EqualTo("Amy").And.Property(nameof(Member.JoinedUtc)).EqualTo(Now));
        Assert.That(StateBus.SameStore(null, store.Db.Path), Is.False);
    }
}
