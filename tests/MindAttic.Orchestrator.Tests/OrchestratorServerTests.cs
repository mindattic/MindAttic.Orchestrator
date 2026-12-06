using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The orchestrator's data on SQL Server (M.ORCH-T658): the same tables as SQLite's, a round trip through every store,
/// the hooks' copy kept in the file, and the move both ways with nothing lost. The round trips run against a throwaway database
/// on mindattic-01 made and dropped through <see cref="MeshTestDb"/> (M.ORCH-T3306: no longer this machine's localhost, which is
/// being retired, M.ORCH-T3203); without a mesh config, the admin entry or the server they're skipped.</summary>
[NonParallelizable]
public sealed class OrchestratorServerTests
{
    private readonly TempDirs temps = new();
    private MeshConfig? config;
    private string? database;

    [TearDown]
    public void TearDown()
    {
        temps.DeleteAll();
        var (made, name) = (config, database);
        (config, database) = (null, null);
        MeshTestDb.Drop(made, name);
    }

    [Test]
    public void The_server_keeps_every_column_of_SQLites_tables_in_the_same_order()
    {
        // The dump is SELECT * from either store, so a column added to SQLite needs adding to the server's schema too.
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        using var c = db.Open();
        foreach (var (table, columns, _) in OrchestratorServer.Tables)
        {
            var sqlite = Sql.Read(c, null, $"PRAGMA table_info({table});", r => r.GetString(1));
            var server = columns.Split(',').Select(d => Regex.Match(d.Trim(), "^\"?(\\w+)\"?").Groups[1].Value).ToList();
            Assert.That(server, Is.EqualTo(sqlite), table);
        }
        // Every table the dump lists is one the server keeps (M.ORCH-T670: members among them), so either store dumps it.
        var dumped = OrchestratorDb.Dump(c).Split('\n').Skip(1).Where(l => l.StartsWith("-- ", StringComparison.Ordinal)).Select(l => l[3..]).ToList();
        Assert.That(dumped, Does.Contain("members"));
        Assert.That(OrchestratorServer.Tables.Select(t => t.Table), Is.SupersetOf(dumped));
    }

    [Test]
    public void A_version_1_server_database_gets_the_members_table_and_keeps_its_rows()
    {
        // M.ORCH-T670: the live server was made at version 1, before members; its next open adds the table.
        var connection = Connection();
        using (var c = new OrchestratorServer(connection).Open())
        {
            Sql.Run(c, null, "INSERT INTO accounts (id, email) VALUES ('acct', 'a@example.com');");
            Sql.Run(c, null, "DROP TABLE members; ALTER TABLE assignments DROP COLUMN account; DELETE FROM schema_version; INSERT INTO schema_version (version) VALUES (1);");
        }
        // Another connection string to the same database: a process that hasn't checked its schema yet.
        var fresh = new SqlConnectionStringBuilder(connection) { ApplicationName = "MindAttic.Orchestrator.Test" }.ConnectionString;
        using (var c = new OrchestratorServer(fresh).Open())
        {
            Assert.That(Sql.Scalar(c, null, "SELECT MAX(version) FROM schema_version;"), Is.EqualTo(OrchestratorServer.SchemaVersion));
            Assert.That(Sql.Scalar(c, null, "SELECT COUNT(*) FROM members;"), Is.EqualTo(0));
            Assert.That(Sql.Scalar(c, null, "SELECT email FROM accounts;"), Is.EqualTo("a@example.com"));
            Assert.That(Sql.Scalar(c, null, "SELECT COL_LENGTH(N'assignments', N'account');"), Is.Not.Null.And.Not.EqualTo(DBNull.Value),
                "step 3 (M.ORCH-T668): the login each assignment was dispatched on");
        }
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db")) { TestServer = new OrchestratorServer(fresh) };
        MemberRoster.Add(db, "n@example.com", "N", "member", "premium", null, DateTime.UtcNow);
        Assert.That(MemberRoster.Load(db).Single().Email, Is.EqualTo("n@example.com"));
    }

