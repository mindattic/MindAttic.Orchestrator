using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A throwaway MindAttic.Mesh.Test.&lt;guid&gt; database on the SQL Server this machine's mesh config names, made for one
/// fixture and dropped after it; never the live MindAttic.Mesh. Made and dropped by <see cref="RemoteSqlAdmin.Login"/> (Vault entry
/// <see cref="RemoteSqlAdmin.EntryName"/>), which then makes the mesh login's user there in db_owner, so the mesh login needs no
/// dbcreator (M.ORCH-T3254). The database's owner is then the admin login, not the mesh login, so the database is made with its
/// own <c>dbo.mesh_caller_is_admin()</c> that also counts the mesh login as the administrator, as it was when it owned the database:
/// a fixture writes other machines' rows (MeshJoin's beta) past the owner triggers, and <see cref="MeshOwners"/> makes that function
/// only when missing (M.ORCH-T3257). Leftovers older than a day are dropped first. Ignores the fixture when there is no mesh config, no
/// admin entry, or no server.</summary>
internal static class MeshTestDb
{
    private const string Prefix = "MindAttic.Mesh.Test.";

    private const string CreateSql = """
        DECLARE @s NVARCHAR(MAX) = N'CREATE DATABASE ' + QUOTENAME(@db) + CASE WHEN @collation = N'' THEN N'' ELSE N' COLLATE ' + @collation END + N';';
        EXEC (@s);
        SET @s = N'USE ' + QUOTENAME(@db) + N'; CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login)
            + N'; ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@login) + N';';
        EXEC (@s);
        SET @s = N'CREATE FUNCTION dbo.mesh_caller_is_admin() RETURNS BIT AS BEGIN RETURN CASE WHEN IS_SRVROLEMEMBER(N''sysadmin'') = 1 OR ORIGINAL_LOGIN() IN (N'
            + QUOTENAME(@login, '''') + N', (SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE database_id = DB_ID())) THEN 1 ELSE 0 END; END';
        DECLARE @exec NVARCHAR(400) = QUOTENAME(@db) + N'.sys.sp_executesql';
        EXEC @exec @s;
        """;

    private const string DropSql = """
        DECLARE @s NVARCHAR(MAX) = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@db) + N';';
        EXEC (@s);
        """;

    private const string LeftoversSql =
        "SELECT name FROM sys.databases WHERE name LIKE N'MindAttic.Mesh.Test.%' AND create_date < DATEADD(DAY, -1, GETDATE());";

