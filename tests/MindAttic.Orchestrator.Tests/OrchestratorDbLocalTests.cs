using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// M.ORCH-T2975: the volatile rows (<see cref="OrchestratorDb.Local"/>) live in the untracked <c>orchestrator.local.db</c>
/// beside the database, so their writes leave the committed file alone; rows an older install left in the committed file move
/// over on first use, the newer copy kept. M.ORCH-T3037: the hooks' own rows too, which the hooks open the local file for, and
/// a row an older hook still writes to the committed file moves over at the next look.
/// </summary>
public sealed class OrchestratorDbLocalTests
{
    private string dir = "";
    private OrchestratorDb db = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-local-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        db = new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private static long Count(OrchestratorDb file, string name)
    {
        using var connection = file.Open();
        return Convert.ToInt64(Sql.Scalar(connection, null, "SELECT COUNT(*) FROM state WHERE name = @name;", ("@name", name)));
    }

    private static void Put(OrchestratorDb file, string name, string value, double at)
    {
        using var connection = file.Open();
        Sql.Run(connection, null, "INSERT OR REPLACE INTO state (name, value, written_at) VALUES (@name, @value, @at);",
            ("@name", name), ("@value", value), ("@at", at));
    }

    [Test]
    public void The_local_file_sits_beside_the_database_and_is_ignored_by_git()
    {
        Assert.That(db.LocalPath, Is.EqualTo(Path.Combine(dir, "orchestrator.local.db")));
        var root = TestContext.CurrentContext.TestDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, ".gitignore"))) root = Path.GetDirectoryName(root);
        Assume.That(root, Is.Not.Null);
        Assert.That(File.ReadAllLines(Path.Combine(root!, ".gitignore")), Does.Contain("data/*.local.db"));
    }

    [Test]
    public void A_local_row_is_written_to_the_local_file_and_never_the_database()
    {
        db.SaveState(Health.DaemonTick.StateName, "{\"n\":1}");

        Assert.That(db.LoadState(Health.DaemonTick.StateName)?.Value, Is.EqualTo("{\"n\":1}"));
        Assert.That(Count(db, Health.DaemonTick.StateName), Is.EqualTo(0));
        Assert.That(Count(new OrchestratorDb(db.LocalPath), Health.DaemonTick.StateName), Is.EqualTo(1));

        db.DeleteState(Health.DaemonTick.StateName);
        Assert.That(db.LoadState(Health.DaemonTick.StateName), Is.Null);
    }

    [Test]
    public void A_row_the_hooks_read_is_written_to_the_local_file()
    {
        db.SaveState(Budget.RateLimitStatusWriter.StateName, "{}");

        Assert.That(Count(db, Budget.RateLimitStatusWriter.StateName), Is.EqualTo(0));
        Assert.That(Count(new OrchestratorDb(db.LocalPath), Budget.RateLimitStatusWriter.StateName), Is.EqualTo(1));
    }

    [Test]
    public void A_row_an_older_hook_writes_to_the_database_moves_over_at_the_next_look()
    {
        var every = OrchestratorDb.LocalMoveEvery;
        try
        {
            OrchestratorDb.LocalMoveEvery = TimeSpan.Zero;
            db.SaveState(Setup.AgentGate.StopLatchStateName, "\"first\"");
            Put(db, Setup.AgentGate.StopLatchStateName, "\"older-hook\"", (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds + 60);
            Assert.That(db.LoadState(Setup.AgentGate.StopLatchStateName)?.Value, Is.EqualTo("\"older-hook\""));
            Assert.That(Count(db, Setup.AgentGate.StopLatchStateName), Is.EqualTo(0));
        }
        finally { OrchestratorDb.LocalMoveEvery = every; }
    }

    [Test]
    public void Rows_an_older_install_left_in_the_database_move_to_the_local_file_keeping_the_newer()
    {
        Put(db, Sessions.CliRoster.StateName, "\"old-db\"", 100);
        Put(db, Mesh.MeshUiReplica.StateName, "\"db\"", 100);
        Put(db, Daemon.AllocateHoldsName, "\"hooks\"", 100);
        Put(db, OrchestratorHistory.GateLogImportedName, "\"imported\"", 100);
        Put(new OrchestratorDb(db.LocalPath), Sessions.CliRoster.StateName, "\"newer-local\"", 200);

        Assert.That(db.LoadState(Mesh.MeshUiReplica.StateName)?.Value, Is.EqualTo("\"db\""));
        Assert.That(db.LoadState(Sessions.CliRoster.StateName)?.Value, Is.EqualTo("\"newer-local\""));
        Assert.That(Count(db, Mesh.MeshUiReplica.StateName), Is.EqualTo(0));
        Assert.That(Count(db, Sessions.CliRoster.StateName), Is.EqualTo(0));
        Assert.That(db.LoadState(Daemon.AllocateHoldsName)?.Value, Is.EqualTo("\"hooks\""));
        Assert.That(Count(db, Daemon.AllocateHoldsName), Is.EqualTo(0), "a row the hooks read moves too");
        Assert.That(Count(db, OrchestratorHistory.GateLogImportedName), Is.EqualTo(1), "the gate log's import mark stays beside gate_events");
    }

    [Test]
    public void Every_local_row_is_volatile_and_the_hooks_rows_are_local()
    {
        Assert.That(OrchestratorDb.Volatile, Is.SupersetOf(OrchestratorDb.Local));
        string[] hooks = [Budget.RateLimitStatusWriter.StateName, Budget.ClaudeAccount.StateName, Budget.ReportedUsage.StateName,
            Billing.BillingModeFile.StateName, Setup.AgentGate.StopLatchStateName, Setup.AgentGate.ApiKeySetAsideStateName,
            Daemon.AllocateHoldsName, Daemon.StaleTicketsName];
        Assert.That(OrchestratorDb.Local, Is.SupersetOf(hooks));
        Assert.That(OrchestratorDb.Local, Does.Not.Contain(OrchestratorHistory.GateLogImportedName));
    }

    [Test]
    public void The_hooks_open_the_local_file_for_every_local_row()
    {
        var python = Setup.AgentGate.WorkspacePython;
        Assert.That(python, Does.Contain("ORCH_LOCAL_DB = os.path.splitext(ORCH_DB)[0] + \".local.db\""));
        foreach (var name in OrchestratorDb.Local) Assert.That(python, Does.Contain("\"" + name + "\""), name);
        Assert.That(python, Does.Contain("path=state_db(name)"));
    }
}
