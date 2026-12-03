using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.TermHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>M.ORCH-T2583: the mesh emulator's pure half, seeded so every run makes the same cases: pacing split and cutoffs seen
/// from every simulated machine, lost-peer and skew detection, orphan requeue times, the one keyboard per session, peer keys and
/// the logins grid.</summary>
[Category("Mesh")]
public sealed class MeshEmulatorLogicTests
{
    private static readonly DateTime Now = MeshLab.Epoch;

    private static IEnumerable<int> Seeds(int count, int salt) => Enumerable.Range(0, count).Select(i => salt * 1000 + i);

    private static string Name(Random rng, int i) => (rng.Next(2) == 0 ? "rig" : "Box") + "-" + i.ToString("00");

    private static IEnumerable<TestCaseData> SplitSeeds() => Seeds(400, 1).Select(s => new TestCaseData(s).SetName($"Split, seed {s}"));

    [TestCaseSource(nameof(SplitSeeds))]
    public void The_split_gives_out_exactly_the_allowance_fairly_and_the_same_on_every_machine(int seed)
    {
        var rng = new Random(seed);
        var count = rng.Next(1, 33);
        var allowance = rng.Next(0, 4) == 0 ? rng.Next(0, 4) : rng.Next(0, 200);
        var demands = Enumerable.Range(0, count).Select(i => (Machine: Name(rng, i), Demand: rng.Next(0, 3) == 0 ? 0 : rng.Next(0, 50))).ToList();
        var shares = MeshPace.Split(allowance, demands);
        Assert.That(shares, Has.Count.EqualTo(count));
        Assert.That(shares.Values.Sum(), Is.EqualTo(allowance), "every unit given, none twice");
        long total = demands.Sum(d => d.Demand);
        foreach (var (machine, demand) in demands)
        {
            var exact = total == 0 ? (double)allowance / count : (double)allowance * demand / total;
            Assert.That(shares[machine], Is.InRange((int)Math.Floor(exact), (int)Math.Floor(exact) + 1), $"{machine}: exact {exact}");
        }
        foreach (var a in demands)
            foreach (var b in demands.Where(b => b.Demand < a.Demand))
                Assert.That(shares[a.Machine], Is.GreaterThanOrEqualTo(shares[b.Machine]), "more demand never gets less");
        // Another machine reads the same rows in another order and spells the names in another case.
        var other = MeshPace.Split(allowance, demands.OrderBy(_ => rng.Next()).Select(d => (d.Machine.ToUpperInvariant(), d.Demand)));
        foreach (var (machine, _) in demands) Assert.That(other[machine], Is.EqualTo(shares[machine]), "the same split on every machine");
    }

    private static IEnumerable<TestCaseData> ClusterSeeds() => Seeds(200, 2).Select(s => new TestCaseData(s).SetName($"Cluster view, seed {s}"));