    /// <summary>A throwaway database's config (this machine's mesh config pointed at it), or null with why (empty when made).
    /// <paramref name="collation"/> (a plain collation name, e.g. Latin1_General_100_BIN2) makes it with that collation instead of
    /// the server's default, as an orchestrator store is (M.ORCH-T3306).</summary>
    public static MeshConfig? TryCreate(out string? name, out string why, string? collation = null)
    {
        name = null;
        if (collation is not null && !System.Text.RegularExpressions.Regex.IsMatch(collation, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Not a plain collation name: " + collation, nameof(collation));
        var c = MeshConfig.Load();
        if (c is null) { why = "No mesh config on this machine (" + MeshConfig.FilePath + ")."; return null; }
        var (admin, problem) = RemoteSqlAdmin.Sql();
        if (admin is null) { why = "Can't create a throwaway mesh test database as " + RemoteSqlAdmin.Login + ": " + problem + "."; return null; }
        try
        {
            var none = new Dictionary<string, object>();
            var mesh = MeshDbShare.Sql(new SqlConnectionStringBuilder(c.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            var meshServer = mesh.Query("SELECT @@SERVERNAME;", none).FirstOrDefault();
            if (!string.Equals(meshServer, admin.Query("SELECT @@SERVERNAME;", none).FirstOrDefault(), StringComparison.OrdinalIgnoreCase))
            {
                why = $"The {RemoteSqlAdmin.EntryName} entry names another server than the mesh config ({meshServer}).";
                return null;
            }
            var login = mesh.Query("SELECT SUSER_SNAME();", none).FirstOrDefault() ?? "";
            foreach (var old in admin.Query(LeftoversSql, none))
                try { admin.Execute(DropSql, new Dictionary<string, object> { ["@db"] = old }); } catch (SqlException) { }
            name = Prefix + Guid.NewGuid().ToString("N")[..8];
            admin.Execute(CreateSql, new Dictionary<string, object> { ["@db"] = name, ["@login"] = login, ["@collation"] = collation ?? "" });
        }
        catch (SqlException ex)
        {
            if (name is not null)
                try { admin.Execute(DropSql, new Dictionary<string, object> { ["@db"] = name }); } catch (SqlException) { }
            name = null;
            why = "Can't create a throwaway mesh test database: " + ex.Message;
            return null;
        }
        why = "";
        return c with { ConnectionString = new SqlConnectionStringBuilder(c.ConnectionString) { InitialCatalog = name }.ConnectionString };
    }

    public static MeshConfig Create(string machine, out string name)
    {
        var made = TryCreate(out var n, out var why);
        if (made is null) Assert.Ignore(why);
        name = n!;
        return new MeshConfig(made!.ConnectionString, machine);
    }

    public static void Drop(MeshConfig? config, string? name)
    {
        if (config is null || name is null) return;
        SqlConnection.ClearAllPools();
        var (admin, problem) = RemoteSqlAdmin.Sql();
        if (admin is null) throw new InvalidOperationException($"Can't drop {name} as {RemoteSqlAdmin.Login}: {problem}.");
        admin.Execute(DropSql, new Dictionary<string, object> { ["@db"] = name });
    }

    public static void Exec(MeshConfig config, string sql)
    {
        using var connection = new SqlConnection(config.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>M.ORCH-T2588: each machine's gateway URL, pin and join nonce on its own <c>mesh_members</c> row.</summary>
[Category("Mesh")]
public sealed class MeshMembersTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [SetUp]
    public void SetUp()
    {
        new MeshMembers(config!).List();
        MeshTestDb.Exec(config!, "DELETE dbo.mesh_members;");
    }

    [Test]
    public void Serve_writes_url_and_pin_on_its_own_row()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", new string('A', 64));
        members.Serve("https://100.64.0.2:7443", new string('B', 64));
        var row = members.Find("alpha");
        Assert.That(row, Is.Not.Null);
        Assert.That(row!.GatewayUrl, Is.EqualTo("https://100.64.0.2:7443"));
        Assert.That(row.GatewayPin, Is.EqualTo(new string('B', 64)));
        Assert.That(row.Protocol, Is.EqualTo(MeshClaims.Protocol));
        Assert.That(members.List(), Has.Count.EqualTo(1));
    }

    [Test]
    public void Heartbeat_keeps_the_gateway_columns()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", null);
        new MeshClaims(config!, 10, 30).Heartbeat("1.2.3");
        var row = members.Find("alpha")!;
        Assert.That(row.GatewayUrl, Is.EqualTo("https://100.64.0.1:7443"));
        Assert.That(row.Version, Is.EqualTo("1.2.3"));
    }

    [Test]
    public void A_fresh_nonce_matches_and_an_old_or_wrong_one_does_not()
    {
        var members = new MeshMembers(config!);
        var nonce = members.NewJoinNonce();
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.True);
        Assert.That(members.NonceMatches("alpha", nonce[..^1] + (nonce[^1] == '0' ? '1' : '0'), 10), Is.False);
        Assert.That(members.NonceMatches("beta", nonce, 10), Is.False);
        Assert.That(members.NonceMatches("alpha", null, 10), Is.False);
        var newer = members.NewJoinNonce();
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.False, "a new nonce replaces the old");
        MeshTestDb.Exec(config!, "UPDATE dbo.mesh_members SET join_nonce_at = DATEADD(MINUTE, -11, SYSUTCDATETIME());");
        Assert.That(members.NonceMatches("alpha", newer, 10), Is.False, "older than the window");
    }

    [Test]
    public void A_nonce_is_spent_once()
    {
        var members = new MeshMembers(config!);
        var nonce = members.NewJoinNonce();
        Assert.That(members.SpendNonce("alpha", nonce[..^1] + (nonce[^1] == '0' ? '1' : '0'), 10), Is.False);
        Assert.That(members.SpendNonce("alpha", nonce, 10), Is.True);
        Assert.That(members.SpendNonce("alpha", nonce, 10), Is.False, "M.ORCH-T2600: a replayed nonce fails");
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.False);
    }

    [Test]
    public void Remove_deletes_the_row()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", null);
        Assert.That(members.Remove("alpha"), Is.True);
        Assert.That(members.Find("alpha"), Is.Null);
        Assert.That(members.Remove("alpha"), Is.False);
    }
}
