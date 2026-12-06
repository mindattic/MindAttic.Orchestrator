using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3225: an app's login on mindattic-01, db_owner in only its named databases, its password a parameter and
/// sealed here; never in output or exception text.</summary>
public sealed class AppLoginsTests
{
    private static readonly MeshSqlLogin.Protector Fake = new(
        d => [0x5A, .. d.Select(x => (byte)(x ^ 0x33))],
        d => d.Length > 0 && d[0] == 0x5A ? d.Skip(1).Select(x => (byte)(x ^ 0x33)).ToArray() : null);

    private string dir = "";
    private VaultDatabasesFile registry = null!;
    private string sealedFile = "";

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "app-logins-" + Guid.NewGuid().ToString("N")));
        registry = new VaultDatabasesFile(Path.Combine(dir, "Databases"));
        sealedFile = Path.Combine(dir, "db-app-gadfly.json");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private sealed class FakeServer(string[] existing, string[] userIn, string? failOn = null)
    {
        public List<(string Sql, Dictionary<string, object> Args)> Calls { get; } = [];

        public MeshDbShare.LocalSql Sql => new(
            (sql, p) =>
            {
                Calls.Add((sql, new(p)));
                if (failOn is not null && sql == failOn) throw new InvalidOperationException("refused near " + (p.TryGetValue("@password", out var pw) ? pw : ""));
            },
            (sql, p) =>
            {
                Calls.Add((sql, new(p)));
                if (sql == AppLogins.DatabasesSql) return existing;
                if (sql == AppLogins.DropUserSql) return [userIn.Contains((string)p["@db"]) ? "1" : "0"];
                return [existing.Contains((string)p["@d"]) ? "1" : "0"];
            });

        public string Password => (string)Calls.Single(c => c.Sql == AppLogins.LoginSql).Args["@password"];
    }

    [Test]
    public void Provision_passes_names_and_password_as_parameters_and_keeps_only_the_named_databases()
    {
        var server = new FakeServer(["Gadfly", "GadflyLogs", "Other", "gf_tenant1"], userIn: ["Other", "gf_tenant1"]);
        var (ok, lines) = AppLogins.Provision("Gadfly", ["Gadfly", "GadflyLogs"], [("Gadfly", "Gadfly"), ("GadflyLogs", "GadflyLogs")], null,
            "100.78.183.37", 1433, 40, server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.True, string.Join("\n", lines));
        var password = server.Password;
        Assert.That(password, Has.Length.EqualTo(40));
        Assert.That(server.Calls.Select(c => c.Sql), Has.None.Contains(password));
        var login = server.Calls.Single(c => c.Sql == AppLogins.LoginSql).Args;
        Assert.That(login["@login"], Is.EqualTo("app_gadfly"));
        Assert.That(login["@createAny"], Is.EqualTo(0));
        Assert.That(server.Calls.Where(c => c.Sql == AppLogins.OwnerSql).Select(c => c.Args["@db"]), Is.EqualTo(new[] { "Gadfly", "GadflyLogs" }));
        Assert.That(server.Calls.Where(c => c.Sql == AppLogins.DropUserSql).Select(c => c.Args["@db"]), Is.EqualTo(new[] { "Other", "gf_tenant1" }));
        Assert.That(lines, Has.None.Contains(password));
        Assert.That(string.Join("\n", lines), Does.Contain("app_gadfly").And.Contain("Gadfly, GadflyLogs").And.Contain("Its user was dropped from: Other, gf_tenant1"));

        Assert.That(MeshSqlLogin.Read(sealedFile, Fake), Is.EqualTo(("app_gadfly", password)));
        Assert.That(File.ReadAllText(registry.FilePath), Does.Not.Contain(password));
        var entry = registry.Get("GadflyLogs")!;
        Assert.That(entry.Host, Is.EqualTo("100.78.183.37"));
        Assert.That(entry.Database, Is.EqualTo("GadflyLogs"));
        Assert.That(entry.User, Is.EqualTo("app_gadfly"));
        Assert.That(entry.PasswordFile, Is.EqualTo(sealedFile));
    }

    [Test]
    public void Create_databases_grants_create_any_and_leaves_its_own_prefixed_databases()
    {
        var server = new FakeServer(["Gadfly", "gf_tenant1"], userIn: ["gf_tenant1"]);
        var (ok, _) = AppLogins.Provision("gadfly", ["Gadfly"], [("Main", "Gadfly")], "gf_", "100.78.183.37", 1433, 40, server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.True);
        Assert.That(server.Calls.Single(c => c.Sql == AppLogins.LoginSql).Args["@createAny"], Is.EqualTo(1));
        Assert.That(server.Calls.Where(c => c.Sql == AppLogins.DropUserSql), Is.Empty);
        Assert.That(registry.Get("Main")!.Database, Is.EqualTo("Gadfly"));
        Assert.That(registry.Get("Gadfly"), Is.Null);
    }

    [Test]
    public void A_rerun_resets_the_password()
    {
        var first = new FakeServer(["Gadfly"], []);
        AppLogins.Provision("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, first.Sql, registry, sealedFile, Fake);
        var second = new FakeServer(["Gadfly"], []);
        AppLogins.Provision("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, second.Sql, registry, sealedFile, Fake);

        Assert.That(second.Password, Is.Not.EqualTo(first.Password));
        Assert.That(MeshSqlLogin.Read(sealedFile, Fake)!.Value.Password, Is.EqualTo(second.Password));
        Assert.That(registry.Get("Gadfly")!.User, Is.EqualTo("app_gadfly"));
    }

    [Test]
    public void A_server_error_is_reported_without_the_password_and_nothing_is_sealed()
    {
        var server = new FakeServer(["Gadfly"], [], failOn: AppLogins.LoginSql);
        var (ok, lines) = AppLogins.Provision("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        Assert.That(lines, Has.None.Contains(server.Password));
        Assert.That(string.Join("\n", lines), Does.Contain("***"));
        Assert.That(File.Exists(sealedFile), Is.False);
        Assert.That(registry.Get("Gadfly"), Is.Null);
    }

    [Test]
    public void A_missing_database_or_stray_entry_changes_nothing()
    {
        var server = new FakeServer(["Gadfly"], []);
        Assert.That(AppLogins.Provision("gadfly", ["Gadfly", "Nope"], [], null, "h", 1433, 40, server.Sql, registry, sealedFile, Fake).Ok, Is.False);
        Assert.That(AppLogins.Provision("gadfly", ["Gadfly"], [("X", "Other")], null, "h", 1433, 40, server.Sql, registry, sealedFile, Fake).Ok, Is.False);
        Assert.That(server.Calls.Where(c => c.Sql != MeshDbShareExists), Is.Empty);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    private static readonly string MeshDbShareExists = "SELECT CASE WHEN DB_ID(@d) IS NULL THEN 0 ELSE 1 END;";

    [Test]
    public void Names_and_entries_parse()
    {
        Assert.That(AppLogins.LoginName("My-App"), Is.EqualTo("app_my_app"));
        Assert.That(AppLogins.IsValidApp("gad fly"), Is.False);
        Assert.That(AppLogins.ParseEntry("Gadfly=GadflyDb"), Is.EqualTo(("Gadfly", "GadflyDb")));
        Assert.That(AppLogins.ParseEntry("=x"), Is.Null);
        Assert.That(AppLogins.ParseEntry("x="), Is.Null);
    }
}