    [TestCaseSource(nameof(ClusterSeeds))]
    public void Every_machine_computes_the_same_cluster_sums_and_shares(int seed)
    {
        var rng = new Random(seed);
        var count = rng.Next(1, 17);
        var allowance = rng.Next(0, 3) == 0 ? (int?)null : rng.Next(0, 64);
        var rows = Enumerable.Range(0, count).Select(i => new MeshBurn.Row($"m-{i:00}", "a@x.com", null, null, null, null, null,
            Math.Round(rng.NextDouble() * 500, 2), rng.Next(0, 9), rng.Next(0, 12), Now)).ToList();
        var views = rows.Select(me =>
        {
            var pace = new Pace(PaceMode.Open, 4, 600_000, me.TokensPerMinute * 60, 12_000, null, null, "") { SubagentAllowance = allowance };
            var view = new MeshPace.View(true, me.Machine, [.. rows.Where(r => r != me)], count);
            return (Me: me, Result: MeshPace.Online(pace, view, me.Subagents, me.Demand));
        }).ToList();
        var first = views[0].Result.Usage;
        Assert.That(first.TokensPerMinute, Is.EqualTo(rows.Sum(r => r.TokensPerMinute)).Within(1e-6));
        Assert.That(first.Subagents, Is.EqualTo(rows.Sum(r => r.Subagents)));
        Assert.That(first.Machines.Select(m => m.Machine), Is.EqualTo(rows.Select(r => r.Machine).Order(StringComparer.OrdinalIgnoreCase)));
        if (allowance is { } a) Assert.That(first.Machines.Sum(m => m.Allowance), Is.EqualTo(a));
        foreach (var (me, (pace, usage)) in views)
        {
            Assert.That(usage.TokensPerMinute, Is.EqualTo(first.TokensPerMinute).Within(1e-6), me.Machine);
            Assert.That(usage.Machines.Select(m => (m.Machine, m.Allowance, m.Demand, m.Subagents)),
                Is.EqualTo(first.Machines.Select(m => (m.Machine, m.Allowance, m.Demand, m.Subagents))), $"{me.Machine} sees the same split");
            Assert.That(pace.SubagentAllowance, Is.EqualTo(first.Machines.Single(m => m.Machine == me.Machine).Allowance), "keeps its own share");
            Assert.That(pace.Subagents, Is.EqualTo(me.Subagents));
        }
    }

    private static readonly double?[] FivePercents = [null, 0, 50, 85, 92.5, 95, 96, 97.9, 98, 99, 100];
    private static readonly double?[] WeekPercents = [null, 0, 50, 84, 86, 88, 89.9, 90, 95];

    private static IEnumerable<TestCaseData> OfflineCases()
    {
        foreach (var machines in new[] { 1, 2, 3 })
            foreach (var five in FivePercents)
                foreach (var week in WeekPercents)
                    foreach (var margin in new[] { 0.0, 2.0, 5.0 })
                        yield return new TestCaseData(machines, five, week, margin)
                            .SetName($"Offline: {machines} machines, 5h {five?.ToString() ?? "none"}, week {week?.ToString() ?? "none"}, margin {margin}");
    }

    [TestCaseSource(nameof(OfflineCases))]
    public void Offline_pacing_splits_by_machines_last_seen_and_stops_early_never_late(int machines, double? five, double? week, double margin)
    {
        const double fiveStop = 98, weekStop = 90;
        var pace = new Pace(PaceMode.Open, 4, 6000, 600, 1200, null, null, "") { SubagentAllowance = 12 };
        var result = MeshPace.Offline(pace, machines, five, fiveStop, week, weekStop, margin);
        var stop = (five is { } f && f >= fiveStop - margin) || (week is { } w && w >= weekStop - margin);
        Assert.That(result.Stop, Is.EqualTo(stop));
        if (stop)
        {
            Assert.That(result.Mode, Is.EqualTo(PaceMode.Over));
            Assert.That(result.SubagentAllowance, Is.EqualTo(0));
            Assert.That(result.SessionCap, Is.EqualTo(0));
            Assert.That(result.Note, Does.Contain(five is { } f2 && f2 >= fiveStop - margin ? "5-hour" : "week"));
        }
        else
        {
            Assert.That(result.SubagentAllowance, Is.EqualTo(12 / machines), "the allowance divided by the machines last seen");
            Assert.That(result.Mode, Is.EqualTo(PaceMode.Open));
        }
        if (five >= fiveStop || week >= weekStop) Assert.That(result.Stop, Is.True, "a cutoff reached always stops");
    }

    [TestCase(null, 87.0, false)]
    [TestCase(null, 88.0, true)]
    [TestCase(null, 90.0, true)]
    public void The_Ultra_login_paces_on_its_week_alone(double? five, double week, bool stop)
    {
        var pace = new Pace(PaceMode.Open, 4, 6000, 600, 1200, null, null, "") { SubagentAllowance = 6 };
        var result = MeshPace.Offline(pace, 2, five, 98, week, 90, 2);
        Assert.That(result.Stop, Is.EqualTo(stop));
        if (stop) Assert.That(result.Note, Does.Contain("week"));
    }