    [Test]
    public void Every_store_reads_back_what_it_wrote_on_SQL_Server_and_the_hooks_copy_follows()
    {
        var (db, store) = Scratch();

        store.SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 7 });
        store.UpdateAssignments(a => a.Add(new Assignment("X-T1", "X", @"C:\x", "Claude", T(1), true) { Cli = 42 }));
        store.Save("reminders", new List<string> { "a" });
        db.AddUsageSamples([new UsageSample(T(1), 12.5, T(5), 100)], T(0));
        db.AddUsageSamples([new UsageSample(T(1), 99, T(5), 1)], T(0)); // the same reading again is left as it was
        db.AppendLedger([Window(null), Window(null), Window("acct")]);
        db.SaveUsageHistory([new DayUsage(new DateOnly(2026, 10, 22), "X", "Claude", 5, null, null)]);
        db.SaveTicketCosts([new SessionCost("s1", "X-T1", "fix", "X", 9, T(2), true, "sonnet")]);

        Assert.That(store.LoadSettings().MaxSessionsPerRepo, Is.EqualTo(7));
        Assert.That(store.LoadAssignments().Single(), Has.Property(nameof(Assignment.Cli)).EqualTo(42L).And.Property(nameof(Assignment.Worktree)).True);
        Assert.That(store.Load<List<string>>("reminders"), Is.EqualTo(new[] { "a" }));
        Assert.That(db.LoadUsageSamples().Single().Percent, Is.EqualTo(12.5));
        Assert.That(db.LoadLedger(), Has.Count.EqualTo(2), "one window per end and account, a NULL account matching NULL");
        Assert.That(db.LoadUsageHistory().Single().Fresh, Is.EqualTo(5));
        Assert.That(db.LoadTicketCosts().Single().Model, Is.EqualTo("sonnet"));

        // The hooks read the settings, assignments and saved state from the file: each write was copied there.
        var local = new OrchestratorDb(db.Path);
        Assert.That(new JsonStore(store.Directory, local).LoadSettings().MaxSessionsPerRepo, Is.EqualTo(7));
        Assert.That(new JsonStore(store.Directory, local).LoadAssignments().Single().TicketId, Is.EqualTo("X-T1"));
        using (var c = local.Open())
            Assert.That(Sql.Scalar(c, null, "SELECT COUNT(*) FROM pace_ledger;"), Is.EqualTo(0L), "the server alone keeps the rest");

        // A volatile row stays this machine's: in the file only.
        store.Save(Daemon.AllocateHoldsName, new List<string> { "held" });
        using (var s = db.OpenData())
            Assert.That(Sql.Scalar(s, null, "SELECT COUNT(*) FROM state WHERE name = @n;", ("@n", Daemon.AllocateHoldsName)), Is.EqualTo(0));
        Assert.That(new JsonStore(store.Directory, local).Load<List<string>>(Daemon.AllocateHoldsName), Is.EqualTo(new[] { "held" }));
    }

    /// <summary>M.ORCH-T811: under heavy concurrent load (many CLIs and subagents writing at once, orchestrator next --claim
    /// among them) the server's write lock (<see cref="OrchestratorServer.Lock"/>) can stay busy past its timeout; a write
    /// through the store retries rather than failing the command outright the moment that happens.</summary>
    [Test]
    public void A_write_retries_past_the_servers_write_lock_staying_busy_and_succeeds_once_it_frees_up()
    {
        var connection = Connection();
        var (_, store) = Scratch(connection);

        var busyBefore = OrchestratorDb.BusyTimeoutMs;
        var retriesBefore = OrchestratorDb.BusyRetries;
        var delayBefore = OrchestratorDb.BusyRetryDelay;
        OrchestratorDb.BusyTimeoutMs = 150; // short enough that the write below times out its first try, well before the lock frees
        OrchestratorDb.BusyRetries = 5;
        OrchestratorDb.BusyRetryDelay = TimeSpan.FromMilliseconds(100);
        try
        {
            using var holder = new OrchestratorServer(connection).Open();
            using var holderTx = holder.BeginTransaction();
            OrchestratorServer.Lock(holder, holderTx); // another writer has the lock first
            var release = Task.Run(() => { Thread.Sleep(350); holderTx.Commit(); }); // frees it only after the first try has already timed out

            store.SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 11 }); // waits out the busy lock instead of throwing

            release.Wait();
        }
        finally
        {
            OrchestratorDb.BusyTimeoutMs = busyBefore;
            OrchestratorDb.BusyRetries = retriesBefore;
            OrchestratorDb.BusyRetryDelay = delayBefore;
        }
        Assert.That(store.LoadSettings().MaxSessionsPerRepo, Is.EqualTo(11), "the write went through once the other writer let go");
    }

    [Test]
    public void A_write_gives_up_once_the_servers_write_lock_outlasts_every_retry()
    {
        var connection = Connection();
        var (_, store) = Scratch(connection);

        var busyBefore = OrchestratorDb.BusyTimeoutMs;
        var retriesBefore = OrchestratorDb.BusyRetries;
        var delayBefore = OrchestratorDb.BusyRetryDelay;
        OrchestratorDb.BusyTimeoutMs = 100;
        OrchestratorDb.BusyRetries = 1;
        OrchestratorDb.BusyRetryDelay = TimeSpan.FromMilliseconds(50);
        try
        {
            using var holder = new OrchestratorServer(connection).Open();
            using var holderTx = holder.BeginTransaction();
            OrchestratorServer.Lock(holder, holderTx); // held for the whole test: every retry still finds it busy

            var ex = Assert.Throws<IOException>(() => store.SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 12 }));
            Assert.That(ex!.Message, Does.Contain("stayed busy past its timeout"));

            holderTx.Rollback();
        }
        finally
        {
            OrchestratorDb.BusyTimeoutMs = busyBefore;
            OrchestratorDb.BusyRetries = retriesBefore;
            OrchestratorDb.BusyRetryDelay = delayBefore;
        }
    }

    [Test]
    public void Moving_to_SQL_Server_and_back_loses_nothing_and_writes_the_same_dump()
    {
        var dir = temps.New();
        var file = new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
        var store = new JsonStore(Path.Combine(dir, "store"), file);
        store.SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 3 });
        store.SaveAssignments([new Assignment("Y-T2", "Y", @"C:\y", "Claude", T(2), false)]);
        file.AddUsageSamples([new UsageSample(T(1), 40, T(5), 7), new UsageSample(T(2), 41, T(5), 8)], T(0));
        file.AppendLedger([Window("a"), Window(null)]);
        file.SaveTicketCosts([new SessionCost("s2", "Y-T2", null, "Y", 3, T(3), false, null)]);
        var before = file.Dump();

        var connection = Connection();
        var copied = OrchestratorMigration.ToServer(file, connection, configure: false);
        Assert.That(copied.Single(c => c.Table == "usage_samples").Rows, Is.EqualTo(2));
        Assert.That(copied.Single(c => c.Table == "pace_ledger").Rows, Is.EqualTo(2));
        Assert.Throws<InvalidOperationException>(() => OrchestratorMigration.ToServer(file, connection, configure: false), "a server holding data is never copied over without --replace");

        var onServer = new OrchestratorDb(file.Path) { TestServer = new OrchestratorServer(connection) };
        Assert.That(onServer.Dump(), Is.EqualTo(before), "the dump reads the same from either store");
        new JsonStore(store.Directory, onServer).SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 9 });

        OrchestratorMigration.ToSqlite(file, connection, configure: false);
        Assert.That(new JsonStore(store.Directory, file).LoadSettings().MaxSessionsPerRepo, Is.EqualTo(9), "back in the file, with what was changed on the server");
        Assert.That(file.LoadUsageSamples(), Has.Count.EqualTo(2));
        Assert.That(file.LoadLedger(), Has.Count.EqualTo(2));
    }

    [Test]
    public void Moving_to_SQL_Server_clears_the_files_own_copy_of_what_only_the_server_keeps_from_then_on()
    {
        // M.ORCH-T812: left as they stood at the cutover, usage_samples and pace_ledger looked like real (if stale) history
        // rather than a stopped clock, and misled a plain read of the file into "the ledger stopped recording windows" when
        // every window since had simply been landing on the server. Cleared, so the file says plainly it no longer tracks them.
        var dir = temps.New();
        var file = new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
        var store = new JsonStore(Path.Combine(dir, "store"), file);
        store.SaveSettings(new OrchestratorSettings { MaxSessionsPerRepo = 3 });
        file.AddUsageSamples([new UsageSample(T(1), 40, T(5), 7)], T(0));
        file.AppendLedger([Window(null)]);
        file.SaveTicketCosts([new SessionCost("s3", "Z-T3", null, "Z", 3, T(3), false, null)]);

        // Exercised directly (not through ToServer/OrchestratorServer.Configure), which would flip this machine's own
        // database.json rather than a scratch one.
        OrchestratorMigration.ClearServerOwned(file);

        Assert.That(file.LoadUsageSamples(), Is.Empty);
        Assert.That(file.LoadLedger(), Is.Empty);
        Assert.That(file.LoadTicketCosts(), Is.Empty);
        // What the hooks still read from this file is untouched.
        Assert.That(new JsonStore(store.Directory, file).LoadSettings().MaxSessionsPerRepo, Is.EqualTo(3));
    }

    [Test]
    public void The_orgs_live_on_SQL_Server_and_a_schema_3_database_gains_their_tables_keeping_its_data()
    {
        // M.ORCH-T655: the organizations and who's in each are the server's, behind the same store as the rest.
        var connection = Connection();
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db")) { TestServer = new OrchestratorServer(connection) };
        db.SaveOrg(new Organization("sales", "Sales", 1));
        db.SetMember(new OrgMember("sales", "Jordan", "Jordan@Example.com"));
        db.SetMember(new OrgMember("sales", "Jordan", "jordan", "codex"));
        Assert.That(db.LoadOrgs().OrgOf(Providers.Codex, "jordan"), Is.EqualTo("sales"));
        Assert.That(db.LoadOrgs().OrgOfClaude("jordan@example.com"), Is.EqualTo("sales"));
        using (var c = new OrchestratorDb(db.Path).Open())
            Assert.That(Sql.Scalar(c, null, "SELECT COUNT(*) FROM org_members;"), Is.EqualTo(0L), "the server alone keeps them");

        // A server made at schema 3, before the orgs: its next open adds their tables and loses nothing.
        using (var c = new OrchestratorServer(connection).Open())
        {
            Sql.Run(c, null, "INSERT INTO accounts (id, email) VALUES ('acct', 'a@example.com');");
            Sql.Run(c, null, "DROP TABLE org_members; DROP TABLE organizations; DELETE FROM schema_version; INSERT INTO schema_version (version) VALUES (3);");
        }
        var fresh = new SqlConnectionStringBuilder(connection) { ApplicationName = "MindAttic.Orchestrator.Test" }.ConnectionString;
        var reopened = new OrchestratorDb(db.Path) { TestServer = new OrchestratorServer(fresh) };
        Assert.That(reopened.LoadOrgs().HasOrgs, Is.False, "one org, the default, until another is added");
        using (var c = new OrchestratorServer(fresh).Open())
        {
            Assert.That(Sql.Scalar(c, null, "SELECT MAX(version) FROM schema_version;"), Is.EqualTo(OrchestratorServer.SchemaVersion));
            Assert.That(Sql.Scalar(c, null, "SELECT email FROM accounts;"), Is.EqualTo("a@example.com"));
        }
    }

    [Test]
    public void A_read_from_a_fresh_process_never_waits_on_the_write_lock()
    {
        // M.ORCH-T3304: a writer (the daemon) holding the write lock left every fresh CLI's settings read busy, then defaults.
        var connection = Connection();
        new OrchestratorServer(connection).Open().Dispose();
        using var writer = new SqlConnection(connection);
        writer.Open();
        using var held = writer.BeginTransaction();
        OrchestratorServer.Lock(writer, held);

        // Another connection string to the same database: a process that hasn't checked its schema yet.
        var fresh = new SqlConnectionStringBuilder(connection) { ApplicationName = "MindAttic.Orchestrator.Test" }.ConnectionString;
        var (_, store) = Scratch(fresh);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.That(store.TryLoad<OrchestratorSettings>(JsonStore.SettingsName, out _), Is.True);
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(OrchestratorDb.BusyTimeoutMs)), "read without queueing behind the lock");
    }

    [Test]
    public void Batched_saves_keep_the_same_rows_as_one_statement_a_row()
    {
        // M.ORCH-T3304: more rows than one statement's 2,100 parameters, a key twice in the batch, NULL matching ''.
        var connection = Connection();
        using var c = new OrchestratorServer(connection).Open();
        Sql.Run(c, null, "SELECT * INTO usage_samples_rows FROM usage_samples WHERE 1 = 0; SELECT * INTO ticket_costs_rows FROM ticket_costs WHERE 1 = 0;");
        foreach (var table in new[] { "usage_samples", "usage_samples_rows" })
            Sql.Run(c, null, $"INSERT INTO {table} (at, \"percent\", reset, window_fresh, account) VALUES ('t0', 1, 'r', 1, NULL), ('t1', 2, 'r', 2, ''), ('t2', 3, 'r', 3, 'a');");
        foreach (var table in new[] { "ticket_costs", "ticket_costs_rows" })
            Sql.Run(c, null, $"INSERT INTO {table} (session_id, ticket_id, type, repo, fresh, last_utc, own_share, model) VALUES ('s0', 'old', NULL, 'R', 1, 'x', 0, NULL);");

        List<(string, object?)[]> samples = [.. Enumerable.Range(0, 2500).Select(i => Sample("t" + (i % 2400), 10 + i, i % 3 == 0 ? null : i % 3 == 1 ? "" : "a"))];
        samples.Add(Sample("t0", 99, ""));
        List<(string, object?)[]> costs = [.. Enumerable.Range(0, 300).Select(i => Cost("s" + (i % 280), "T" + i, i % 2 == 0 ? null : "feat"))];

        using (var tx = c.BeginTransaction())
        {
            Sql.InsertIfMissingMany(c, tx, "usage_samples", ["at", "account"], samples);
            foreach (var row in samples) Sql.InsertIfMissing(c, tx, "usage_samples_rows", ["at", "account"], row);
            Sql.UpsertMany(c, tx, "ticket_costs", ["session_id"], costs);
            foreach (var row in costs) Sql.Upsert(c, tx, "ticket_costs_rows", ["session_id"], row);
            Sql.DeleteMany(c, tx, "ticket_costs", "session_id", ["s1", "s2"]);
            Sql.Run(c, tx, "DELETE FROM ticket_costs_rows WHERE session_id IN ('s1', 's2');");
            tx.Commit();
        }

        static List<string> Rows(SqlConnection c, string sql) =>
            Sql.Read(c, null, sql, r => string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        const string order = " ORDER BY 1, 2, 3, 4, 5;";
        Assert.That(Rows(c, "SELECT at, account, \"percent\", reset, window_fresh FROM usage_samples" + order),
            Is.EqualTo(Rows(c, "SELECT at, account, \"percent\", reset, window_fresh FROM usage_samples_rows" + order)));
        Assert.That(Rows(c, "SELECT session_id, ticket_id, type, repo, fresh, last_utc, own_share, model FROM ticket_costs" + order),
            Is.EqualTo(Rows(c, "SELECT session_id, ticket_id, type, repo, fresh, last_utc, own_share, model FROM ticket_costs_rows" + order)));
        // 2,501 candidate rows over 2,400 distinct (at, account) keys (each at gets one account: 2,400 % 3 == 0), and the three
        // seeded rows collide with t0/t1/t2 since NULL matches '': exactly 2,400 stored, across more than one staged chunk.
        Assert.That(Sql.Scalar(c, null, "SELECT COUNT(*) FROM usage_samples;"), Is.EqualTo(2400));

        static (string, object?)[] Sample(string at, double percent, string? account) =>
            [("at", at), ("account", account), ("percent", percent), ("reset", "r"), ("window_fresh", (long)percent)];
        static (string, object?)[] Cost(string session, string ticket, string? type) =>
            [("session_id", session), ("ticket_id", ticket), ("type", type), ("repo", "R"), ("fresh", 5L), ("last_utc", "y"), ("own_share", 1L), ("model", null)];
    }

    private (OrchestratorDb Db, JsonStore Store) Scratch() => Scratch(Connection());

    private (OrchestratorDb Db, JsonStore Store) Scratch(string connection)
    {
        var dir = temps.New();
        var db = new OrchestratorDb(Path.Combine(dir, "orchestrator.db")) { TestServer = new OrchestratorServer(connection) };
        return (db, new JsonStore(Path.Combine(dir, "store"), db));
    }

    /// <summary>A throwaway store database with the binary collation <see cref="OrchestratorServer.CreateDatabase"/> gives a real one.</summary>
    private string Connection()
    {
        var made = MeshTestDb.TryCreate(out var name, out var why, "Latin1_General_100_BIN2");
        if (made is null) Assert.Ignore(why);
        (config, database) = (made, name);
        return made!.ConnectionString;
    }

    private static DateTime T(int hours) => new DateTime(2026, 10, 22, 0, 0, 0, DateTimeKind.Utc).AddHours(hours);

    private static LedgerWindow Window(string? account) =>
        new(T(0), T(5), WindowGrade.Ok, "fine", 98, 97, 1000, 10, 3, null, null, 0, 0, 0, 0, [], 0, account);
}
