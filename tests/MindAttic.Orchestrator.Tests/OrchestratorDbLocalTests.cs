using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// M.ORCH-T2975: the volatile rows (<see cref="OrchestratorDb.Local"/>) live in the untracked <c>orchestrator.local.db</c>
/// beside the database, so their writes leave the committed file alone; rows an older install left in the committed file move
/// over on first use, the newer copy kept. M.ORCH-T3037: the hooks' own rows too, which the hooks open the local file for, and
/// a row an older hook still writes to the committed file moves over at the next look. M.ORCH-T3039: the tables only this
/// machine writes (<see cref="OrchestratorDb.LocalTables"/>) and the gate log's import mark too, hooks and readers together.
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
        Assert.That(db.LoadState(OrchestratorHistory.GateLogImportedName)?.Value, Is.EqualTo("\"imported\""));
        Assert.That(Count(db, OrchestratorHistory.GateLogImportedName), Is.EqualTo(0), "the gate log's import mark moves with gate_events");
    }

    [Test]
    public void Every_local_row_is_volatile_and_the_hooks_rows_are_local()
    {
        Assert.That(OrchestratorDb.Volatile, Is.SupersetOf(OrchestratorDb.Local));
        string[] hooks = [Budget.RateLimitStatusWriter.StateName, Budget.ClaudeAccount.StateName, Budget.ReportedUsage.StateName,
            Billing.BillingModeFile.StateName, Setup.AgentGate.StopLatchStateName, Setup.AgentGate.ApiKeySetAsideStateName,
            Daemon.AllocateHoldsName, Daemon.StaleTicketsName];
        Assert.That(OrchestratorDb.Local, Is.SupersetOf(hooks));
        Assert.That(OrchestratorDb.Local, Does.Contain(OrchestratorHistory.GateLogImportedName));
    }

    [Test]
    public void The_hooks_open_the_local_file_for_every_local_row()
    {
        var python = Setup.AgentGate.WorkspacePython;
        Assert.That(python, Does.Contain("ORCH_LOCAL_DB = os.path.splitext(ORCH_DB)[0] + \".local.db\""));
        foreach (var name in OrchestratorDb.Local) Assert.That(python, Does.Contain("\"" + name + "\""), name);
        Assert.That(python, Does.Contain("path=state_db(name)"));
    }

    private static long Rows(OrchestratorDb file, string table)
    {
        using var connection = file.Open();
        return Convert.ToInt64(Sql.Scalar(connection, null, $"SELECT COUNT(*) FROM {table};"));
    }

    private static void Run(OrchestratorDb file, string sql)
    {
        using var connection = file.Open();
        Sql.Run(connection, null, sql);
    }

    /// <summary>What an older hook leaves in the committed file, a row in every local table, with an older or newer copy of
    /// some already in the local file.</summary>
    private void OlderHookRows()
    {
        Run(db, "INSERT INTO leases (name, holder, pid, started, taken_at) VALUES ('heavy-1', 'old-hook', 7, NULL, 300), ('heavy-2', 'stale', 8, NULL, 100);" +
            "INSERT INTO gate_events (at, decision, held, tool, percent, account) VALUES ('2026-12-05T01:00:00Z', 'held', 2, 'Read', 50, 'a'), ('2026-12-05T01:00:01Z', 'refused', 0, 'Agent', NULL, NULL);" +
            "INSERT INTO subagent_slots (cli, gate_pid, taken_ns, touched_at) VALUES ('11', 99, 5, 300);" +
            "INSERT INTO subagent_wants (cli, gate_pid, touched_at) VALUES ('11', 99, 300);" +
            "INSERT INTO cli_marks (kind, pid, value, written_at, since) VALUES ('allocate', 11, 'old-hook', 300, 250);" +
            "INSERT INTO session_states (session_id, value, written_at) VALUES ('s1', '\"old-hook\"', 300), ('s2', '\"stale\"', 100);");
        Run(new OrchestratorDb(db.LocalPath),
            "INSERT INTO leases (name, holder, pid, started, taken_at) VALUES ('heavy-1', 'local', 1, NULL, 200), ('heavy-2', 'newer-local', 2, NULL, 200);" +
            "INSERT INTO gate_events (at, decision, held, tool, percent, account) VALUES ('2026-12-05T00:59:00Z', 'held', 1, 'Read', NULL, NULL);" +
            "INSERT INTO cli_marks (kind, pid, value, written_at, since) VALUES ('allocate', 11, 'local', 200, 150);" +
            "INSERT INTO session_states (session_id, value, written_at) VALUES ('s2', '\"newer-local\"', 200);");
    }

    [Test]
    public void Every_local_table_an_older_hook_writes_to_the_database_moves_over_keeping_the_newer_row_and_each_event_once()
    {
        OlderHookRows();
        var local = db.LocalStore;

        foreach (var table in OrchestratorDb.LocalTables) Assert.That(Rows(db, table), Is.EqualTo(0), table + " left in the committed file");
        using var connection = local.Open();
        Assert.That(Sql.Read(connection, null, "SELECT name, holder FROM leases ORDER BY name;", r => (r.GetString(0), r.GetString(1))),
            Is.EqualTo(new[] { ("heavy-1", "old-hook"), ("heavy-2", "newer-local") }));
        Assert.That(Sql.Read(connection, null, "SELECT decision FROM gate_events ORDER BY at;", r => r.GetString(0)), Is.EqualTo(new[] { "held", "held", "refused" }));
        Assert.That(Rows(local, "subagent_slots"), Is.EqualTo(1));
        Assert.That(Rows(local, "subagent_wants"), Is.EqualTo(1));
        Assert.That(Sql.Read(connection, null, "SELECT value, since FROM cli_marks;", r => (r.GetString(0), Sql.Real(r, 1))).Single(),
            Is.EqualTo(("old-hook", 150.0)), "the newer mark, still from when it first turned on");
        Assert.That(Sql.Read(connection, null, "SELECT session_id, value FROM session_states ORDER BY session_id;", r => (r.GetString(0), r.GetString(1))),
            Is.EqualTo(new[] { ("s1", "\"old-hook\""), ("s2", "\"newer-local\"") }));
    }

    [Test]
    public void Moving_again_copies_nothing_twice()
    {
        var every = OrchestratorDb.LocalMoveEvery;
        try
        {
            OrchestratorDb.LocalMoveEvery = TimeSpan.Zero;
            OlderHookRows();
            _ = db.LocalStore;
            _ = db.LocalStore;
            Run(db, "INSERT INTO gate_events (at, decision, held) VALUES ('2026-12-05T02:00:00Z', 'held', 1);");
            var local = db.LocalStore;
            _ = db.LocalStore;
            Assert.That(Rows(local, "gate_events"), Is.EqualTo(4), "three moved once, then the one written since");
            Assert.That(Rows(local, "leases"), Is.EqualTo(2));
            Assert.That(Rows(db, "gate_events"), Is.EqualTo(0));
        }
        finally { OrchestratorDb.LocalMoveEvery = every; }
    }

    [Test]
    public void A_local_file_deleted_takes_what_the_hooks_wrote_meanwhile_at_the_next_use()
    {
        db.LocalStore.Open().Dispose();
        File.Delete(db.LocalPath);
        Run(db, "INSERT INTO session_states (session_id, value, written_at) VALUES ('s9', '{}', 1);");

        Assert.That(Rows(db.LocalStore, "session_states"), Is.EqualTo(1));
        Assert.That(Rows(db, "session_states"), Is.EqualTo(0));
    }

    [Test]
    public void The_readers_write_their_tables_to_the_local_file_and_never_the_database()
    {
        using (var lease = new Scheduling.DispatchLease(dir, "dispatch.lock", db))
        {
            Assert.That(lease.TryAcquire(), Is.True);
            Assert.That(Rows(db.LocalStore, "leases"), Is.EqualTo(1));
        }
        db.AddGateEvents([(new Budget.GateEvent(DateTime.UtcNow, "held", 2, "Read", null), 40.0)]);
        Assert.That(db.LoadGateEvents(DateTime.UtcNow.AddMinutes(-1)), Has.Count.EqualTo(1));
        Assert.That(Rows(db.LocalStore, "gate_events"), Is.EqualTo(1));

        foreach (var table in OrchestratorDb.LocalTables) Assert.That(Rows(db, table), Is.EqualTo(0), table);
    }

    [Test]
    public void The_hooks_open_the_local_file_for_every_local_table()
    {
        var python = Setup.AgentGate.WorkspacePython;
        foreach (var table in OrchestratorDb.LocalTables) Assert.That(python, Does.Contain("\"" + table + "\""), table);
        Assert.That(python, Does.Contain("return ORCH_LOCAL_DB if os.path.isfile(ORCH_LOCAL_DB) else ORCH_DB"), "the database until the orchestrator made the local file");
        Assert.That(python, Does.Contain("state_tx(table=\"cli_marks\", path=local_db())"));
        Assert.That(python, Does.Contain("db_connect(2, path)"), "the gate's events");
        Assert.That(Setup.HeavyGate.Python, Does.Contain("db_connect(2, path, isolation_level=None)"), "the heavy leases");
        Assert.That(Setup.HeavyGate.Python, Does.Not.Contain("ORCH_DB"));
    }
}