    private static IEnumerable<TestCaseData> PeerSeeds() => Seeds(250, 3).Select(s => new TestCaseData(s).SetName($"Peers, seed {s}"));

    [TestCaseSource(nameof(PeerSeeds))]
    public void Lost_peers_skew_and_orphans_are_seen_the_same_way_by_every_machine(int seed)
    {
        var rng = new Random(seed);
        var stale = new[] { 60, 300, 600 }[rng.Next(3)];
        var grace = new[] { 0, 5, 30 }[rng.Next(3)];
        DateTime? recovered = rng.Next(3) == 0 ? Now.AddMinutes(-rng.Next(0, 90)) : null;
        var members = Enumerable.Range(0, rng.Next(1, 12)).Select(i => new MeshMembers.Member($"m-{i:00}",
            MeshClaims.Protocol + (rng.Next(6) == 0 ? 1 : rng.Next(6) == 0 ? -1 : 0), null, null, null,
            Now.AddSeconds(-rng.Next(0, stale * 2)), null)).ToList();
        var claims = Enumerable.Range(0, rng.Next(0, 10)).Select(i => new MeshPeers.Claim($"T-{i}", members[rng.Next(members.Count)].Machine,
            rng.Next(2) == 0 ? null : rng.Next(1, 9999), rng.Next(5) == 0 ? null : Now.AddMinutes(rng.Next(-120, 30)))).ToList();
        var fresh = members.Where(m => (Now - m.LastSeen).TotalSeconds <= stale).Select(m => m.Protocol);
        var newest = Math.Max(MeshClaims.Protocol, fresh.DefaultIfEmpty(MeshClaims.Protocol).Max());
        foreach (var self in members)
        {
            var snapshot = MeshPeers.Build(self.Machine.ToUpperInvariant(), members, claims, Now, stale, grace, recovered);
            Assert.That(snapshot.Peers, Has.Count.EqualTo(members.Count - 1), "every member but itself");
            Assert.That(snapshot.Find(self.Machine), Is.Null);
            foreach (var p in snapshot.Peers)
            {
                var m = members.Single(x => x.Machine == p.Machine);
                Assert.That(p.Lost, Is.EqualTo((Now - m.LastSeen).TotalSeconds > stale), $"{p.Machine} lost");
                Assert.That(p.NeedsUpdate, Is.EqualTo(m.Protocol < newest), $"{p.Machine} needs update");
                if (p.Lost) Assert.That(p.Label, Does.Contain("unreachable since"));
                else if (p.NeedsUpdate) Assert.That(p.Label, Is.EqualTo(p.Machine.ToUpperInvariant() + " needs update"));
                else Assert.That(p.Label, Is.Null);
            }
            var expected = claims.Where(c => c.ExpiresUtc < Now).ToList();
            Assert.That(snapshot.Orphans.Select(o => o.Ticket), Is.EquivalentTo(expected.Select(c => c.Ticket)));
            Assert.That(snapshot.Orphans.Select(o => o.FreesUtc), Is.Ordered);
            foreach (var o in snapshot.Orphans)
            {
                var c = expected.Single(x => x.Ticket == o.Ticket);
                var from = recovered is { } r && r > c.ExpiresUtc ? r : c.ExpiresUtc!.Value;
                Assert.That(o.FreesUtc, Is.EqualTo(from.AddMinutes(grace)));
            }
        }
    }

    [TestCase(600, 600, false)]
    [TestCase(600, 601, true)]
    [TestCase(0, 1, false)]
    [TestCase(-5, 2, true)]
    [TestCase(30, 29, false)]
    public void A_peer_is_lost_only_past_the_stale_window(int staleSeconds, int quietSeconds, bool lost) =>
        Assert.That(MeshCompat.IsStale(Now.AddSeconds(-quietSeconds), Now, staleSeconds), Is.EqualTo(lost));

