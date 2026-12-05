using System.Diagnostics;
using System.Text.Json;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The orchestrator's settings and state in data/orchestrator.db (M.ORCH-T524), where they were JSON files: writers
/// at once never dropping each other's change, no .lock files, a hook reading the
/// tables mid-write, and every process (a worktree's too) on the main checkout's database. Each test has its own scratch
/// database (<see cref="OrchestratorDbPerTestAttribute"/>).</summary>
public sealed class JsonStoreTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Path.Combine(Path.GetTempPath(), "orch-store-" + Guid.NewGuid().ToString("N"), "nested");

    [TearDown]
    public void TearDown()
    {
        var top = Path.GetDirectoryName(dir)!;
        if (Directory.Exists(top)) Directory.Delete(top, recursive: true);
    }

    private static List<string> Rows(OrchestratorDb db, string sql)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var r = command.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }

    [Test]
    public void The_store_is_the_scratch_database_and_nothing_is_written_beside_it()
    {
        var store = new JsonStore(dir);
        Assert.That(store.Db.Path, Is.EqualTo(Path.GetFullPath(Environment.GetEnvironmentVariable(OrchestratorDb.EnvVar)!)));
        store.SaveSettings(new OrchestratorSettings { MaxConcurrentSessions = 3 });
        store.UpdateAssignments(all => all.Add(new Assignment("X-T1", "X", @"D:\W\X", "Claude", DateTime.UtcNow, true)));
        Assert.That(Directory.Exists(dir), Is.False, "no JSON, temp or .lock file in the old folder");
        Assert.That(store.LoadSettings().MaxConcurrentSessions, Is.EqualTo(3));
    }

    [Test]
    public void One_bad_settings_row_says_the_settings_were_not_read()
    {
        // M.ORCH-T720: LoadSettings' defaults ran the daemon's tick on nothing anyone set; TryLoadSettings says so.
        var store = new JsonStore(dir);
        store.SaveSettings(new OrchestratorSettings { MaxConcurrentSessions = 3 });
        Assert.That(store.TryLoadSettings(out var read) && read.MaxConcurrentSessions == 3, Is.True);
        StoreFaults.GarbleSetting(store, "MaxConcurrentSessions", "\"three\"");
        Assert.That(store.TryLoadSettings(out var bad), Is.False);
        Assert.That(bad.MaxConcurrentSessions, Is.EqualTo(new OrchestratorSettings().MaxConcurrentSessions), "defaults, to be skipped");
    }

    [Test]
    public void Writers_at_once_never_drop_each_others_change_and_no_lock_file_is_left()
    {
        // A dashboard's Dispatch and the daemon's allocate each loaded, changed and saved: one dropped the other's (M.ORCH-T119).
        // Each change is one write transaction now: the 24 writers queue on SQLite's lock, every one's row survives.
        Parallel.For(0, 24, i => new JsonStore(dir).UpdateAssignments(all =>
            all.Add(new Assignment($"X-T{i}", "X", @"D:\W\X", "Claude", DateTime.UtcNow, true))));
        Assert.That(new JsonStore(dir).LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(Enumerable.Range(0, 24).Select(i => $"X-T{i}")));

        Parallel.For(0, 24, i => new JsonStore(dir).Update<List<int>>("counter", all => all.Add(i)));
        Assert.That(new JsonStore(dir).Load<List<int>>("counter"), Is.EquivalentTo(Enumerable.Range(0, 24)));

        Parallel.For(0, 40, i => new JsonStore(dir).SaveSettings(new OrchestratorSettings { MaxConcurrentSessions = 1 + i % 5 }));
        Assert.That(new JsonStore(dir).LoadSettings().MaxConcurrentSessions, Is.InRange(1, 5), "always one whole save, never a torn mix");
        Assert.That(Directory.Exists(dir) ? Directory.GetFiles(dir) : [], Is.Empty, "no .lock or temp file");
    }

    [Test]
    public void Writers_in_other_processes_at_once_never_drop_each_others_change()
    {
        // The daemon, a dashboard and the CLI are separate processes: SQLite's file lock, not anything in this one, keeps them apart.
        var db = Environment.GetEnvironmentVariable(OrchestratorDb.EnvVar)!;
        new JsonStore(dir).SaveAssignments([]);
        var script = Path.Combine(Path.GetDirectoryName(db)!, "writer.py");
        System.IO.File.WriteAllText(script, """
            import json, sqlite3, sys
            for i in range(20):
                db = sqlite3.connect(sys.argv[1], timeout=30, isolation_level=None)
                db.execute("BEGIN IMMEDIATE")
                n = db.execute("SELECT IFNULL(MAX(position), -1) + 1 FROM assignments").fetchone()[0]
                db.execute("INSERT INTO assignments (position, ticket_id) VALUES (?, ?)", (n, sys.argv[2] + "-T" + str(i)))
                db.execute("COMMIT")
                db.close()
            """);
        var writers = new[] { "A", "B" }.Select(who =>
        {
            var psi = new ProcessStartInfo("python") { UseShellExecute = false };
            foreach (var a in new[] { "-I", script, db, who }) psi.ArgumentList.Add(a);
            return Process.Start(psi)!;
        }).ToList();
        for (var i = 0; i < 20; i++)
            new JsonStore(dir).UpdateAssignments(all => all.Add(new Assignment($"C-T{i}", "C", "", "Claude", DateTime.UtcNow, false)));
        foreach (var w in writers) Assert.That(w.WaitForExit(60_000) && w.ExitCode == 0, Is.True);
        var ids = new JsonStore(dir).LoadAssignments().Select(a => a.TicketId).ToList();
        Assert.That(ids, Has.Count.EqualTo(60));
        Assert.That(ids.Distinct().Count(), Is.EqualTo(60));
    }

    [Test]
    public void Settings_and_assignments_round_trip_and_nulls_are_left_out()
    {
        var store = new JsonStore(dir);
        var s = new OrchestratorSettings
        {
            RepoBudgetPercent = new() { ["Prose"] = 40 },
            Reservations = new() { ["X-T5"] = 2_000_000 },
            BlockedBy = new() { ["X-T2"] = ["X-T1"] },
            QuietHours = ["22:00-07:00"],
            PaceCurveK = 0.55,
            NotifyUrl = null,
        };
        store.SaveSettings(s);
        var back = store.LoadSettings();
        Assert.That(back.RepoBudgetPercent["Prose"], Is.EqualTo(40));
        Assert.That(back.Reservations["X-T5"], Is.EqualTo(2_000_000));
        Assert.That(back.BlockedBy["X-T2"], Is.EqualTo(new[] { "X-T1" }));
        Assert.That(back.QuietHours, Is.EqualTo(new[] { "22:00-07:00" }));
        Assert.That(back.PaceCurveK, Is.EqualTo(0.55));
        Assert.That(Rows(store.Db, "SELECT name FROM settings"), Does.Not.Contain("NotifyUrl"), "nulls omitted");

        var a = new Assignment("X-T1", "X", @"D:\W\X", "Claude", new DateTime(2026, 10, 15, 4, 0, 0, DateTimeKind.Utc), true)
            { Pilot = 7, PilotStartedUtc = new DateTime(2026, 10, 15, 4, 1, 0, DateTimeKind.Utc), Log = "x.log" };
        store.SaveAssignments([a]);
        Assert.That(store.LoadAssignments().Single(), Is.EqualTo(a));
        store.SaveAssignments([]);
        Assert.That(store.LoadAssignments(), Is.Empty);
    }

    [Test]
    public void The_dump_lists_settings_and_state_but_not_what_changes_every_tick()
    {
        var store = new JsonStore(dir);
        store.SaveSettings(new OrchestratorSettings { MaxConcurrentSessions = 6 });
        store.SaveLimits([]);
        var dump = System.IO.File.ReadAllText(store.Db.DumpPath);
        Assert.That(dump, Does.Contain("INSERT INTO settings (name, value) VALUES ('MaxConcurrentSessions', '6');"));
        Assert.That(dump, Does.Contain("INSERT INTO state (name, value) VALUES ('limits', '[]');"), "no write time: it changes with every save");

        store.Save(Daemon.AllocateHoldsName, new Daemon.AllocateHolds(false, [], ["X-T1"]));
        store.Save(Daemon.StaleTicketsName, new List<string> { "X-T2" });
        store.Save("dashboard-seen", new Dictionary<string, DateTime> { ["LastSeenUtc"] = DateTime.UtcNow });
        Assert.That(System.IO.File.ReadAllText(store.Db.DumpPath), Is.EqualTo(dump), "rewritten every tick: in the .db, not the dump");
        Assert.That(store.Load<List<string>>(Daemon.StaleTicketsName), Is.EqualTo(new[] { "X-T2" }));
    }

    [Test]
    public void The_lease_is_one_holders_at_a_time_and_names_it()
    {
        using var first = new MindAttic.Orchestrator.Scheduling.DispatchLease(dir);
        using var second = new MindAttic.Orchestrator.Scheduling.DispatchLease(dir);
        Assert.That((first.TryAcquire(), second.TryAcquire()), Is.EqualTo((true, false)));
        // M.ORCH-T526: a row of the database's leases names it, where the lock file held the pid.
        Assert.That(LeaseTests.HolderPid(first), Is.EqualTo(Environment.ProcessId));
        Assert.That(System.IO.File.Exists(first.Path), Is.False, "no lock file");
        first.Dispose();
        Assert.That(second.TryAcquire(), Is.True, "free once its holder lets go");
    }

    /// <summary>The hooks' own reading code (<see cref="AgentGate.WorkspacePython"/>), run on its own with Python's stdlib
    /// sqlite3: what it finds in the orchestrator's database, as JSON.</summary>
    private static string Hook(string body, IDictionary<string, string?> env, string? cwd = null)
    {
        var script = Path.Combine(Path.GetTempPath(), "orch-hook-" + Guid.NewGuid().ToString("N") + ".py");
        System.IO.File.WriteAllText(script, "import json, os, re, sys, time\nfrom pathlib import Path\n" + AgentGate.WorkspacePython + "\n" + body + "\n");
        try
        {
            var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (cwd is not null) psi.WorkingDirectory = cwd;
            psi.ArgumentList.Add("-I");
            psi.ArgumentList.Add(script);
            foreach (var (k, v) in env) { if (v is null) psi.Environment.Remove(k); else psi.Environment[k] = v; }
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            var error = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True);
            Assert.That(p.ExitCode, Is.EqualTo(0), error);
            return output.Trim();
        }
        finally { System.IO.File.Delete(script); }
    }

    [Test]
    public void A_hook_reads_the_tables_and_mid_write_sees_the_last_committed_values_without_waiting()
    {
        var store = new JsonStore(dir);
        store.SaveSettings(new OrchestratorSettings { ExemptCommands = ["/deploy"], AllocateSkip = ["Prose"] });
        store.SaveAssignments([new Assignment("X-T1", "X", "", "Claude", DateTime.UtcNow, false)]);
        store.Save(Daemon.AllocateHoldsName, new Daemon.AllocateHolds(true, [], []));
        var env = new Dictionary<string, string?> { ["APPDATA"] = dir };
        const string Read = """print(json.dumps([orch_settings().get("ExemptCommands"), orch_settings().get("AllocateSkip"), orch_assignments(), (orch_state("allocate-holds", 600) or {}).get("Quiet")]))""";
        Assert.That(Hook(Read, env), Is.EqualTo("""[["/deploy"], ["Prose"], ["X-T1"], true]"""));

        // A writer mid-transaction (the daemon saving settings): the hook reads what was committed, at once.
        using (var connection = store.Db.Open())
        using (var tx = connection.BeginTransaction(deferred: false))
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = "UPDATE settings SET value = '[\"/run\"]' WHERE name = 'ExemptCommands'; DELETE FROM assignments;";
                command.ExecuteNonQuery();
            }
            var clock = Stopwatch.StartNew();
            Assert.That(Hook(Read, env), Is.EqualTo("""[["/deploy"], ["Prose"], ["X-T1"], true]"""), "the committed values, never half a change");
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(4)), "a reader doesn't wait on the writer");
            tx.Commit();
        }
        Assert.That(Hook(Read, env), Is.EqualTo("""[["/run"], ["Prose"], [], true]"""), "and the change once it's committed");
    }

    [Test]
    public void A_hook_reads_state_only_while_fresh_and_old_files_until_they_are_read_in()
    {
        var store = new JsonStore(dir);
        var env = new Dictionary<string, string?> { ["APPDATA"] = Path.GetDirectoryName(Path.GetDirectoryName(dir)) };
        // Before any daemon read the files in: the hook reads the old files under %APPDATA%\MindAttic\MindAttic.Orchestrator.
        var live = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(dir))!, "MindAttic", "MindAttic.Orchestrator");
        Directory.CreateDirectory(live);
        System.IO.File.WriteAllText(Path.Combine(live, "settings.json"), """{ "KeepGoing": false }""");
        System.IO.File.WriteAllText(Path.Combine(live, "assignments.json"), """[ { "TicketId": "Y-T1" } ]""");
        const string Read = """print(json.dumps([orch_settings().get("KeepGoing"), orch_assignments(), orch_state("stale-tickets", 600)]))""";
        Assert.That(Hook(Read, env), Is.EqualTo("""[false, ["Y-T1"], null]"""));

        store.SaveSettings(new OrchestratorSettings { KeepGoing = true });
        store.SaveAssignments([]);
        store.Save(Daemon.StaleTicketsName, new List<string> { "Z-T1" });
        Assert.That(Hook(Read, env), Is.EqualTo("""[true, ["Y-T1"], ["Z-T1"]]"""), "the settings rows win; an empty table beside an unread file: the file");
        System.IO.File.Delete(Path.Combine(live, "assignments.json"));
        Assert.That(Hook(Read, env), Is.EqualTo("""[true, [], ["Z-T1"]]"""));

        using (var connection = store.Db.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE state SET written_at = written_at - 3600 WHERE name = 'stale-tickets';";
            command.ExecuteNonQuery();
        }
        Assert.That(Hook("""print(json.dumps(orch_state("stale-tickets", 600)))""", env), Is.EqualTo("null"), "left by a daemon that stopped");
    }

    [Test]
    public void A_worktree_process_uses_the_main_checkouts_database()
    {
        // Agents work in worktrees of MindAttic.Orchestrator: theirs would be a stale copy, so neither the store nor the hooks
        // ever look in the working folder. Only paths are worked out here: the real database is never opened.
        var scratch = Environment.GetEnvironmentVariable(OrchestratorDb.EnvVar);
        var worktree = Path.Combine(Path.GetDirectoryName(dir)!, "MindAttic.worktrees", "MindAttic.Orchestrator", "M.ORCH-T1");
        Directory.CreateDirectory(Path.Combine(worktree, "data"));
        var main = Path.Combine(MindAttic.Tickets.Workspace.DefaultRoot, "MindAttic.Orchestrator");
        var expected = Directory.Exists(main) ? Path.Combine(main, "data", "orchestrator.db") : Path.Combine(dir, "orchestrator.db");
        var before = Environment.CurrentDirectory;
        try
        {
            Environment.SetEnvironmentVariable(OrchestratorDb.EnvVar, null);
            Environment.CurrentDirectory = worktree;
            Assert.That(OrchestratorDb.StatePath(dir), Is.EqualTo(expected));
            Assert.That(new JsonStore(dir).Db.Path, Is.EqualTo(Path.GetFullPath(expected)));
            Assert.That(Path.GetFullPath(Hook("print(ORCH_DB)", new Dictionary<string, string?> { [OrchestratorDb.EnvVar] = null, ["APPDATA"] = Path.GetDirectoryName(dir) }, worktree)),
                Is.EqualTo(Directory.Exists(main) ? Path.GetFullPath(expected) : Path.Combine(Path.GetDirectoryName(dir)!, "MindAttic", "MindAttic.Orchestrator", "orchestrator.db")),
                "the hooks find the same one");
        }
        finally
        {
            Environment.CurrentDirectory = before;
            Environment.SetEnvironmentVariable(OrchestratorDb.EnvVar, scratch);
        }
        Assert.That(Hook("print(ORCH_DB)", new Dictionary<string, string?> { [OrchestratorDb.EnvVar] = scratch }), Is.EqualTo(scratch), "MINDATTIC_ORCHESTRATOR_DB overrides it");
    }
}
