using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3219: mindattic-01's provisioning login made over ssh, its password only on ssh's standard input and sealed
/// here; never in argv, output, exception text or a log line.</summary>
public sealed class RemoteSqlAdminTests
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
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "remote-sql-admin-" + Guid.NewGuid().ToString("N")));
        registry = new VaultDatabasesFile(Path.Combine(dir, "Databases"));
        sealedFile = Path.Combine(dir, "db-mindattic-01-admin.json");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private sealed class FakeSsh(int exit = 0, Func<string, string>? output = null, bool throws = false)
    {
        public List<(string Server, string Script, string Stdin)> Calls { get; } = [];

        public (int, string) Run(string server, string script, string stdin)
        {
            Calls.Add((server, script, stdin));
            if (throws) throw new IOException("pipe broke after " + stdin.Trim());
            return (exit, output?.Invoke(stdin.Trim()) ?? "ok");
        }
    }

    [Test]
    public void Bootstrap_sends_the_password_only_on_stdin_and_seals_it_as_the_entry()
    {
        var ssh = new FakeSsh();
        var log = new List<string>();
        var (ok, message) = RemoteSqlAdmin.Bootstrap("mindattic-01", "100.78.183.37", 1433, 40, ssh.Run, registry, sealedFile, Fake, log.Add);

        Assert.That(ok, Is.True, message);
        var (server, script, stdin) = ssh.Calls.Single();
        var password = stdin.TrimEnd('\n');
        Assert.That(server, Is.EqualTo("mindattic-01"));
        Assert.That(password, Has.Length.EqualTo(40));
        Assert.That(script, Does.Not.Contain(password));
        Assert.That(message, Does.Not.Contain(password));
        Assert.That(log, Has.None.Contains(password));
        Assert.That(File.ReadAllText(sealedFile), Does.Not.Contain(password));
        Assert.That(File.ReadAllText(registry.FilePath), Does.Not.Contain(password));

        Assert.That(MeshSqlLogin.Read(sealedFile, Fake), Is.EqualTo((RemoteSqlAdmin.Login, password)));
        var entry = registry.Get(RemoteSqlAdmin.EntryName)!;
        Assert.That(entry.Host, Is.EqualTo("100.78.183.37"));
        Assert.That(entry.Database, Is.EqualTo("master"));
        Assert.That(entry.User, Is.EqualTo(RemoteSqlAdmin.Login));
        Assert.That(entry.PasswordFile, Is.EqualTo(sealedFile));
    }

    [Test]
    public void Bootstrap_script_reads_sa_on_the_server_and_keeps_secrets_off_argv()
    {
        var script = RemoteSqlAdmin.BootstrapScript;
        Assert.That(script, Does.Contain("IFS= read -r NEWPW"));
        Assert.That(script, Does.Contain("/etc/gadfly/env"));
        Assert.That(script, Does.Contain("export SQLCMDPASSWORD="));
        Assert.That(script, Does.Not.Contain(" -P "));
        Assert.That(script, Does.Contain("| \"$SQLCMD\""));
        var sql = RemoteSqlAdmin.BootstrapSql("$NEWPW");
        Assert.That(sql, Does.Contain("ALTER SERVER ROLE [dbcreator] ADD MEMBER [mindattic_provisioner]"));
        Assert.That(sql, Does.Contain("ALTER SERVER ROLE [securityadmin] ADD MEMBER [mindattic_provisioner]"));
        Assert.That(sql, Does.Contain("ALTER SERVER ROLE [sysadmin] DROP MEMBER"));
        Assert.That(sql, Does.Not.Contain("[sysadmin] ADD"));
    }

    [Test]
    public void A_failed_ssh_writes_nothing_and_redacts_the_password_from_its_output()
    {
        var ssh = new FakeSsh(exit: 1, output: pw => "sqlcmd: login failed near " + pw);
        var (ok, message) = RemoteSqlAdmin.Bootstrap("mindattic-01", "100.78.183.37", 1433, 40, ssh.Run, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        Assert.That(message, Does.Not.Contain(ssh.Calls.Single().Stdin.Trim()));
        Assert.That(message, Does.Contain("***"));
        Assert.That(File.Exists(sealedFile), Is.False);
        Assert.That(registry.Get(RemoteSqlAdmin.EntryName), Is.Null);
    }

    [Test]
    public void A_throwing_ssh_runner_is_reported_without_the_password()
    {
        var ssh = new FakeSsh(throws: true);
        var (ok, message) = RemoteSqlAdmin.Bootstrap("mindattic-01", "100.78.183.37", 1433, 40, ssh.Run, registry, sealedFile, Fake);

        Assert.That(ok, Is.False);
        Assert.That(message, Does.Not.Contain(ssh.Calls.Single().Stdin.Trim()));
        Assert.That(File.Exists(sealedFile), Is.False);
    }

    [Test]
    public void A_port_other_than_1433_goes_in_the_data_source()
    {
        Assert.That(RemoteSqlAdmin.DataSource("100.78.183.37", 1433), Is.EqualTo("100.78.183.37"));
        Assert.That(RemoteSqlAdmin.DataSource("100.78.183.37", 14330), Is.EqualTo("100.78.183.37,14330"));
    }

    [Test]
    public void Connection_unseals_the_entry_and_is_missing_without_it()
    {
        Assert.That(RemoteSqlAdmin.Sql(registry, Fake).Sql, Is.Null);
        Assert.That(RemoteSqlAdmin.Sql(registry, Fake).Problem, Does.Contain("bootstrap"));

        var ssh = new FakeSsh();
        RemoteSqlAdmin.Bootstrap("mindattic-01", "100.78.183.37", 1433, 40, ssh.Run, registry, sealedFile, Fake);
        var password = ssh.Calls.Single().Stdin.Trim();
        var (connection, problem) = RemoteSqlAdmin.Connection(registry, Fake, 7);
        Assert.That(problem, Is.Null);
        var b = new SqlConnectionStringBuilder(connection);
        Assert.That(b.DataSource, Is.EqualTo("100.78.183.37"));
        Assert.That(b.UserID, Is.EqualTo(RemoteSqlAdmin.Login));
        Assert.That(b.Password, Is.EqualTo(password));
        Assert.That(b.ConnectTimeout, Is.EqualTo(7));
        Assert.That(RemoteSqlAdmin.Sql(registry, Fake).Sql, Is.Not.Null);
    }

    [Test]
    public void Check_prints_version_and_roles_and_fails_a_sysadmin()
    {
        MeshDbShare.LocalSql Sql(params string[] roles) => new((_, _) => { },
            (q, _) => q == RemoteSqlAdmin.VersionSql ? ["Microsoft SQL Server 2022 (RTM)\n\tLinux"] : q == RemoteSqlAdmin.NoAccessSql ? [] : roles);

        var (ok, lines) = RemoteSqlAdmin.Check(Sql("dbcreator", "securityadmin"));
        Assert.That(ok, Is.True);
        Assert.That(lines[0], Is.EqualTo("Server: Microsoft SQL Server 2022 (RTM)"));
        Assert.That(lines[1], Does.Contain("dbcreator, securityadmin"));

        Assert.That(RemoteSqlAdmin.Check(Sql("dbcreator", "securityadmin", "sysadmin")).Ok, Is.False);
        Assert.That(RemoteSqlAdmin.Check(Sql("dbcreator")).Ok, Is.False);
    }

    [Test]
    public void Check_lists_databases_the_login_cant_enter()
    {
        var sql = new MeshDbShare.LocalSql((_, _) => { }, (q, _) =>
            q == RemoteSqlAdmin.VersionSql ? ["Microsoft SQL Server 2022 (RTM)"]
            : q == RemoteSqlAdmin.NoAccessSql ? ["Gadfly", "ThinkTank"]
            : ["dbcreator", "securityadmin"]);

        var (ok, lines) = RemoteSqlAdmin.Check(sql);
        Assert.That(ok, Is.False);
        Assert.That(lines.Last(), Does.Contain("can't enter: Gadfly, ThinkTank"));
        Assert.That(RemoteSqlAdmin.NoAccessSql, Does.Contain("HAS_DBACCESS(name) = 0"));
    }

    [Test]
    public void Bootstrap_makes_the_provisioner_db_owner_of_every_user_database()
    {
        var ssh = new FakeSsh();
        var (ok, _) = RemoteSqlAdmin.Bootstrap("mindattic-01", "100.78.183.37", 1433, 40, ssh.Run, registry, sealedFile, Fake);
        Assert.That(ok, Is.True);

        var script = ssh.Calls.Single().Script;
        Assert.That(script, Does.Contain(RemoteSqlAdmin.DbOwnerEverywhereSql));
        Assert.That(script, Does.Contain("FROM sys.databases WHERE database_id > 4"));
        Assert.That(script, Does.Contain("NOT LIKE N'model[_]%'"));
        Assert.That(script, Does.Contain("ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@l)"));
        Assert.That(script, Does.Contain("IF USER_ID(' + QUOTENAME(@l, '''') + N') IS NULL CREATE USER"));
        foreach (var c in new[] { '$', '`', '"', '\\', '\n' })
            Assert.That(RemoteSqlAdmin.DbOwnerEverywhereSql, Does.Not.Contain(c.ToString()));
    }

    private sealed class FakeStoreSql(bool loginExists = true, string collation = RemoteSqlAdmin.HostStoreCollation)
    {
        public List<(string Sql, IReadOnlyDictionary<string, object> P)> Executed { get; } = [];
        public List<(string Sql, IReadOnlyDictionary<string, object> P)> Queried { get; } = [];

        public MeshDbShare.LocalSql Sql => new((q, p) => Executed.Add((q, p)), (q, p) =>
        {
            Queried.Add((q, p));
            return q == RemoteSqlAdmin.LoginExistsSql ? [loginExists ? "1" : "0"] : q == RemoteSqlAdmin.CollationSql ? [collation] : [];
        });
    }

    // M.ORCH-T3220: the node store made through QUOTENAME with every name a parameter, and no other database touched.
    [Test]
    public void HostStore_makes_the_nodes_database_and_its_mesh_login_db_owner_of_it_only()
    {
        var fake = new FakeStoreSql();
        var (ok, message) = RemoteSqlAdmin.HostStore(fake.Sql, "SnowCrash", "/mnt/orchestrator/");

        Assert.That(ok, Is.True, message);
        var (sql, p) = fake.Executed.Single();
        Assert.That(sql, Is.EqualTo(RemoteSqlAdmin.HostStoreSql));
        Assert.That(p["@db"], Is.EqualTo("MindAttic.Orchestrator.SnowCrash"));
        Assert.That(p["@data"], Is.EqualTo("/mnt/orchestrator/MindAttic.Orchestrator.SnowCrash.mdf"));
        Assert.That(p["@log"], Is.EqualTo("/mnt/orchestrator/MindAttic.Orchestrator.SnowCrash_log.ldf"));
        Assert.That(p["@login"], Is.EqualTo("mesh_SnowCrash"));
        Assert.That(sql, Does.Contain("IF DB_ID(@db) IS NULL"));
        Assert.That(sql, Does.Contain("COLLATE Latin1_General_100_BIN2"));
        Assert.That(sql, Does.Contain("CREATE DATABASE ' + QUOTENAME(@db)"));
        Assert.That(sql, Does.Contain("USE ' + QUOTENAME(@db)"));
        Assert.That(sql, Does.Contain("ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@login)"));
        Assert.That(sql, Does.Not.Contain("SnowCrash").And.Not.Contain("master").And.Not.Contain("MindAttic."));
        Assert.That(System.Text.RegularExpressions.Regex.Matches(sql, @"USE\s").Count, Is.EqualTo(1), "only the node's database is used");
        Assert.That(fake.Queried.SelectMany(q => q.P.Values), Is.All.EqualTo("mesh_SnowCrash").Or.EqualTo("MindAttic.Orchestrator.SnowCrash"));
        Assert.That(message, Does.Contain("mesh_SnowCrash is db_owner"));
    }

    [Test]
    public void HostStore_is_safe_to_run_again()
    {
        var fake = new FakeStoreSql();
        RemoteSqlAdmin.HostStore(fake.Sql, "Omni", "/mnt/orchestrator");
        RemoteSqlAdmin.HostStore(fake.Sql, "Omni", "/mnt/orchestrator");
        Assert.That(fake.Executed, Has.Count.EqualTo(2));
        Assert.That(fake.Executed[0].P, Is.EquivalentTo(fake.Executed[1].P));
        Assert.That(fake.Executed[0].Sql, Does.Contain("IF USER_ID(").And.Contain("ELSE ALTER USER"));
    }

    [Test]
    public void HostStore_makes_nothing_without_the_login_a_bad_folder_or_a_bad_machine()
    {
        var noLogin = new FakeStoreSql(loginExists: false);
        Assert.That(RemoteSqlAdmin.HostStore(noLogin.Sql, "Omni", "/mnt/orchestrator").Ok, Is.False);
        Assert.That(noLogin.Executed, Is.Empty);

        foreach (var folder in new[] { "mnt/orchestrator", "/mnt/a'b", "/mnt/../etc", "/mnt/a b", "/" + new string('a', 120) })
        {
            var fake = new FakeStoreSql();
            Assert.That(RemoteSqlAdmin.HostStore(fake.Sql, "Omni", folder).Ok, Is.False, folder);
            Assert.That(fake.Executed, Is.Empty, folder);
        }

        var badMachine = new FakeStoreSql();
        Assert.That(RemoteSqlAdmin.HostStore(badMachine.Sql, "Omni]; DROP DATABASE x;--", "/mnt/orchestrator").Ok, Is.False);
        Assert.That(badMachine.Executed.Concat(badMachine.Queried), Is.Empty);
    }

    [Test]
    public void HostStore_reports_a_database_with_another_collation()
    {
        var fake = new FakeStoreSql(collation: "SQL_Latin1_General_CP1_CI_AS");
        var (ok, message) = RemoteSqlAdmin.HostStore(fake.Sql, "Omni", "/mnt/orchestrator");
        Assert.That(ok, Is.False);
        Assert.That(message, Does.Contain("SQL_Latin1_General_CP1_CI_AS"));
    }
}