    [Test]
    public void Protocol_skew_refuses_only_the_older_side([Values(-2, -1, 0, 1, 2)] int skew)
    {
        var mine = MeshClaims.Protocol;
        Assert.That(MeshCompat.ClaimRefusal("laptop", mine, Math.Max(mine, mine + skew)), skew > 0 ? Does.Contain("LAPTOP needs update") : Is.Null);
        Assert.That(MeshCompat.Compatible(mine + skew), Is.EqualTo(skew == 0));
    }

    private static IEnumerable<TestCaseData> KeyboardSeeds() => Seeds(300, 4).Select(s => new TestCaseData(s).SetName($"Keyboard, seed {s}"));

    [TestCaseSource(nameof(KeyboardSeeds))]
    public void One_keyboard_per_session_through_any_handoff_sequence(int seed)
    {
        var rng = new Random(seed);
        var handoff = TimeSpan.FromSeconds(3);
        var policy = new ViewerPolicy();
        var present = new Dictionary<long, bool>(); // id -> interactive
        var typed = new Dictionary<long, DateTime>();
        var now = Now;
        long next = 1;
        for (var step = 0; step < 150; step++)
        {
            now += TimeSpan.FromMilliseconds(rng.Next(0, 5000));
            var op = present.Count == 0 ? 0 : rng.Next(6);
            var id = present.Count == 0 || op == 0 ? next++ : present.Keys.ElementAt(rng.Next(present.Count));
            var before = policy.Owner;
            switch (op)
            {
                case 0:
                    var interactive = rng.Next(4) != 0;
                    var joined = policy.Join(id, interactive, (ushort)rng.Next(0, 200), (ushort)rng.Next(0, 60), "m" + id);
                    present[id] = interactive;
                    if (joined) Assert.That(policy.Owner, Is.EqualTo(id));
                    if (!interactive) Assert.That(joined, Is.False, "a read-only viewer never takes the keyboard");
                    break;
                case 1:
                    var owned = policy.Leave(id);
                    present.Remove(id);
                    typed.Remove(id);
                    Assert.That(owned, Is.EqualTo(before == id));
                    Assert.That(policy.Owner, Is.Not.EqualTo(id));
                    break;
                case 2:
                    var stamp = rng.Next(2) == 0 ? now : (DateTime?)null;
                    var take = policy.TakeSize(id, stamp);
                    if (present[id])
                    {
                        Assert.That(policy.Owner, Is.EqualTo(id), "Take keyboard takes it at once");
                        Assert.That(take, Is.EqualTo(before != id));
                        if (stamp is { } t) typed[id] = t;
                    }
                    else
                    {
                        Assert.That(take, Is.False);
                        Assert.That(policy.Owner, Is.EqualTo(before));
                    }
                    break;
                case 3:
                    var applies = policy.Resize(id, (ushort)rng.Next(1, 300), (ushort)rng.Next(1, 80));
                    Assert.That(applies, Is.EqualTo(present[id] && policy.Owner == id));
                    break;
                default:
                    var holderBusy = before is { } h && h != id && present.TryGetValue(h, out var hi) && hi
                        && typed.TryGetValue(h, out var at) && now - at < handoff;
                    var verdict = policy.Input(id, now, handoff);
                    var expectAccept = present[id] && !holderBusy;
                    Assert.That(verdict.Accept, Is.EqualTo(expectAccept), $"step {step}: input from {id}, holder {before}");
                    if (verdict.Accept)
                    {
                        typed[id] = now;
                        Assert.That(policy.Owner, Is.EqualTo(id));
                        Assert.That(verdict.OwnerChanged, Is.EqualTo(before != id));
                    }
                    else Assert.That(policy.Owner, Is.EqualTo(before));
                    Assert.That(verdict.Held, Is.EqualTo(present[id] && holderBusy));
                    break;
            }
            if (policy.Owner is { } o)
                Assert.That(present.TryGetValue(o, out var i2) && i2, Is.True, $"step {step}: the holder is an interactive viewer still here");
            if (policy.OwnerSize is not null) Assert.That(policy.Owner, Is.Not.Null);
            Assert.That(policy.Count, Is.EqualTo(present.Count));
        }
    }

