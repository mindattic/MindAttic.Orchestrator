using MindAttic.SideBar.Mesh;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T3226: an app login handed to every paired node; a peer keeps it only for a remote row and an app_ login, and
/// a peer that doesn't keep it undoes the whole provision.</summary>
public sealed class AppLoginsDeliveryTests
{
    private static readonly MeshSqlLogin.Protector Fake = new(
        d => [0x5A, .. d.Select(x => (byte)(x ^ 0x33))],
        d => d.Length > 0 && d[0] == 0x5A ? d.Skip(1).Select(x => (byte)(x ^ 0x33)).ToArray() : null);

    private static readonly MeshDatabases.Row Gadfly = new("Gadfly", "mindattic-01", "Gadfly", AppLogins.RemoteKind, "rig", DateTime.UtcNow);

    private string dir = "";
    private VaultDatabasesFile registry = null!;
    private string sealedFile = "";

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "app-delivery-" + Guid.NewGuid().ToString("N")));
        registry = new VaultDatabasesFile(Path.Combine(dir, "Databases"));
        sealedFile = Path.Combine(dir, "db-app-gadfly.json");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private static MeshDbShare.Credential Credential(string name = "Gadfly", string login = "app_gadfly", string host = "100.78.183.37") =>
        new(name, host, "Gadfly", login, "Pw0123456789abcdefghijklmnopqrstuv");

    [Test]
    public void A_remote_row_takes_an_app_login_from_any_paired_node()
    {
        Assert.That(MeshDbShare.Accept(Credential(host: "100.78.183.37,14330"), "laptop", "omni", [Gadfly], registry, sealedFile, Fake), Is.Null);
        Assert.That(registry.Get("Gadfly")!.User, Is.EqualTo("app_gadfly"));
        Assert.That(MeshSqlLogin.Read(sealedFile, Fake)?.Login, Is.EqualTo("app_gadfly"));
    }

    [Test]
    public void A_remote_row_refuses_any_other_login()
    {
        var refusal = MeshDbShare.Accept(Credential(login: MeshDbShare.LoginName("omni", "Gadfly")), "laptop", "omni", [Gadfly], registry, sealedFile, Fake);
        Assert.That(refusal, Does.Contain("app_"));
        Assert.That(registry.Get("Gadfly"), Is.Null);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void An_unknown_name_is_refused()
    {
        Assert.That(MeshDbShare.Accept(Credential(name: "Other"), "laptop", "omni", [Gadfly], registry, sealedFile, Fake), Does.Contain("no database named Other"));
        Assert.That(registry.Get("Other"), Is.Null);
    }

    [Test]
    public void An_app_login_is_still_refused_for_a_node_hosted_row()
    {
        var hosted = Gadfly with { HostMachine = "rig", Kind = "sqlserver" };
        Assert.That(MeshDbShare.Accept(Credential(), "laptop", "omni", [hosted], registry, sealedFile, Fake), Does.Contain("hosted by rig"));
        Assert.That(MeshDbShare.Accept(Credential(), "rig", "omni", [hosted], registry, sealedFile, Fake), Does.Contain("the login isn't"));
    }

    [Test]
    public void The_received_app_credential_is_sealed_in_the_apps_own_file() =>
        Assert.That(MeshDbShare.SealedFileFor(Credential(login: "app_my_app")), Is.EqualTo(AppLogins.SealedFile("my-app")));

    private sealed class FakeServer
    {
        public List<(string Sql, Dictionary<string, object> Args)> Calls { get; } = [];

        public MeshDbShare.LocalSql Sql => new(
            (sql, p) => Calls.Add((sql, new(p))),
            (sql, p) =>
            {
                Calls.Add((sql, new(p)));
                return sql == AppLogins.DatabasesSql ? ["Gadfly"] : sql == AppLogins.DropUserSql ? ["0"] : ["1"];
            });

        public string Password => (string)Calls.Single(c => c.Sql == AppLogins.LoginSql).Args["@password"];
    }

    [Test]
    public void An_unreachable_peer_makes_nothing()
    {
        var server = new FakeServer();
        var delivered = 0;
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, ["laptop", "omni"],
            p => p == "omni" ? "offline" : null, (_, _) => Assert.Fail("recorded"), (_, _) => { delivered++; return (0, ""); },
            server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        Assert.That(string.Join("\n", lines), Does.Contain("omni isn't reachable (offline)").And.Contain("Nothing was made"));
        Assert.That(server.Calls, Is.Empty);
        Assert.That(delivered, Is.Zero);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void Every_peer_gets_every_entry_and_the_rows_are_recorded()
    {
        var server = new FakeServer();
        var recorded = new List<(string, string)>();
        var delivered = new List<(string Peer, MeshDbShare.Credential C)>();
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [("Main", "Gadfly"), ("Logs", "Gadfly")], null, "100.78.183.37", 1433, 40,
            ["laptop", "omni"], _ => null, (n, d) => recorded.Add((n, d)), (p, c) => { delivered.Add((p, c)); return (0, ""); },
            server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.True, string.Join("\n", lines));
        Assert.That(recorded, Is.EqualTo(new[] { ("Main", "Gadfly"), ("Logs", "Gadfly") }));
        Assert.That(delivered.Select(d => (d.Peer, d.C.Name)), Is.EqualTo(new[] { ("laptop", "Main"), ("laptop", "Logs"), ("omni", "Main"), ("omni", "Logs") }));
        Assert.That(delivered.Select(d => d.C.Login).Distinct(), Is.EqualTo(new[] { "app_gadfly" }));
        Assert.That(delivered.Select(d => d.C.Password).Distinct(), Is.EqualTo(new[] { server.Password }));
        Assert.That(lines, Has.None.Contains(server.Password));
    }

    [Test]
    public void A_peer_that_doesnt_keep_it_drops_the_login_and_the_local_entries()
    {
        var server = new FakeServer();
        string password = "";
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [("Main", "Gadfly")], null, "100.78.183.37", 1433, 40,
            ["laptop", "omni"], _ => null, (_, _) => { }, (p, c) => { password = c.Password; return p == "omni" ? (2, "refused near " + c.Password) : (0, ""); },
            server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        var text = string.Join("\n", lines);
        Assert.That(text, Does.Contain("omni didn't keep Main").And.Contain("app_gadfly was dropped"));
        Assert.That(text, Does.Not.Contain(password));
        var revoke = server.Calls.Single(c => c.Sql == MeshDbShare.RevokeSql).Args;
        Assert.That((revoke["@login"], revoke["@db"]), Is.EqualTo(("app_gadfly", "Gadfly")));
        Assert.That(registry.Get("Main"), Is.Null);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void A_refused_record_drops_the_login_before_any_peer_is_handed_it()
    {
        var server = new FakeServer();
        var delivered = 0;
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, ["laptop"], _ => null,
            (_, _) => throw new InvalidOperationException("a mesh machine writes only its own rows"), (_, _) => { delivered++; return (0, ""); },
            server.Sql, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        Assert.That(string.Join("\n", lines), Does.Contain("mesh_databases refused"));
        Assert.That(delivered, Is.Zero);
        Assert.That(server.Calls.Count(c => c.Sql == MeshDbShare.RevokeSql), Is.EqualTo(1));
        Assert.That(registry.Get("Gadfly"), Is.Null);
    }

    private static MeshHubOptions Hub(string access = "sql") => MeshHubOptions.Default with { Access = access, HubMachine = "snowcrash" };

    [Test]
    public void Provision_to_a_node_that_isnt_the_hub_is_refused_and_the_hub_keeps_the_login()
    {
        var server = new FakeServer();
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, ["omni"],
            _ => "offline", (_, _) => { }, (_, _) => { Assert.Fail("handed over"); return (0, ""); },
            server.Sql, registry, sealedFile, Fake, Hub(), "SnowCrash");

        Assert.That(ok, Is.True, string.Join("\n", lines));
        Assert.That(string.Join("\n", lines), Does.Contain("Refused to hand it to omni"));
        Assert.That(MeshSqlLogin.Read(sealedFile, Fake)?.Login, Is.EqualTo("app_gadfly"));
    }

    [Test]
    public void Provision_on_a_node_that_isnt_the_hub_makes_nothing()
    {
        var server = new FakeServer();
        var (ok, lines) = AppLogins.ProvisionEverywhere("gadfly", ["Gadfly"], [], null, "100.78.183.37", 1433, 40, ["snowcrash"],
            _ => null, (_, _) => Assert.Fail("recorded"), (_, _) => { Assert.Fail("handed over"); return (0, ""); },
            server.Sql, registry, sealedFile, Fake, Hub("hub"), "omni");

        Assert.That(ok, Is.False);
        Assert.That(lines, Has.One.Contains("omni isn't the hub"));
        Assert.That(server.Calls, Is.Empty);
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void A_spoke_keeps_no_app_login()
    {
        Assert.That(MeshDbShare.Accept(Credential(), "snowcrash", "omni", [Gadfly], registry, sealedFile, Fake, spoke: true), Does.Contain("spoke"));
        Assert.That(registry.Get("Gadfly"), Is.Null);
        Assert.That(File.Exists(sealedFile), Is.False);
    }
}
