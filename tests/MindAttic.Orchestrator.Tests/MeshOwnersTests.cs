using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2600: a machine's login writes only its own rows. The tests run as one SQL login, which owns the throwaway
/// database (an administrator to the triggers), so this fixture swaps <c>dbo.mesh_caller()</c> for a session value and
/// <c>dbo.mesh_caller_is_admin()</c> for 0: the triggers' rules are tested with the identity a real node gets from
/// <c>ORIGINAL_LOGIN()</c> stood in for.</summary>
[Category("Mesh")]
public sealed class MeshOwnersTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        config = MeshTestDb.Create("alpha", out database!);
        new MeshMembers(config).List();
        new MeshLogins(config).Read();
        MeshTestDb.Exec(config, "ALTER FUNCTION dbo.mesh_caller() RETURNS NVARCHAR(128) AS BEGIN RETURN CONVERT(NVARCHAR(128), SESSION_CONTEXT(N'mesh_test_login')); END");
        MeshTestDb.Exec(config, "ALTER FUNCTION dbo.mesh_caller_is_admin() RETURNS BIT AS BEGIN RETURN 0; END");
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [SetUp]
    public void SetUp()
    {
        As(null, "DELETE dbo.mesh_members; DELETE dbo.mesh_logins;");
        foreach (var m in new[] { "alpha", "beta" })
            As("mesh_" + m, $"INSERT dbo.mesh_members (machine, protocol, joined, last_seen, join_nonce, join_nonce_at) VALUES (N'{m}', 1, SYSUTCDATETIME(), SYSUTCDATETIME(), N'AB', SYSUTCDATETIME());");
    }

    [Test]
    public void A_machine_writes_its_own_row() =>
        Assert.That(As("MESH_ALPHA", "UPDATE dbo.mesh_members SET gateway_url = N'https://100.64.0.1:7443' WHERE machine = N'alpha';"), Is.EqualTo(1));

    [Test]
    public void Another_machines_row_is_refused_and_left_as_it_was()
    {
        var ex = Assert.Throws<SqlException>(() => As("mesh_beta", "UPDATE dbo.mesh_members SET gateway_url = N'https://evil:7443', join_nonce = N'CD' WHERE machine = N'alpha';"));
        Assert.That(ex!.Number, Is.EqualTo(51000));
        Assert.That(Scalar("SELECT join_nonce FROM dbo.mesh_members WHERE machine = N'alpha';"), Is.EqualTo("AB"));
        Assert.Throws<SqlException>(() => As("mesh_beta", "UPDATE dbo.mesh_members SET join_nonce = N'CD' WHERE machine = N'alpha';"), "writing a nonce isn't spending one");
        Assert.Throws<SqlException>(() => As("mesh_beta", "UPDATE dbo.mesh_members SET last_seen = SYSUTCDATETIME() WHERE machine = N'alpha';"));
        Assert.Throws<SqlException>(() => As(null, "UPDATE dbo.mesh_members SET last_seen = SYSUTCDATETIME() WHERE machine = N'alpha';"), "no identity is nobody's");
    }

    [Test]
    public void No_machine_makes_a_row_in_another_ones_name() =>
        Assert.Throws<SqlException>(() => As("mesh_beta", "INSERT dbo.mesh_members (machine, protocol, joined, last_seen) VALUES (N'gamma', 1, SYSUTCDATETIME(), SYSUTCDATETIME());"));

    [Test]
    public void Any_machine_may_spend_anothers_nonce() =>
        Assert.That(As("mesh_beta", "UPDATE dbo.mesh_members SET join_nonce = NULL, join_nonce_at = NULL WHERE machine = N'alpha' AND join_nonce = N'AB';"), Is.EqualTo(1));

    [Test]
    public void Login_rows_are_their_machines_own()
    {
        Assert.That(As("mesh_alpha", "INSERT dbo.mesh_logins (machine, login, signed_in, published) VALUES (N'alpha', N'a@x', 1, SYSUTCDATETIME());"), Is.EqualTo(1));
        Assert.Throws<SqlException>(() => As("mesh_beta", "INSERT dbo.mesh_logins (machine, login, signed_in, published) VALUES (N'alpha', N'b@x', 1, SYSUTCDATETIME());"));
        Assert.Throws<SqlException>(() => As("mesh_beta", "UPDATE dbo.mesh_logins SET signed_in = 0 WHERE machine = N'alpha';"));
    }

    private int As(string? login, string sql)
    {
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "EXEC sp_set_session_context @key = N'mesh_test_login', @value = @l; " + sql;
        command.Parameters.AddWithValue("@l", (object?)login ?? DBNull.Value);
        return command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
