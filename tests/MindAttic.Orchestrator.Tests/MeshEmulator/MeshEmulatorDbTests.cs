using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>M.ORCH-T2583: the mesh emulator against a real shared database (one throwaway database for the whole fixture, dropped
/// after; ignored on a machine with no mesh config). Kept to the cases that need the database's own atomicity and clock; the bulk
/// of the combinatorics is in <see cref="MeshEmulatorLogicTests"/>.</summary>
[Category("Mesh")]
[NonParallelizable]
public sealed class MeshEmulatorDbTests
{
    private MeshLab lab = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var made = MeshLab.Create(out var why);
        if (made is null) Assert.Ignore(why!);
        lab = made!;
        lab.Machine("emu-schema").Claims.NewestProtocol(); // schema ready before any race
        lab.Machine("emu-schema").Members.List();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => lab?.Dispose();

    [SetUp]
    public void SetUp() => lab?.ClearRecovered();

    /// <summary>Runs every action on its own thread, released together.</summary>
    private static void Together(IReadOnlyList<Action> actions)
    {
        using var start = new Barrier(actions.Count);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = actions.Select(a => new Thread(() =>
        {
            try { start.SignalAndWait(); a(); }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        if (!errors.IsEmpty) throw new AggregateException(errors);
    }

    private static IEnumerable<TestCaseData> Races()
    {
        foreach (var machines in new[] { 2, 3, 4, 8, 16, 32 })
            foreach (var tickets in new[] { 1, 3 })
                foreach (var seed in new[] { 11, 29 })
                    yield return new TestCaseData(machines, tickets, seed).SetName($"Claim race: {machines} machines, {tickets} tickets, seed {seed}");
    }

    [TestCaseSource(nameof(Races))]
    public void Every_ticket_raced_by_many_machines_has_exactly_one_holder(int machines, int tickets, int seed)
    {
        var rng = new Random(seed);
        var sims = lab.Machines(machines, $"race{machines}");
        var ids = Enumerable.Range(0, tickets).Select(_ => MeshLab.Ticket()).ToList();
        var grants = new System.Collections.Concurrent.ConcurrentBag<(string Ticket, string Machine, MeshClaims.Grant Grant)>();
        Together([.. sims.Select((m, i) =>
        {
            var order = ids.OrderBy(_ => rng.Next()).ToList();
            var mesh = m.Claims;
            return (Action)(() =>
            {
                foreach (var t in order) grants.Add((t, m.Name, mesh.Claim(t, "Repo", 1000 + i, "s" + i, null)));
            });
        })]);
        foreach (var t in ids)
        {
            var won = grants.Where(g => g.Ticket == t && g.Grant.Granted).ToList();
            Assert.That(won, Has.Count.EqualTo(1), $"{t}: exactly one of {machines} machines holds it");
            Assert.That(won[0].Grant.Generation, Is.EqualTo(1), "one grant, one generation");
            var holder = sims[0].Claims.Holder(t);
            Assert.That(holder!.Value.Machine, Is.EqualTo(won[0].Machine).IgnoreCase, "the database agrees on the winner");
            foreach (var lost in grants.Where(g => g.Ticket == t && !g.Grant.Granted))
                Assert.That(lost.Grant.Holder, Is.EqualTo(won[0].Machine).IgnoreCase, "every loser is told who holds it");
        }
    }

    private static IEnumerable<TestCaseData> Timelines()
    {
        foreach (var lease in new[] { 1, 5, 10 })
            foreach (var grace in new[] { 0, 2, 30 })
                foreach (var delta in new[] { -5, -1, 1, 5 })
                {
                    var advance = lease + grace + delta;
                    if (advance < 0) continue;
                    yield return new TestCaseData(lease, grace, advance, delta > 0)
                        .SetName($"Lease {lease}m, grace {grace}m, {advance}m later: {(delta > 0 ? "requeued" : "still held")}");
                }
    }

    [TestCaseSource(nameof(Timelines))]
    public void A_crashed_holder_frees_its_ticket_only_after_lease_and_grace(int lease, int grace, int advance, bool freed)
    {
        var t = MeshLab.Ticket();
        var crashed = lab.Machine("tl-crashed", lease, grace);
        var other = lab.Machine("tl-other", lease, grace);
        var first = crashed.Claims.Claim(t, "Repo", 1, "s1", null);
        Assert.That(first.Granted, Is.True);
        lab.Advance(TimeSpan.FromMinutes(advance)); // the holder crashed mid-claim: nothing renews it
        var second = other.Claims.Claim(t, "Repo", 2, "s2", null);
        Assert.That(second.Granted, Is.EqualTo(freed));
        if (!freed) { Assert.That(second.Holder, Is.EqualTo("tl-crashed").IgnoreCase); return; }
        Assert.That(second.Generation, Is.EqualTo(first.Generation + 1), "a new holder bumps the generation");
        Assert.That(crashed.Claims.Renew(t, first.Generation), Is.False, "the crashed holder is fenced on its return");
        Assert.That(crashed.Claims.Release(t, first.Generation), Is.False);
        Assert.That(crashed.Claims.MayClose(t, first.Generation), Is.False);
        Assert.That(crashed.Claims.CloseRefusal(t, "s1"), Does.Contain("claimed on tl-other"));
        Assert.That(other.Claims.MayClose(t, second.Generation), Is.True);
    }

    [TestCase(1, 2)]
    [TestCase(5, 1)]
    [TestCase(10, 30)]
    public void Renewal_keeps_a_lease_alive_through_any_number_of_lease_periods(int lease, int grace)
    {
        var t = MeshLab.Ticket();
        var holder = lab.Machine("rn-holder", lease, grace);
        var rival = lab.Machine("rn-rival", lease, grace);
        var g = holder.Claims.Claim(t, "Repo", 1, "s1", null).Generation;
        for (var i = 0; i < 4; i++)
        {
            lab.Advance(TimeSpan.FromMinutes(lease) * 2 / 3);
            Assert.That(holder.Claims.Renew(t, g), Is.True, $"renewal {i}");
            Assert.That(rival.Claims.Claim(t, "Repo", 2, "s2", null).Granted, Is.False, $"after renewal {i}");
        }
    }

    [TestCase(2)]
    [TestCase(30)]
    public void After_an_outage_no_lapsed_claim_requeues_before_the_grace_runs_again(int grace)
    {
        var t = MeshLab.Ticket();
        var holder = lab.Machine("ra-holder", 1, grace);
        var rival = lab.Machine("ra-rival", 1, grace);
        Assert.That(holder.Claims.Claim(t, "Repo", 1, "s1", null).Granted, Is.True);
        lab.Advance(TimeSpan.FromMinutes(1 + grace + 10)); // the database was down past lease and grace
        rival.Claims.MarkRecovered();
        Assert.That(rival.Claims.Claim(t, "Repo", 2, "s2", null).Granted, Is.False, "recovered_at restarts the grace");
        lab.Advance(TimeSpan.FromMinutes(grace - 1));
        Assert.That(rival.Claims.Claim(t, "Repo", 2, "s2", null).Granted, Is.False, "a minute short of the grace");
        lab.Advance(TimeSpan.FromMinutes(2));
        Assert.That(rival.Claims.Claim(t, "Repo", 2, "s2", null).Granted, Is.True);
    }

    [TestCase(2)]
    [TestCase(5)]
    public void A_released_ticket_is_free_at_once_and_its_old_generation_stays_fenced(int machines)
    {
        var t = MeshLab.Ticket();
        var sims = lab.Machines(machines, "rl");
        var gens = new List<(SimMachine M, long G)>();
        foreach (var m in sims)
        {
            var g = m.Claims.Claim(t, "Repo", 1, "s1", null);
            Assert.That(g.Granted, Is.True, $"{m}: released by the one before");
            gens.Add((m, g.Generation));
            Assert.That(m.Claims.Release(t, g.Generation), Is.True);
        }
        Assert.That(gens.Select(x => x.G), Is.Ordered.Ascending.And.Unique);
        foreach (var (m, g) in gens.Take(gens.Count - 1))
        {
            Assert.That(m.Claims.MayClose(t, g), Is.False, "a stale generation never closes");
            Assert.That(m.Claims.Renew(t, g), Is.False);
        }
        Assert.That(gens[^1].M.Claims.MayClose(t, gens[^1].G), Is.True, "the newest generation, released, closes");
    }

    [Test]
    public void The_close_check_tells_machines_and_clis_apart()
    {
        var t = MeshLab.Ticket();
        var rig = lab.Machine("cc-rig");
        Assert.That(rig.Claims.CloseRefusal(t, "s1"), Is.Null, "never claimed");
        Assert.That(rig.Claims.MayClose(t, 0), Is.True);
        var g = rig.Claims.Claim(t, "Repo", 1, "s1", null);
        Assert.That(rig.Claims.CloseRefusal(t, "s1"), Is.Null);
        Assert.That(rig.Claims.CloseRefusal(t, null), Is.Null, "no session to compare");
        Assert.That(rig.Claims.CloseRefusal(t, "s2"), Does.Contain("another CLI on this machine"));
        Assert.That(lab.Machine("cc-laptop").Claims.CloseRefusal(t, "s1"), Does.Contain("claimed on cc-rig"));
        Assert.That(lab.Machine("cc-laptop").Claims.MayClose(t, g.Generation), Is.False, "another machine, even naming the generation");
        Assert.That(rig.Claims.CloseRefusal(t.ToLowerInvariant(), "S1"), Is.Null, "ticket and session case don't matter");
    }

    [TestCase(2)]
    [TestCase(4)]
    [TestCase(8)]
    public void The_dump_commit_lease_is_held_by_one_machine_at_a_time(int machines)
    {
        var key = MeshLeases.DumpCommitKey("Emu" + Guid.NewGuid().ToString("N")[..6]);
        var sims = lab.Machines(machines, "dc");
        var taken = new System.Collections.Concurrent.ConcurrentBag<(SimMachine M, long? G, string? Why)>();
        Together([.. sims.Select(m => (Action)(() => { var g = MeshLeases.TakeDumpCommit(m.Claims, key, out var why); taken.Add((m, g, why)); }))]);
        var holders = taken.Where(x => x.G is not null).ToList();
        Assert.That(holders, Has.Count.EqualTo(1));
        foreach (var x in taken.Where(x => x.G is null)) Assert.That(x.Why, Does.Contain("is held by"));
        var winner = holders[0];
        var next = sims.First(m => m != winner.M);
        Assert.That(MeshLeases.TakeDumpCommit(next.Claims, key, out _), Is.Null, "still held");
        MeshLeases.ReleaseDumpCommit(next.Claims, key, winner.G!.Value); // not its lease: no effect
        Assert.That(MeshLeases.TakeDumpCommit(next.Claims, key, out _), Is.Null);
        MeshLeases.ReleaseDumpCommit(winner.M.Claims, key, winner.G!.Value);
        Assert.That(MeshLeases.TakeDumpCommit(next.Claims, key, out _), Is.Not.Null, "free once released");
    }

    [Test]
    public void The_lease_keeper_ignores_dump_commit_leases()
    {
        var m = lab.Machine("dc-keeper");
        var key = MeshLeases.DumpCommitKey("Keep" + Guid.NewGuid().ToString("N")[..6]);
        var g = MeshLeases.TakeDumpCommit(m.Claims, key, out _);
        new MeshLeases.Keeper(nudge: (_, _) => true).Pass(m.Claims, [], "emu");
        Assert.That(m.Claims.Holder(key)!.Value.Machine, Is.EqualTo("dc-keeper"), "a pass with no assignments releases tickets, never the dump lease");
        Assert.That(m.Claims.Holder(key)!.Value.Generation, Is.EqualTo(g));
    }

    [Test]
    public void The_lease_keeper_ignores_scheduler_job_leases()
    {
        var m = lab.Machine("sj-keeper");
        var key = MeshLeases.SchedulerJobPrefix + "EMU.JOB" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var g = m.Claims.Claim(key, "MindAttic.Scheduler", null, null, null);
        Assert.That(g.Granted, Is.True);
        new MeshLeases.Keeper(nudge: (_, _) => true).Pass(m.Claims, [], "emu");
        Assert.That(m.Claims.Holder(key)!.Value.Machine, Is.EqualTo("sj-keeper"), "the Scheduler renews and finishes its own job leases");
        Assert.That(m.Claims.Holder(key)!.Value.Generation, Is.EqualTo(g.Generation));
    }

    [TestCase("DUMP_COMMIT:MindAttic.Tickets", true)]
    [TestCase("SCHED_JOB:TICKETS.RECONCILE", true)]
    [TestCase("sched_job:tickets.reconcile", true)]
    [TestCase("M.ORCH-T1", false)]
    public void Non_ticket_keys_are_known(string key, bool expected) => Assert.That(MeshLeases.IsNonTicketKey(key), Is.EqualTo(expected));

    [Test]
    public void A_partitioned_machine_claims_nothing_and_the_rest_carry_on()
    {
        var t = MeshLab.Ticket();
        var cut = lab.Machine("pt-cut");
        var live = lab.Machine("pt-live");
        cut.Partitioned = true;
        Assert.That(MeshLeases.Claim(cut.Mesh, t, "Repo", 1, "s1", null), Does.Contain("unreachable"));
        Assert.That(MeshLeases.TakeDumpCommit(cut.Mesh, MeshLeases.DumpCommitKey("Pt"), out var why), Is.Null);
        Assert.That(why, Does.Contain("unreachable"));
        Assert.That(MeshLeases.Claim(live.Mesh, t, "Repo", 2, "s2", null), Is.Null, "the rest of the mesh claims as usual");
        cut.Partitioned = false;
        Assert.That(MeshLeases.Claim(cut.Mesh, t, "Repo", 1, "s1", null), Does.Contain("claimed on pt-live"), "healed: it sees the holder");
    }

    [Test]
    public void The_keeper_reports_an_outage_once_and_marks_recovery_on_its_return()
    {
        var m = lab.Machine("kp-out");
        var keeper = new MeshLeases.Keeper(nudge: (_, _) => true);
        m.Partitioned = true;
        var down1 = keeper.Pass(m.Mesh, [], "emu");
        var down2 = keeper.Pass(m.Mesh, [], "emu");
        Assert.That(down1, Has.Some.Matches<(bool Warn, string Line)>(l => l.Warn && l.Line.Contains("unreachable")));
        Assert.That(down2, Is.Empty, "said once");
        m.Partitioned = false;
        var back = keeper.Pass(m.Mesh, [], "emu");
        Assert.That(back, Has.Some.Matches<(bool Warn, string Line)>(l => !l.Warn && l.Line.Contains("is back")));
        Assert.That(lab.Scalar("SELECT COUNT(*) FROM dbo.mesh_state WHERE name = N'recovered_at' AND value_utc IS NOT NULL AND @t = @t;", "x"), Is.EqualTo(1));
        lab.Exec("DELETE dbo.mesh_members WHERE machine = N'kp-out';");
    }

    [TestCase(2)]
    [TestCase(6)]
    public void Keeper_passes_renew_their_own_release_the_gone_and_tell_a_cli_once_its_ticket_moved(int machines)
    {
        var sims = lab.Machines(machines, "kp" + machines);
        var tickets = sims.Select(_ => MeshLab.Ticket()).ToList();
        try
        {
            for (var i = 0; i < machines; i++) Assert.That(sims[i].Claims.Claim(tickets[i], "Repo", 100 + i, "s" + i, null).Granted, Is.True);
            // Machine 0 crashed mid-claim and its lease lapsed past the grace; machine 1 took its ticket over.
            lab.Exec($"UPDATE dbo.mesh_claims SET expires = DATEADD(MINUTE, -60, SYSUTCDATETIME()) WHERE ticket = N'{tickets[0]}';");
            Assert.That(sims[1].Claims.Claim(tickets[0], "Repo", 201, "x1", null).Granted, Is.True);
            var told = new List<(int Pid, string Text)>();
            var keeper0 = new MeshLeases.Keeper(nudge: (pid, text) => { told.Add((pid, text)); return true; });
            var mine0 = new Assignment(tickets[0], "Repo", "D:\\Repo", "Claude", DateTime.UtcNow, Worktree: true) { Cli = 100, CliSession = "s0" };
            keeper0.Pass(sims[0].Claims, [mine0], "emu");
            keeper0.Pass(sims[0].Claims, [mine0], "emu");
            Assert.That(told, Has.Count.EqualTo(1), "told once");
            Assert.That(told[0].Text, Does.Contain(tickets[0]).And.Contain(sims[1].Name.ToUpperInvariant()));
            for (var i = 1; i < machines; i++)
            {
                var own = new Assignment(tickets[i], "Repo", "D:\\Repo", "Claude", DateTime.UtcNow, Worktree: true) { Cli = 100 + i, CliSession = "s" + i };
                var before = sims[i].Claims.Holder(tickets[i])!.Value.Expires;
                lab.Advance(TimeSpan.FromMinutes(1));
                var lines = new MeshLeases.Keeper(nudge: (_, _) => true).Pass(sims[i].Claims, [own], "emu");
                Assert.That(lines.Where(l => l.Warn), Is.Empty, $"{sims[i]}: {string.Join("; ", lines.Select(l => l.Line))}");
                Assert.That(sims[i].Claims.Holder(tickets[i])!.Value.Expires, Is.GreaterThan(before!.Value.AddSeconds(-60)), "renewed");
            }
            // Machine 1's takeover of ticket 0 has no assignment there: its next pass releases it, but only once the grant is older
            // than the keeper's fresh window (lease minutes x 20 seconds, M.ORCH-T2598: a claim path records its assignment after the grant).
            lab.Advance(TimeSpan.FromMinutes(5));
            new MeshLeases.Keeper(nudge: (_, _) => true).Pass(sims[1].Claims, [], "emu");
            Assert.That(sims[0].Claims.Holder(tickets[0])!.Value.Machine, Is.Null);
        }
        finally { lab.Exec($"DELETE dbo.mesh_members WHERE machine LIKE N'kp{machines}-%';"); }
    }

    [TestCase(1)]
    [TestCase(3)]
    public void A_machine_behind_the_mesh_protocol_is_refused_claims(int ahead)
    {
        var t = MeshLab.Ticket();
        var old = lab.Machine("sk-old");
        using (lab.Skew("sk-new", MeshClaims.Protocol + ahead))
        {
            var g = old.Claims.Claim(t, "Repo", 1, "s1", null);
            Assert.That(g.Granted, Is.False);
            Assert.That(g.Refused, Does.Contain("SK-OLD needs update"));
            Assert.That(MeshLeases.Claim(old.Claims, t, "Repo", 1, "s1", null), Does.Contain("needs update"));
        }
        Assert.That(old.Claims.Claim(t, "Repo", 1, "s1", null).Granted, Is.True, "the newer member gone: claims again");
    }

    [Test]
    public void A_lost_member_on_a_newer_protocol_does_not_hold_the_mesh_back()
    {
        var t = MeshLab.Ticket();
        using (lab.Skew("sk-lost", MeshClaims.Protocol + 1))
        {
            lab.Exec("UPDATE dbo.mesh_members SET last_seen = DATEADD(SECOND, -700, SYSUTCDATETIME()) WHERE machine = N'sk-lost';");
            Assert.That(lab.Machine("sk-cur").Claims.Claim(t, "Repo", 1, "s1", null).Granted, Is.True);
        }
    }

    private static readonly string Pin = new('C', 64);

    private static IEnumerable<TestCaseData> Admissions()
    {
        yield return new TestCaseData("ok", null).SetName("Join: admitted");
        yield return new TestCaseData("wrong-nonce", "nonce").SetName("Join: wrong nonce refused");
        yield return new TestCaseData("empty-nonce", "nonce").SetName("Join: empty nonce refused");
        yield return new TestCaseData("expired-nonce", "older than").SetName("Join: expired nonce refused");
        yield return new TestCaseData("self", "itself").SetName("Join: a machine joining itself refused");
        yield return new TestCaseData("bad-key", TermPeerKeys.Prefix).SetName("Join: a key that isn't a peer key refused");
        yield return new TestCaseData("bad-name", "machine name").SetName("Join: an invalid name refused");
        yield return new TestCaseData("no-gateway", "no gateway URL").SetName("Join: a member with no gateway refused");
        yield return new TestCaseData("protocol", "needs update").SetName("Join: another protocol refused");
    }

    [TestCaseSource(nameof(Admissions))]
    public void Join_admission(string fault, string? refusal)
    {
        var host = lab.Machine("jn-host");
        var joiner = lab.Machine("jn-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            if (fault != "no-gateway") joiner.Members.Serve("https://100.64.0.9:7443", Pin);
            var nonce = joiner.Members.NewJoinNonce();
            var key = TermPeerKeys.Prefix + "from-joiner";
            var name = joiner.Name;
            switch (fault)
            {
                case "wrong-nonce": nonce = new string('0', nonce.Length); break;
                case "empty-nonce": nonce = ""; break;
                case "expired-nonce": lab.Advance(TimeSpan.FromMinutes(11)); break;
                case "self": name = host.Name; break;
                case "bad-key": key = "mk1_not-a-peer"; break;
                case "bad-name": name = "bad name!"; break;
                case "protocol": lab.Exec($"UPDATE dbo.mesh_members SET protocol = {MeshClaims.Protocol + 1} WHERE machine = N'{joiner.Name}';"); break;
            }
            var why = MeshJoin.Admit(host.Members, name, nonce, key, 10, host.GatewayDirectory, host.Clock.UtcNow, out var keyForCaller, out var remote);
            if (refusal is null)
            {
                Assert.That(why, Is.Null);
                Assert.That(keyForCaller, Does.StartWith(TermPeerKeys.Prefix));
                Assert.That(remote!.Name, Is.EqualTo(joiner.Name));
                Assert.That(remote.CertSha256, Is.EqualTo(Pin));
                TermPeerKeys.TryRead(host.GatewayDirectory, out var file);
                Assert.That(TermPeerKeys.Match(file, keyForCaller), Is.EqualTo(joiner.Name), "the host's gateway now knows the joiner's key");
            }
            else
            {
                Assert.That(why, Does.Contain(refusal));
                Assert.That(keyForCaller, Is.Null, "no key minted for a refused joiner");
                Assert.That(TermPeerKeys.List(host.GatewayDirectory), Is.Empty);
            }
        }
        finally { lab.Exec($"DELETE dbo.mesh_members WHERE machine = N'{joiner.Name}';"); }
    }

    [TestCase(3)]
    [TestCase(7)]
    public void The_logins_grid_shows_every_machine_and_carries_no_credentials(int machines)
    {
        var sims = lab.Machines(machines, "lg" + machines);
        for (var i = 0; i < sims.Count; i++)
            new MeshLogins(sims[i].Config).Publish([new("Alpha@X.com", i % 2 == 0), new("beta@x.com", i % 3 == 0)]);
        var rows = new MeshLogins(sims[0].Config).Read().Where(r => r.Machine.StartsWith("lg" + machines + "-")).ToList();
        var grid = MeshLogins.Grid.From(rows, sims.Select(s => s.Name));
        Assert.That(grid.Machines, Has.Count.EqualTo(machines));
        Assert.That(grid.Logins, Is.EquivalentTo(new[] { "alpha@x.com", "beta@x.com" }));
        for (var i = 0; i < sims.Count; i++)
        {
            Assert.That(grid.IsSignedIn(sims[i].Name.ToUpperInvariant(), "ALPHA@x.com"), Is.EqualTo(i % 2 == 0));
            Assert.That(grid.IsSignedIn(sims[i].Name, "beta@x.com"), Is.EqualTo(i % 3 == 0));
        }
        new MeshLogins(sims[0].Config).Publish([]);
        Assert.That(new MeshLogins(sims[0].Config).Read().Any(r => r.Machine == sims[0].Name), Is.False, "republishing replaces a machine's rows");
        using var connection = new SqlConnection(lab.Config.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.mesh_logins');";
        var columns = new List<string>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) columns.Add(reader.GetString(0));
        // M.ORCH-T2814 deliberately added the display name and usage columns (schema v8), M.ORCH-T3541 the status (v15); still never a token or key.
        Assert.That(columns, Is.EquivalentTo(new[] { "machine", "login", "signed_in", "published", "display_name", "weekly_pct", "five_hour_pct",
            "weekly_resets_at", "five_hour_resets_at", "usage_at", "status" }), "machine, login, a flag, usage and status: never a token or key");
    }
}
