using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>POST /mesh/store-cutover</c> and <c>GET /mesh/store-status</c> (M.ORCH-T3299): a peer's token or the owner's interact
/// token runs <c>orchestrator db cutover --yes</c> or bare <c>orchestrator db</c> there and gets its exit code and output; a member's
/// is 403 and nothing runs.</summary>
public sealed partial class GatewayTests
{
    [Test]
    public void The_store_routes_run_only_these_exact_argument_arrays()
    {
        Assert.That(TicketsRunner.StoreCutoverArguments, Is.EqualTo(new[] { "db", "cutover", "--yes" }));
        Assert.That(TicketsRunner.StoreStatusArguments, Is.EqualTo(new[] { "db" }));
    }

    [Test]
    public async Task A_peers_token_runs_the_cutover_for_its_timeout_and_gets_the_remote_exit_code_and_report()
    {
        var ran = new List<TimeSpan>();
        await using var gateway = await StartStoreGateway(t => { ran.Add(t); return (1, "Store cutover on omni: rolled back\n"); }, () => (0, "SQLite"));
        using var http = MirrorCheckHttp(gateway, Owner, GatewayScopes.Peer, Omni);

        var response = await http.PostAsync("/mesh/store-cutover?timeout=1200", null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(doc.RootElement.GetProperty("exitCode").GetInt32(), Is.EqualTo(1));
        Assert.That(doc.RootElement.GetProperty("output").GetString(), Does.Contain("rolled back"));
        Assert.That(ran, Is.EqualTo(new[] { TimeSpan.FromSeconds(1200) }));

        await http.PostAsync("/mesh/store-cutover?timeout=5", null);
        Assert.That(ran[^1], Is.EqualTo(TimeSpan.FromSeconds(GatewayApp.StoreCutoverLeast)), "held to the least");
    }

    [Test]
    public async Task Store_status_runs_bare_db_for_a_peer_and_the_owner()
    {
        var reads = 0;
        await using var gateway = await StartStoreGateway(_ => throw new AssertionException("no cutover"), () => { reads++; return (0, "SQL Server: mindattic-01/MindAttic.Orchestrator.omni"); });
        foreach (var scope in new[] { GatewayScopes.Peer, GatewayScopes.Interact })
        {
            using var http = MirrorCheckHttp(gateway, Owner, scope, scope == GatewayScopes.Peer ? Omni : null);
            var response = await http.GetAsync("/mesh/store-status");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), scope);
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("MindAttic.Orchestrator.omni"));
        }
        Assert.That(reads, Is.EqualTo(2));
    }

    [Test]
    public async Task A_members_token_may_not_cut_over_or_read_the_store()
    {
        var ran = 0;
        await using var gateway = await StartStoreGateway(_ => { ran++; return (0, ""); }, () => { ran++; return (0, ""); });
        using (var member = MirrorCheckHttp(gateway, Member, GatewayScopes.Interact))
        {
            Assert.That((await member.PostAsync("/mesh/store-cutover?timeout=900", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await member.GetAsync("/mesh/store-status")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }
        using (var none = gateway.App.GetTestServer().CreateClient())
            Assert.That((await none.PostAsync("/mesh/store-cutover", null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(ran, Is.Zero);
    }

    private static async Task<MirrorCheckGateway> StartStoreGateway(Func<TimeSpan, (int, string)> cutover, Func<(int, string)> status)
    {
        var services = new GatewayServices
        {
            Options = new GatewayOptions { Owner = Owner },
            Tokens = new GatewayTokens(SigningKey),
            OwnerKey = OwnerKey,
            Grants = new OwnerOnlyGrants(Owner),
            Sessions = new FixedSessions(),
            Pipes = new NamedPipeConnector(),
            Log = new GatewayLog(null),
            Audit = NoAudit.Instance,
            AuditInterval = TimeSpan.FromSeconds(10),
            Broadcast = new FixedBroadcast(new TermBroadcastSettings { ShareAll = true }),
            Watchers = new WatcherBoard(null, null),
            PeerKeys = new LivePeer(Omni),
            MeshJoin = NoMeshJoin.Instance,
            StoreCutover = (t, _) => Task.FromResult(cutover(t)),
            StoreStatus = _ => Task.FromResult(status()),
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}

/// <summary><see cref="StoreCutover"/> (M.ORCH-T3299): the row-count comparison, the rollback decision and the report's redaction.</summary>
public sealed class StoreCutoverTests
{
    private static readonly Dictionary<string, long> Counts = new() { ["settings"] = 3, ["claims"] = 120, ["pace_ledger"] = 40 };

    [Test]
    public void Matching_counts_move_the_store_restart_and_read_back_without_a_rollback()
    {
        var steps = new FakeSteps(Counts, new Dictionary<string, long>(Counts));

        var report = StoreCutover.Run(steps);

        Assert.That(report.Ok, Is.True, report.Format([]));
        Assert.That(steps.Calls, Is.EqualTo(new[] { "target", "snapshot", "backup", "stop", "back", "migrate", "snapshot", "restart", "readback" }));
        Assert.That(report.Mismatches, Is.Empty);
    }

    [Test]
    public void A_table_whose_count_moved_rolls_back_names_it_and_still_restarts()
    {
        var after = new Dictionary<string, long>(Counts) { ["claims"] = 119 };
        var steps = new FakeSteps(Counts, after);

        var report = StoreCutover.Run(steps);

        Assert.That(report.Ok, Is.False);
        Assert.That(report.RolledBack, Is.True);
        Assert.That(report.Mismatches, Is.EqualTo(new[] { ("claims", 120L, 119L) }));
        Assert.That(steps.Calls, Is.EqualTo(new[] { "target", "snapshot", "backup", "stop", "back", "migrate", "snapshot", "rollback", "restart" }));
        Assert.That(report.Format([]), Does.Contain("claims (120 -> 119)").And.Contain("rolled back"));
    }

    [Test]
    public void A_failed_migrate_rolls_back_and_a_refused_target_touches_nothing()
    {
        var failing = new FakeSteps(Counts, Counts) { FailMigrate = true };
        Assert.That(StoreCutover.Run(failing).RolledBack, Is.True);
        Assert.That(failing.Calls, Does.Contain("rollback").And.Contain("restart").And.Not.Contain("readback"));

        var refused = new FakeSteps(Counts, Counts) { Refuse = "run orchestrator db host-store --machine omni" };
        var report = StoreCutover.Run(refused);
        Assert.That(refused.Calls, Is.EqualTo(new[] { "target" }));
        Assert.That(report.Format([]), Does.Contain("db host-store --machine omni"));
    }

    [Test]
    public void Mismatches_count_a_table_missing_on_either_side_as_zero_rows()
    {
        var before = new Dictionary<string, long> { ["a"] = 1, ["b"] = 2 };
        var after = new Dictionary<string, long> { ["a"] = 1, ["c"] = 4 };
        Assert.That(StoreCutover.Mismatches(before, after), Is.EquivalentTo(new[] { ("b", 2L, 0L), ("c", 0L, 4L) }));
        Assert.That(StoreCutover.Authoritative([("settings", 5L, 5L), ("claims", null, 7L), ("pace", 9L, 0L)]),
            Is.EquivalentTo(new Dictionary<string, long> { ["settings"] = 5, ["claims"] = 7, ["pace"] = 9 }));
    }

    [Test]
    public void The_report_never_shows_a_password()
    {
        const string secret = "S3cret-Pa55";
        var steps = new FakeSteps(Counts, Counts) { Refuse = $"Login failed: Server=mindattic-01;User ID=mesh_omni;Password={secret}" };

        var text = StoreCutover.Run(steps).Format([secret]);

        Assert.That(text, Does.Not.Contain(secret));
        Assert.That(text, Does.Contain("Password=***"));
    }

    private sealed class FakeSteps(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after) : IStoreCutoverSteps
    {
        public List<string> Calls { get; } = [];
        public string? Refuse { get; init; }
        public bool FailMigrate { get; init; }
        private int snapshots;

        public string? CheckTarget() { Calls.Add("target"); return Refuse; }
        public StoreSnapshot Snapshot()
        {
            Calls.Add("snapshot");
            return snapshots++ == 0 ? new("SQL Server: localhost/MindAttic.Orchestrator", "Server=localhost", "{}", before) : new("SQL Server: mindattic-01/MindAttic.Orchestrator.omni", "x", "{}", after);
        }
        public string Backup(StoreSnapshot b) { Calls.Add("backup"); return @"R:\Backups\Databases\MindAttic.Orchestrator_Local_omni_20261206.bak"; }
        public bool Stop() { Calls.Add("stop"); return true; }
        public void Back() => Calls.Add("back");
        public void Migrate() { Calls.Add("migrate"); if (FailMigrate) throw new InvalidOperationException("the copy failed"); }
        public void RollBack(StoreSnapshot b) => Calls.Add("rollback");
        public string Restart(bool dashboard) { Calls.Add("restart"); return "started the daemon"; }
        public IReadOnlyList<string> ReadBack() { Calls.Add("readback"); return []; }
    }
}
