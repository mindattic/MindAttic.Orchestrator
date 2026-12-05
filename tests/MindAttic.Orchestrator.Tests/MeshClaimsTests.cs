using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2565: exactly-once claims in the shared mesh database, run against the real SQL Server this machine's mesh
/// config names (ignored when it has none), in a throwaway database made for the run and dropped after, never the live
/// MindAttic.Mesh. Each test uses its own ticket ids and deletes its rows after.</summary>
[Category("Mesh")]
public sealed class MeshClaimsTests
{
    private MeshConfig config = null!;
    private string? throwaway;
    private readonly List<string> tickets = [];

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var c = MeshConfig.Load();
        if (c is null) Assert.Ignore("No mesh config on this machine (" + MeshConfig.FilePath + ").");
        var name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var master = new SqlConnection(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}];";
            command.ExecuteNonQuery();
        }
        catch (SqlException ex) { Assert.Ignore("Can't create a throwaway mesh test database: " + ex.Message); }
        throwaway = name;
        config = c! with { ConnectionString = new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = name }.ConnectionString };
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (throwaway is null) return;
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection(new SqlConnectionStringBuilder(config.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        master.Open();
        using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{throwaway}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{throwaway}];";
        command.ExecuteNonQuery();
    }

    [TearDown]
    public void TearDown()
    {
        if (tickets.Count == 0) return;
        using var connection = new SqlConnection(config.ConnectionString);
        connection.Open();
        foreach (var t in tickets)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM dbo.mesh_claims WHERE ticket = @t;";
            command.Parameters.AddWithValue("@t", t);
            command.ExecuteNonQuery();
        }
    }

    private string Ticket()
    {
        var id = "TEST.MESH-T" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        tickets.Add(id);
        return id;
    }

    private MeshClaims Peer(string machine, int lease = 10, int grace = 30) => new(config with { Machine = machine }, lease, grace);

    [Test]
    public void Two_machines_claiming_at_once_grant_exactly_one()
    {
        for (var round = 0; round < 10; round++)
        {
            var ticket = Ticket();
            var rig = Peer("test-rig");
            var laptop = Peer("test-laptop");
            rig.Holder(ticket); // schema ready before the race
            using var start = new Barrier(2);
            var grants = new MeshClaims.Grant[2];
            Parallel.Invoke(
                () => { start.SignalAndWait(); grants[0] = rig.Claim(ticket, "Repo", 1, "s1", null); },
                () => { start.SignalAndWait(); grants[1] = laptop.Claim(ticket, "Repo", 2, "s2", null); });
            Assert.That(grants.Count(g => g.Granted), Is.EqualTo(1), $"round {round}: exactly one machine holds {ticket}");
            var winner = grants[0].Granted ? "test-rig" : "test-laptop";
            Assert.That(rig.Holder(ticket)!.Value.Machine, Is.EqualTo(winner));
        }
    }

    [Test]
    public void A_live_lease_is_refused_to_another_machine_and_kept_by_its_holder()
    {
        var ticket = Ticket();
        var rig = Peer("test-rig");
        var first = rig.Claim(ticket, "Repo", 1, "s1", null);
        Assert.That(first.Granted, Is.True);
        var other = Peer("test-laptop").Claim(ticket, "Repo", 2, "s2", null);
        Assert.That(other.Granted, Is.False);
        Assert.That(other.Holder, Is.EqualTo("test-rig"));
        Assert.That(rig.Renew(ticket, first.Generation), Is.True);
        Assert.That(rig.Claim(ticket, "Repo", 1, "s1", null).Generation, Is.EqualTo(first.Generation), "its own claim refreshed, same generation");
    }

    [Test]
    public void A_stale_generation_can_neither_renew_nor_close()
    {
        var ticket = Ticket();
        // The rig's lease forced past its expiry with no grace, as a laptop's would be after sleeping past both.
        var rig = Peer("test-rig", lease: 1, grace: 0);
        var stale = rig.Claim(ticket, "Repo", 1, "s1", null);
        using (var connection = new SqlConnection(config.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE dbo.mesh_claims SET expires = DATEADD(MINUTE, -5, SYSUTCDATETIME()) WHERE ticket = @t;";
            command.Parameters.AddWithValue("@t", ticket);
            command.ExecuteNonQuery();
        }
        var laptop = Peer("test-laptop", lease: 10, grace: 0);
        var fresh = laptop.Claim(ticket, "Repo", 2, "s2", null);
        Assert.That(fresh.Granted, Is.True, "lapsed past the grace: re-granted");
        Assert.That(fresh.Generation, Is.GreaterThan(stale.Generation));
        Assert.That(rig.Renew(ticket, stale.Generation), Is.False, "the stale holder is fenced");
        Assert.That(rig.Release(ticket, stale.Generation), Is.False);
        Assert.That(rig.MayClose(ticket, stale.Generation), Is.False, "a stale generation can't close");
        Assert.That(laptop.MayClose(ticket, fresh.Generation), Is.True);
    }

    [Test]
    public void The_commit_gate_close_check_refuses_another_machine_or_another_cli_here()
    {
        var ticket = Ticket();
        var rig = new MeshClaims(config with { Machine = "test-rig" }, 10, 30) { IsCliAlive = _ => true };
        Assert.That(rig.CloseRefusal(ticket, "s1"), Is.Null, "never claimed: closes freely");
        Assert.That(rig.Claim(ticket, "Repo", 1, "s1", null).Granted, Is.True);
        Assert.That(rig.CloseRefusal(ticket, "s1"), Is.Null, "the holding session closes it");
        Assert.That(rig.CloseRefusal(ticket, "s2"), Does.Contain("another CLI on this machine"));
        Assert.That(Peer("test-laptop").CloseRefusal(ticket, "s1"), Does.Contain("claimed on test-rig"));
    }

    [Test]
    public void A_claim_whose_cli_is_gone_does_not_refuse_the_resumed_session()
    {
        // M.ORCH-T2904: after a crash the resumed CLI has a new session id; its dead predecessor's claim mustn't block its close.
        var ticket = Ticket();
        var rig = new MeshClaims(config with { Machine = "test-rig" }, 10, 30) { IsCliAlive = pid => pid != 30868 };
        Assert.That(rig.Claim(ticket, "Repo", 30868, "s-before-crash", null).Granted, Is.True);
        Assert.That(rig.CloseRefusal(ticket, "s-resumed"), Is.Null, "the claim's CLI is gone");
        Assert.That(Peer("test-laptop").CloseRefusal(ticket, "s-resumed"), Does.Contain("claimed on test-rig"), "another machine's claim still refuses");
    }

    [Test]
    public void A_lapsed_lease_inside_the_grace_is_not_requeued()
    {
        var ticket = Ticket();
        Assert.That(Peer("test-rig", lease: 1).Claim(ticket, "Repo", 1, "s1", null).Granted, Is.True);
        using (var connection = new SqlConnection(config.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE dbo.mesh_claims SET expires = DATEADD(MINUTE, -5, SYSUTCDATETIME()) WHERE ticket = @t;";
            command.Parameters.AddWithValue("@t", ticket);
            command.ExecuteNonQuery();
        }
        Assert.That(Peer("test-laptop", grace: 30).Claim(ticket, "Repo", 2, "s2", null).Granted, Is.False, "orphaned, but inside the grace");
    }

    [Test]
    public void A_cli_whose_ticket_moved_is_told_once_in_its_session()
    {
        var ticket = Ticket();
        Assert.That(Peer("test-laptop").Claim(ticket, "Repo", 2, "s2", null).Granted, Is.True);
        var told = new List<(int Pid, string Text)>();
        var keeper = new MeshLeases.Keeper(nudge: (pid, text) => { told.Add((pid, text)); return true; });
        var local = new Settings.Assignment(ticket, "Repo", "D:\\Repo", "Claude", DateTime.UtcNow, Worktree: true) { Cli = 4242, CliSession = "s1" };
        var rig = Peer("test-keeper");
        try
        {
            keeper.Pass(rig, [local], "test");
            keeper.Pass(rig, [local], "test");
        }
        finally
        {
            using var connection = new SqlConnection(config.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM dbo.mesh_members WHERE machine = N'test-keeper';";
            command.ExecuteNonQuery();
        }
        Assert.That(told, Has.Count.EqualTo(1));
        Assert.That(told[0].Pid, Is.EqualTo(4242));
        Assert.That(told[0].Text, Does.Contain("moved to TEST-LAPTOP").And.Contain("commit or drop your work"));
    }

    [Test]
    public void The_keeper_tick_never_waits_on_an_unreachable_database()
    {
        var unreachable = new MeshClaims(config with { ConnectionString = "Server=tcp:192.0.2.1,1433;Connect Timeout=3;Encrypt=False" }, 10, 30, 3);
        var keeper = new MeshLeases.Keeper(meshFor: _ => unreachable);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lines = keeper.Tick(new Settings.OrchestratorSettings(), () => [], DateTime.UtcNow, "test");
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "the pass runs off the tick");
        Assert.That(lines, Is.Empty);
        keeper.Wait();
        Assert.That(keeper.Tick(new Settings.OrchestratorSettings(), () => [], DateTime.UtcNow, "test"), Has.Some.Matches<(bool Warn, string Line)>(l => l.Warn && l.Line.Contains("unreachable")));
    }

    [Test]
    public void A_claim_granted_within_the_pass_interval_is_never_released_for_want_of_a_local_assignment()
    {
        var ticket = Ticket();
        var rig = Peer("test-fresh");
        Assert.That(rig.Claim(ticket, "Repo", 7, "s7", null).Granted, Is.True);
        Assert.That(rig.HeldHere(rig.LeaseMinutes * 20).Single(h => h.Ticket == ticket).Fresh, Is.True);
        Assert.That(rig.HeldHere().Single(h => h.Ticket == ticket).Fresh, Is.False, "no window, nothing fresh");
        new MeshLeases.Keeper(nudge: (_, _) => true).Pass(rig, [], "test");
        Assert.That(rig.Holder(ticket)?.Machine, Is.EqualTo("test-fresh"), "the local claim the snapshot missed keeps its mesh grant");
    }

    [Test]
    public void The_keeper_reads_the_local_assignments_inside_the_pass()
    {
        var ticket = Ticket();
        var rig = Peer("test-reread");
        var reads = 0;
        var local = new Settings.Assignment(ticket, "Repo", "D:\\Repo", "Claude", DateTime.UtcNow, Worktree: true) { Cli = 77, CliSession = "s77" };
        new MeshLeases.Keeper(nudge: (_, _) => true).Pass(rig, () => { reads++; return [local]; }, "test");
        Assert.That(reads, Is.EqualTo(1));
        Assert.That(rig.Holder(ticket)?.Machine, Is.EqualTo("test-reread"), "a local claim the mesh didn't have is claimed there");
    }

    [Test]
    public void A_daemon_restarted_mid_outage_still_marks_the_recovery()
    {
        var file = Path.Combine(Path.GetTempPath(), "mesh-outage-" + Guid.NewGuid().ToString("N") + ".flag");
        try
        {
            var unreachable = new MeshClaims(config with { ConnectionString = "Server=tcp:192.0.2.1,1433;Connect Timeout=3;Encrypt=False" }, 10, 30, 3);
            new MeshLeases.Keeper(nudge: (_, _) => true, outageFile: file).Pass(unreachable, [], "test");
            Assert.That(File.Exists(file), Is.True, "the outage is marked on disk");
            var restarted = new MeshLeases.Keeper(nudge: (_, _) => true, outageFile: file);
            var lines = restarted.Pass(Peer("test-outage"), [], "test");
            Assert.That(lines, Has.Some.Matches<(bool Warn, string Line)>(l => l.Line.Contains("recovered_at set")));
            Assert.That(File.Exists(file), Is.False);
        }
        finally { File.Delete(file); }
    }

    [Test]
    public void A_claim_refused_for_an_unreachable_database_says_so()
    {
        var unreachable = new MeshClaims(config with { ConnectionString = "Server=tcp:192.0.2.1,1433;Connect Timeout=3;Encrypt=False" }, 10, 30, 3);
        var why = MeshLeases.Claim(unreachable, Ticket(), "Repo", 1, "s1", null);
        Assert.That(why, Is.Not.Null);
        Assert.That(MeshLeases.IsUnreachable(why!), Is.True);
        Assert.That(MeshLeases.IsUnreachable("T-1 is claimed on LAPTOP"), Is.False);
    }
}
