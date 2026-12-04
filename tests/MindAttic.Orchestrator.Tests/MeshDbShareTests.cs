using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2718: a node's own database shared with a peer: data rights only, quoted names, the password never shown,
/// only the host's credentials kept, nothing made for an offline peer.</summary>
public sealed class MeshDbShareTests
{
    private static readonly MeshSqlLogin.Protector Fake = new(
        d => [0x5A, .. d.Select(x => (byte)(x ^ 0x33))],
        d => d.Length > 0 && d[0] == 0x5A ? d.Skip(1).Select(x => (byte)(x ^ 0x33)).ToArray() : null);

    private static readonly MeshDatabases.Row Prose = new("Prose", "rig", "Prose", "sqlserver", "rig", DateTime.UtcNow);

    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-db-share-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private sealed class FakeSql
    {
        public List<(string Sql, Dictionary<string, object> Params)> Ran { get; } = [];
        public MeshDbShare.LocalSql Sql => new((s, p) => Ran.Add((s, new(p))), (_, _) => []);
    }

    [Test]
    public void Grant_sql_quotes_every_identifier_and_gives_data_rights_only()
    {
        var sql = MeshDbShare.GrantSql;
        Assert.That(sql, Does.Contain("QUOTENAME(@login)"));
        Assert.That(sql, Does.Contain("QUOTENAME(@db)"));
        Assert.That(sql, Does.Contain("QUOTENAME(@password, '''')"));
        Assert.That(sql, Does.Contain("[db_datareader] ADD MEMBER"));
        Assert.That(sql, Does.Contain("[db_datawriter] ADD MEMBER"));
        Assert.That(sql, Does.Not.Contain("db_owner] ADD"));
        Assert.That(sql, Does.Not.Contain("db_ddladmin"));
        Assert.That(sql, Does.Not.Contain("sysadmin"));
    }

    [Test]
    public void Grant_passes_the_password_as_a_parameter_and_never_says_it()
    {
        var fake = new FakeSql();
        MeshDbShare.Credential? sent = null;
        var (ok, message) = MeshDbShare.Grant(Prose, "rig", "omni", "100.64.0.7", 40, fake.Sql, _ => null, (_, c) => { sent = c; return (0, "kept"); });

        Assert.That(ok, Is.True);
        Assert.That(sent, Is.Not.Null);
        Assert.That(sent!.Password, Has.Length.EqualTo(40));
        Assert.That(sent.Login, Is.EqualTo("meshdb_omni_prose"));
        Assert.That(fake.Ran, Has.Count.EqualTo(1));
        Assert.That(fake.Ran[0].Sql, Does.Not.Contain(sent.Password));
        Assert.That(fake.Ran[0].Params["@password"], Is.EqualTo(sent.Password));
        Assert.That(message, Does.Not.Contain(sent.Password));
        Assert.That(sent.ToString(), Does.Not.Contain(sent.Password));
    }

    [Test]
    public void A_failed_delivery_drops_the_login_and_redacts_the_password()
    {
        var fake = new FakeSql();
        string? password = null;
        var (ok, message) = MeshDbShare.Grant(Prose, "rig", "omni", "100.64.0.7", 40, fake.Sql, _ => null,
            (_, c) => { password = c.Password; return (1, "echoed " + c.Password); });

        Assert.That(ok, Is.False);
        Assert.That(message, Does.Not.Contain(password!));
        Assert.That(fake.Ran.Select(r => r.Sql), Is.EqualTo(new[] { MeshDbShare.GrantSql, MeshDbShare.RevokeSql }));
    }

    [Test]
    public void An_offline_peer_is_refused_before_anything_is_made()
    {
        var fake = new FakeSql();
        var delivered = false;
        var (ok, message) = MeshDbShare.Grant(Prose, "rig", "omni", "100.64.0.7", 40, fake.Sql, _ => "it can't be reached", (_, _) => { delivered = true; return (0, ""); });

        Assert.That(ok, Is.False);
        Assert.That(message, Does.Contain("never queued"));
        Assert.That(fake.Ran, Is.Empty);
        Assert.That(delivered, Is.False);
    }

