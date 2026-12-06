using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3227: the logins audit flags rights beyond what was provisioned and probes each Vault Databases entry
/// without ever showing a password.</summary>
public sealed class DbLoginsAuditTests
{
    private static readonly MeshSqlLogin.Protector Fake = new(
        d => [0x5A, .. d.Select(x => (byte)(x ^ 0x33))],
        d => d.Length > 0 && d[0] == 0x5A ? d.Skip(1).Select(x => (byte)(x ^ 0x33)).ToArray() : null);

    private string dir = "";
    private VaultDatabasesFile registry = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "db-logins-" + Guid.NewGuid().ToString("N")));
        registry = new VaultDatabasesFile(Path.Combine(dir, "Databases"));
        var file = Path.Combine(dir, "db-app-gadfly.json");
        MeshSqlLogin.Write("app_gadfly", "Sup3rSecretPassw0rdValue", file, Fake);
        registry.Set("Gadfly", "100.78.183.37", "Gadfly", "app_gadfly", file);
        registry.Set("GadflyLogs", "100.78.183.37", "GadflyLogs", "app_gadfly", file);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    /// <summary>Server rows: login -> (disabled, server roles, create any db, database -> roles).</summary>
    private static MeshDbShare.LocalSql Server(params (string Login, string Roles, string CreateAny, (string Db, string Roles)[] Users)[] logins) => new(
        (_, _) => { },
        (sql, p) =>
        {
            if (sql == DbLoginsAudit.DatabasesSql) return ["Gadfly", "GadflyLogs", "MindAttic.Orchestrator.box", "Other"];
            if (sql == DbLoginsAudit.LoginsSql) return [.. logins.Select(l => $"{l.Login}|0|{l.Roles}|{l.CreateAny}")];
            var u = logins.Single(l => l.Login == (string)p["@login"]).Users.Where(x => x.Db == (string)p["@db"]).ToList();
            return u.Count == 0 ? [] : [u[0].Roles];
        });

    [Test]
    public void A_clean_layout_passes()
    {
        var sql = Server(
            ("app_gadfly", "", "0", [("Gadfly", "db_owner"), ("GadflyLogs", "db_owner")]),
            ("mesh_box", "", "0", [("MindAttic.Orchestrator.box", "db_owner"),
                ("MindAttic.Mesh", "db_datareader,db_datawriter"), ("MindAttic.Tickets", "db_datareader,db_datawriter")]));
        var (ok, lines) = DbLoginsAudit.Audit(sql, "box", registry);

        // M.ORCH-T3250: every mesh login is a user in the shared Mesh and Tickets databases by design.
        Assert.That(ok, Is.True, string.Join("\n", lines));
        Assert.That(lines, Has.None.Contain("FLAG"));
        Assert.That(string.Join("\n", lines), Does.Contain("app_gadfly: ok").And.Contain("Gadfly [db_owner]; GadflyLogs [db_owner]").And.Contain("mesh_box: ok"));
    }

    [Test]
    public void A_flagged_layout_names_each_excess()
    {
        var sql = Server(
            ("app_gadfly", "dbcreator", "0", [("Gadfly", "db_owner"), ("GadflyLogs", "db_owner"), ("Other", "db_datareader")]),
            ("mesh_box", "", "1", [("MindAttic.Orchestrator.box", "db_owner"), ("Other", "db_owner")]));
        var (ok, lines) = DbLoginsAudit.Audit(sql, "box", registry);
        var text = string.Join("\n", lines);

        Assert.That(ok, Is.False);
        Assert.That(text, Does.Contain("server roles beyond its grant: dbcreator").And.Contain("a user in databases it wasn't provisioned for: Other").And.Contain("CREATE ANY DATABASE"));
        Assert.That(text, Does.Contain("app_gadfly: FLAGGED").And.Contain("mesh_box: FLAGGED"));
    }

    [Test]
    public void A_login_no_entry_names_is_listed_with_its_databases_unchecked()
    {
        var (ok, lines) = DbLoginsAudit.Audit(Server(("app_other", "", "0", [("Other", "db_owner")])), "box", registry);

        Assert.That(ok, Is.True);
        Assert.That(string.Join("\n", lines), Does.Contain("unknown on this node"));
    }

    [Test]
    public void Probe_says_ok_or_failed_with_latency_and_never_the_password()
    {
        const string password = "Sup3rSecretPassw0rdValue";
        var (ok, lines) = DbLoginsAudit.Probe(registry, c =>
        {
            Assert.That(c, Does.Contain(password));
            if (c.Contains("GadflyLogs")) throw new InvalidOperationException("login failed for " + password);
        }, Fake);
        var text = string.Join("\n", lines);

        Assert.That(ok, Is.False);
        Assert.That(text, Does.Not.Contain(password));
        Assert.That(lines[0], Does.StartWith("Gadfly: ok (").And.Contain(" ms"));
        Assert.That(lines[1], Does.StartWith("GadflyLogs: failed (").And.Contain("***"));
    }

    [Test]
    public void Probe_fails_an_entry_whose_sealed_password_is_missing()
    {
        File.Delete(Path.Combine(dir, "db-app-gadfly.json"));
        var opened = 0;
        var (ok, lines) = DbLoginsAudit.Probe(registry, _ => opened++, Fake);

        Assert.That(ok, Is.False);
        Assert.That(opened, Is.EqualTo(0));
        Assert.That(lines, Has.All.Contain("failed").And.All.Contain("sealed password"));
    }
}
