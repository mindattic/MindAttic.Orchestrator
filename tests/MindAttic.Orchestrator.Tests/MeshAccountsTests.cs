using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2812: a login's roster reading crosses the mesh through <c>mesh_accounts</c>, so every node's dashboard shows the
/// same bars for it. Two nodes, each with its own orchestrator.db, on one throwaway MindAttic.Mesh.Test.&lt;guid&gt; database.</summary>
[Category("Mesh")]
public sealed class MeshAccountsTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WeekReset = Now.AddDays(3);
    private static readonly DateTime FiveReset = Now.AddHours(2);

    private readonly TempDirs temps = new();
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        MeshTestDb.Drop(config, database);
        temps.DeleteAll();
    }

    /// <summary>One node: its own orchestrator.db and its own Claude home, signed in to account <c>u1/org</c>.</summary>
    private sealed class Node
    {
        public required OrchestratorDb Db { get; init; }
        public required ClaudeAccount Account { get; init; }

        public void Observe(double five, double week, DateTime at)
        {
            var signIn = Account.Read(at)!;
            AccountRoster.Observe(Db, signIn, Account.Profile, new ReportedUsage(new ReportedWindow(five, FiveReset), new ReportedWindow(week, WeekReset), at), at);
        }
    }

    private Node NewNode()
    {
        var dir = temps.New();
        var path = Path.Combine(dir, ".claude.json");
        File.WriteAllText(path, """{"oauthAccount":{"accountUuid":"u1","organizationUuid":"org","emailAddress":"a@x.com","organizationName":"MindAttic","organizationType":"claude_team"}}""");
        File.SetLastWriteTimeUtc(path, Now.AddHours(-1));
        return new Node
        {
            Db = new OrchestratorDb(Path.Combine(dir, "repo", "data", "orchestrator.db")),
            Account = new ClaudeAccount { ConfigPath = path, StatePath = Path.Combine(dir, "session-context", ClaudeAccount.FileName) },
        };
    }

    [Test]
    public void A_reading_one_node_observes_is_what_another_node_loads_for_the_account()
    {
        var alpha = NewNode();
        var beta = NewNode();
        beta.Observe(10, 20, Now.AddMinutes(-30));
        alpha.Observe(40, 55, Now);

        // Each node publishes its own roster; neither overwrites the other's row.
        Assert.That(new MeshAccounts(config!).Publish(AccountRoster.Load(alpha.Db)), Is.True);
        Assert.That(new MeshAccounts(config! with { Machine = "beta" }).Publish(AccountRoster.Load(beta.Db)), Is.True);
        var shared = new MeshAccounts(config! with { Machine = "beta" }).Read();
        Assert.That(shared.Select(r => r.Machine).Order(), Is.EqualTo(new[] { "alpha", "beta" }));

        var onBeta = AccountRoster.Load(beta.Db, "u1/org", shared.Select(r => r.Reading)).Single(r => r.Account == "u1/org");
        Assert.That(onBeta.FiveHourPercent, Is.EqualTo(40));
        Assert.That(onBeta.WeekPercent, Is.EqualTo(55));
        Assert.That(onBeta.ReadUtc, Is.EqualTo(Now));
        Assert.That(onBeta.Email, Is.EqualTo("a@x.com"));

        // Alpha's own newer row stays its own: beta's older reading never wins.
        var onAlpha = AccountRoster.Load(alpha.Db, "u1/org", shared.Select(r => r.Reading)).Single(r => r.Account == "u1/org");
        Assert.That(onAlpha.WeekPercent, Is.EqualTo(55));
        // Beta's local roster itself is untouched.
        Assert.That(AccountRoster.Load(beta.Db).Single().WeekPercent, Is.EqualTo(20));
    }

    [Test]
    public void Merge_takes_the_newest_reading_and_leaves_unknown_accounts_out()
    {
        var local = new[] { new AccountRow { Account = "a", Email = "a@x.com", Plan = "Max", WeekPercent = 5, ReadUtc = Now.AddHours(-1) } };
        var shared = new[]
        {
            new AccountRow { Account = "a", WeekPercent = 30, ReadUtc = Now.AddMinutes(-10) },
            new AccountRow { Account = "other", Email = "A@X.com", WeekPercent = 31, ReadUtc = Now },
            new AccountRow { Account = "b", WeekPercent = 99, ReadUtc = Now },
        };
        var merged = AccountRoster.Merge(local, shared);
        Assert.That(merged.Select(r => (r.Account, r.WeekPercent, r.Plan)), Is.EqualTo(new[] { ("a", (double?)31, (string?)"Max") }));
    }

    [Test]
    public void Schema_version_gates_the_table_and_the_owner_trigger_guards_it()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshAccounts.SchemaVersion));
        Assert.That(MeshSchema.Script, Does.Contain("dbo.mesh_accounts").And.Contain("PK_mesh_accounts PRIMARY KEY (machine, account)"));
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_accounts_owner ON dbo.mesh_accounts AFTER INSERT, UPDATE, DELETE"));
    }
}
