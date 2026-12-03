using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2593: what a machine publishes about its logins, and the grid every dashboard builds from it.</summary>
public sealed class MeshLoginsGridTests
{
    [Test]
    public void Grid_has_every_machine_and_login_and_a_missing_row_is_not_signed_in()
    {
        var grid = MeshLogins.Grid.From(
            [new("rig", "a@x.com", true), new("rig", "b@x.com", false), new("laptop", "a@x.com", true)],
            ["rig", "laptop", "spare"]);

        Assert.That(grid.Machines, Is.EqualTo(new[] { "laptop", "rig", "spare" }));
        Assert.That(grid.Logins, Is.EqualTo(new[] { "a@x.com", "b@x.com" }));
        Assert.That(grid.IsSignedIn("RIG", "A@x.com"), Is.True);
        Assert.That(grid.IsSignedIn("rig", "b@x.com"), Is.False, "published as signed out");
        Assert.That(grid.IsSignedIn("laptop", "b@x.com"), Is.False, "never published there");
        Assert.That(grid.IsSignedIn("spare", "a@x.com"), Is.False, "a member with no rows");
    }

    [Test]
    public void A_machine_publishes_the_email_and_a_flag_and_nothing_from_the_claude_home()
    {
        Assert.That(typeof(MeshLogins.Local).GetProperties().Select(p => p.Name).Order(), Is.EqualTo(new[] { "Login", "SignedIn" }),
            "the published record carries the email and the flag only");

        var root = Path.Combine(Path.GetTempPath(), "mesh-logins-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string secret = "sk-ant-oat01-SECRET-TOKEN";
            var own = Directory.CreateDirectory(Path.Combine(root, "own@x.com")).FullName;
            File.WriteAllText(Path.Combine(own, ".claude.json"), JsonSerializer.Serialize(new
            {
                oauthAccount = new { accountUuid = "acct-own", emailAddress = "own@x.com", organizationUuid = "org-secret" },
                userID = "user-secret",
            }));
            File.WriteAllText(Path.Combine(own, ".credentials.json"), JsonSerializer.Serialize(new { claudeAiOauth = new { accessToken = secret, refreshToken = secret } }));
            var borrowed = Directory.CreateDirectory(Path.Combine(root, "borrowed@x.com")).FullName;
            File.WriteAllText(Path.Combine(borrowed, ".claude.json"), JsonSerializer.Serialize(new
            {
                oauthAccount = new { accountUuid = "acct-other", emailAddress = "other@x.com" },
            }));
            Directory.CreateDirectory(Path.Combine(root, "out@x.com"));

            var here = MeshLogins.Here(new AccountDirs(root, Path.Combine(root, "claude"), Path.Combine(root, "home.json")));

            Assert.That(here, Is.EqualTo(new[]
            {
                new MeshLogins.Local("borrowed@x.com", false),
                new MeshLogins.Local("out@x.com", false),
                new MeshLogins.Local("own@x.com", true),
            }), "a login signed in as another member counts as not signed in");
            var sent = JsonSerializer.Serialize(here);
            foreach (var leak in new[] { secret, "acct-own", "org-secret", "user-secret", "other@x.com" })
                Assert.That(sent, Does.Not.Contain(leak));
        }
        finally { Directory.Delete(root, true); }
    }
}

/// <summary>M.ORCH-T2593: <c>mesh_logins</c> in a throwaway MindAttic.Mesh.Test.&lt;guid&gt; database.</summary>
[Category("Mesh")]
public sealed class MeshLoginsTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [Test]
    public void Publish_replaces_this_machines_rows_and_leaves_the_others()
    {
        var alpha = new MeshLogins(config!);
        var beta = new MeshLogins(config! with { Machine = "beta" });
        alpha.Publish([new("A@x.com", true), new("b@x.com", false)]);
        beta.Publish([new("a@x.com", false)]);
        alpha.Publish([new("a@x.com", true)]);

        var rows = alpha.Read().OrderBy(r => r.Machine).ThenBy(r => r.Login).Select(r => (r.Machine, r.Login, r.SignedIn));
        Assert.That(rows, Is.EqualTo(new[] { ("alpha", "a@x.com", true), ("beta", "a@x.com", false) }));
    }

    [Test]
    public void The_table_holds_the_email_and_the_flag_only()
    {
        new MeshLogins(config!).Read();
        using var connection = new Microsoft.Data.SqlClient.SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.mesh_logins') ORDER BY name;";
        var columns = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) columns.Add(reader.GetString(0));
        Assert.That(columns, Is.EqualTo(new[] { "login", "machine", "published", "signed_in" }));
    }
}