    [Test]
    public void Only_the_host_grants()
    {
        var fake = new FakeSql();
        var (ok, _) = MeshDbShare.Grant(Prose, "omni", "laptop", "100.64.0.8", 40, fake.Sql, _ => null, (_, _) => (0, ""));
        Assert.That(ok, Is.False);
        Assert.That(fake.Ran, Is.Empty);
    }

    [Test]
    public void The_peer_rejects_a_credential_from_a_machine_that_isnt_the_host()
    {
        var registry = new VaultDatabasesFile(dir);
        var sealedFile = Path.Combine(dir, "db-prose.json");
        var credential = new MeshDbShare.Credential("Prose", "100.64.0.9", "Prose", "meshdb_omni_prose", "secret-Password-1");

        var refusal = MeshDbShare.Accept(credential, "laptop", "omni", [Prose], registry, sealedFile, Fake);

        Assert.That(refusal, Does.Contain("hosted by rig"));
        Assert.That(File.Exists(registry.FilePath), Is.False);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void The_peer_keeps_the_hosts_credential_sealed_with_no_password_in_the_registry()
    {
        var registry = new VaultDatabasesFile(dir);
        File.WriteAllText(registry.FilePath, """{ "Tickets": { "host": "localhost", "database": "Tickets" } }""");
        var sealedFile = Path.Combine(dir, "db-prose.json");
        var credential = new MeshDbShare.Credential("Prose", "100.64.0.7", "Prose", "meshdb_omni_prose", "secret-Password-1");

        Assert.That(MeshDbShare.Accept(credential, "RIG", "omni", [Prose], registry, sealedFile, Fake), Is.Null);

        var text = File.ReadAllText(registry.FilePath);
        Assert.That(text, Does.Not.Contain("secret-Password-1"));
        Assert.That(File.ReadAllText(sealedFile), Does.Not.Contain("secret-Password-1"));
        var root = (JsonObject)JsonNode.Parse(text)!;
        Assert.That(root["Tickets"], Is.Not.Null);
        Assert.That(root["Prose"]!["user"]!.GetValue<string>(), Is.EqualTo("meshdb_omni_prose"));
        Assert.That(root["Prose"]!["password"], Is.Null);
        Assert.That(MeshSqlLogin.Read(sealedFile, Fake)?.Password, Is.EqualTo("secret-Password-1"));

        var shown = MeshDbShare.RedactedConnection(registry, "prose", Fake);
        Assert.That(shown, Does.Contain("***"));
        Assert.That(shown, Does.Not.Contain("secret-Password-1"));
    }

    [Test]
    public void The_peer_rejects_a_login_made_for_another_machine()
    {
        var credential = new MeshDbShare.Credential("Prose", "100.64.0.7", "Prose", "meshdb_laptop_prose", "secret-Password-1");
        Assert.That(MeshDbShare.Accept(credential, "rig", "omni", [Prose], new VaultDatabasesFile(dir), Path.Combine(dir, "s.json"), Fake), Is.Not.Null);
    }

    [Test]
    public void An_older_schema_says_so()
    {
        var ex = new MeshSchemaException("The shared database is behind this build; the database registry needs schema version " + MeshAgents.SchemaVersion);
        Assert.That(ex.Message, Does.Contain("schema version " + MeshAgents.SchemaVersion));
    }

    [Test]
    public void Granted_logins_name_their_peer()
    {
        Assert.That(MeshDbShare.LoginName("Omni", "Prose"), Is.EqualTo("meshdb_omni_prose"));
        Assert.That(MeshDbShare.PeerOf("meshdb_omni_prose", "Prose"), Is.EqualTo("omni"));
        Assert.That(MeshDbShare.PeerOf("mesh_omni", "Prose"), Is.Null);
        Assert.That(MeshDbShare.PeerOf("meshdb_omni_tickets", "Prose"), Is.Null);
    }

    [Test]
    public void Passwords_are_long_random_and_policy_shaped()
    {
        var a = MeshDbShare.NewPassword(40);
        Assert.That(a, Has.Length.EqualTo(40));
        Assert.That(MeshDbShare.NewPassword(8), Has.Length.EqualTo(32));
        Assert.That(a, Is.Not.EqualTo(MeshDbShare.NewPassword(40)));
        Assert.That(a.Any(char.IsAsciiDigit) && a.Any(char.IsAsciiLetterUpper) && a.Any(char.IsAsciiLetterLower), Is.True);
    }
}