    private static IEnumerable<TestCaseData> PeerKeySeeds() => Seeds(40, 5).Select(s => new TestCaseData(s).SetName($"Peer keys, seed {s}"));

    [TestCaseSource(nameof(PeerKeySeeds))]
    public void A_peer_key_works_until_it_is_replaced_or_revoked_and_never_after(int seed)
    {
        var rng = new Random(seed);
        var dir = Path.Combine(Path.GetTempPath(), "mesh-emu-keys-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var peers = new[] { "laptop", "Rig", "box-01", "box.02" };
            var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dead = new List<string>();
            var clock = Now;
            for (var step = 0; step < 20; step++)
            {
                clock = clock.AddMinutes(rng.Next(1, 30));
                var peer = peers[rng.Next(peers.Length)];
                if (rng.Next(3) == 0)
                {
                    Assert.That(TermPeerKeys.Revoke(peer.ToUpperInvariant(), clock, dir), Is.EqualTo(live.ContainsKey(peer)));
                    if (live.Remove(peer, out var old)) dead.Add(old);
                }
                else
                {
                    var key = TermPeerKeys.Mint(peer, clock, dir);
                    Assert.That(key, Does.StartWith(TermPeerKeys.Prefix));
                    if (live.Remove(peer, out var old)) dead.Add(old);
                    live[peer] = key;
                }
                Assert.That(TermPeerKeys.TryRead(dir, out var file), Is.True);
                foreach (var (p, k) in live) Assert.That(TermPeerKeys.Match(file, k), Is.EqualTo(TermPeerKeys.Normalize(p)));
                foreach (var k in dead) Assert.That(TermPeerKeys.Match(file, k), Is.Null, "a replaced or revoked key fails at once");
                Assert.That(TermPeerKeys.Match(file, "mk1_" + rng.Next()), Is.Null);
                var onDisk = File.ReadAllText(TermPeerKeys.KeysPath(dir));
                foreach (var k in live.Values.Concat(dead)) Assert.That(onDisk, Does.Not.Contain(k), "only hashes on disk");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static IEnumerable<TestCaseData> GridSeeds() => Seeds(60, 6).Select(s => new TestCaseData(s).SetName($"Logins grid, seed {s}"));

    [TestCaseSource(nameof(GridSeeds))]
    public void The_logins_grid_marks_exactly_the_signed_in_cells(int seed)
    {
        var rng = new Random(seed);
        var machines = Enumerable.Range(0, rng.Next(1, 9)).Select(i => $"m-{i}").ToList();
        var logins = Enumerable.Range(0, rng.Next(1, 7)).Select(i => $"l{i}@x.com").ToList();
        var rows = machines.SelectMany(m => logins.Where(_ => rng.Next(3) != 0).Select(l => new MeshLogins.Row(m, l, rng.Next(2) == 0))).ToList();
        var silent = rng.Next(2) == 0 ? "quiet-box" : null;
        var grid = MeshLogins.Grid.From(rows, silent is null ? machines : [.. machines, silent]);
        Assert.That(grid.Machines, Has.Count.EqualTo(machines.Count + (silent is null ? 0 : 1)), "a machine that never published still shows");
        Assert.That(grid.Logins, Is.EquivalentTo(rows.Select(r => r.Login).Distinct()));
        foreach (var m in grid.Machines)
            foreach (var l in grid.Logins)
                Assert.That(grid.IsSignedIn(m.ToUpperInvariant(), l), Is.EqualTo(rows.Any(r => r.Machine == m && r.Login == l && r.SignedIn)));
    }
}
