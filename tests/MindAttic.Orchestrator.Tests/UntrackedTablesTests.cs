using System.Globalization;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Where resources, agent_messages, term_audit and agents are kept (M.ORCH-T3040): the first two only this machine reads,
/// in the machine-local file; the audit off the committed file without SQL Server; the agents, which every node reads, in the
/// dump; and rows an older build left in the committed file moved once, the newer copy kept.</summary>
public sealed class UntrackedTablesTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private string dir = "";
    private OrchestratorDb db = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("untracked-tables-").FullName;
        db = new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static long Count(OrchestratorDb store, string table)
    {
        using var connection = store.Open();
        return Convert.ToInt64(Sql.Scalar(connection, null, $"SELECT COUNT(*) FROM {table};"), CultureInfo.InvariantCulture);
    }

    [Test]
    public void The_resource_ledger_and_the_mailbox_write_only_the_machine_local_file()
    {
        var ledger = new ResourceLedger(db, "PC");
        ledger.Register(ResourceKind.Scratch, Path.Combine(dir, "scratch"), ResourceLedger.TicketOwner("M.ORCH-T1"), Now);
        var box = new Mailbox(db);
        var sent = box.Send("agt-0123456789abcdef", "ryand", "hello", Now);
        box.MarkRead([sent.Id], Now.AddMinutes(1));

        Assert.That(Count(db, "resources") + Count(db, "agent_messages"), Is.Zero, "the committed file is left as it was");
        Assert.That(Count(db.LocalStore, "resources"), Is.EqualTo(1));
        Assert.That(ledger.All().Single().Owner, Is.EqualTo("ticket:M.ORCH-T1"));
        Assert.That(box.Find(sent.Id)!.Read, Is.True);
    }

    [Test]
    public void The_audit_is_kept_off_the_committed_file_without_sql_server()
    {
        var gatewayDir = Path.Combine(dir, "gateway");
        TermGatewayAudit.Append(new TermGatewayAuditRecord
        {
            Id = "a1", AtUtc = Now, Event = TermGatewayAudit.Attach, Viewer = "erin@example.com", Owner = "ryand", Session = "s1", Level = "watch",
        }, gatewayDir);

        Assert.That(TermGrants.ImportAudit(db, gatewayDir), Is.EqualTo(1));
        Assert.That(Count(db, "term_audit"), Is.Zero);
        Assert.That(Count(db.LocalStore, "term_audit"), Is.EqualTo(1));
        Assert.That(TermGrants.Audit(db, null).Single().Id, Is.EqualTo("a1"));
        DbMaintenance.Run(db, new OrchestratorSettings { DbEventKeepDays = 1 }, Now.AddDays(3));
        Assert.That(TermGrants.Audit(db, null), Is.Empty, "pruned where it's kept");
    }

    [Test]
    public void Agents_every_node_reads_are_written_with_the_dump()
    {
        var agent = new AgentBook(db).New("reviewer", "ryand@example.com", Now);
        Assert.That(db.Dump(), Does.Contain("INSERT INTO agents").And.Contain(agent.Id));

        new AgentBook(db).SetState(agent.Id, AgentBook.Paused, Now.AddMinutes(1));
        Assert.That(File.ReadAllText(db.DumpPath), Does.Contain("'paused'"), "a state change rewrites the dump");
    }

    [Test]
    public void Rows_an_older_build_left_in_the_committed_file_move_once_keeping_the_newer_copy()
    {
        using (var connection = db.Open())
        {
            Sql.Run(connection, null, "INSERT INTO resources (machine, kind, path, owner, ticket, created_utc, expires_utc, released_utc) " +
                "VALUES ('PC', 'scratch', 'C:\\a', 'ticket:T1', NULL, '2026-12-05T10:00:00Z', NULL, '2026-12-05T11:00:00Z'), " +
                "('PC', 'scratch', 'C:\\b', 'ticket:T2', NULL, '2026-12-05T10:00:00Z', NULL, NULL);");
            Sql.Run(connection, null, "INSERT INTO agent_messages (id, to_agent, from_agent, unit, body, sent_utc, read_utc) " +
                "VALUES ('msg-1', 'agt-0123456789abcdef', 'ryand', NULL, 'hi', '2026-12-05T10:00:00Z', '2026-12-05T10:05:00Z');");
            Sql.Run(connection, null, "INSERT INTO term_audit (id, at_utc, event, viewer, owner, session, level, remote, frames, bytes, detail) " +
                "VALUES ('a1', '2026-12-05T10:00:00Z', 'attach', 'erin@example.com', 'ryand', 's1', 'watch', NULL, 0, 0, NULL);");
        }
        var local = new OrchestratorDb(db.LocalPath);
        using (var connection = local.Open())
        {
            // The local file already holds a's registration (older than its release above) and b's release (newer than its row above).
            Sql.Run(connection, null, "INSERT INTO resources (machine, kind, path, owner, ticket, created_utc, expires_utc, released_utc) " +
                "VALUES ('PC', 'scratch', 'C:\\a', 'ticket:T1', NULL, '2026-12-05T10:00:00Z', NULL, NULL), " +
                "('PC', 'scratch', 'C:\\b', 'ticket:T2', NULL, '2026-12-05T10:00:00Z', NULL, '2026-12-05T12:00:00Z');");
            Sql.Run(connection, null, "INSERT INTO agent_messages (id, to_agent, from_agent, unit, body, sent_utc, read_utc) " +
                "VALUES ('msg-1', 'agt-0123456789abcdef', 'ryand', NULL, 'hi', '2026-12-05T10:00:00Z', NULL);");
        }

        var ledger = new ResourceLedger(db, "PC");
        var rows = ledger.All().ToDictionary(r => r.Path, r => r.ReleasedUtc);
        Assert.That(rows["C:\\a"], Is.EqualTo(new DateTime(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc)), "the release is the newer copy");
        Assert.That(rows["C:\\b"], Is.EqualTo(new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc)), "the local release is the newer copy");
        Assert.That(new Mailbox(db).Find("msg-1")!.Read, Is.True, "a read mark is never lost");
        Assert.That(TermGrants.Audit(db, null).Single().Id, Is.EqualTo("a1"));
        Assert.That(Count(db, "resources") + Count(db, "agent_messages") + Count(db, "term_audit"), Is.Zero, "the committed file was emptied of them");

        var moveEvery = OrchestratorDb.LocalMoveEvery;
        try
        {
            OrchestratorDb.LocalMoveEvery = TimeSpan.Zero;
            _ = db.LocalStore; // nothing left to move: changes nothing
        }
        finally { OrchestratorDb.LocalMoveEvery = moveEvery; }
        Assert.That(Count(db.LocalStore, "resources"), Is.EqualTo(2));
        Assert.That(Count(db.LocalStore, "term_audit"), Is.EqualTo(1));
    }
}
