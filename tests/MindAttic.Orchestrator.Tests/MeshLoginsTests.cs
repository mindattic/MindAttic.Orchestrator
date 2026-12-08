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
    public void Only_a_login_missing_on_this_machine_gets_a_sign_in_button()
    {
        var grid = MeshLogins.Grid.From([new("rig", "a@x.com", true), new("laptop", "b@x.com", true)], ["rig", "laptop"]);
        var rows = MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.MeshRows(grid, "RIG", _ => new MindAttic.Components.Wpf.Mvvm.RelayCommand(() => { }));

        var cells = rows.SelectMany(r => r.Cells).ToDictionary(c => (c.Machine, c.Login));
        Assert.That(cells[("rig", "a@x.com")].Text, Is.EqualTo("Signed in"));
        Assert.That(cells[("rig", "b@x.com")].ShowButton, Is.True, "missing here: a button");
        Assert.That(cells[("rig", "b@x.com")].SignIn, Is.Not.Null);
        Assert.That(cells[("laptop", "a@x.com")].ShowButton, Is.False, "missing on another machine: guidance only");
        Assert.That(cells[("laptop", "a@x.com")].ToolTip, Does.Contain("orchestrator login --account a@x.com").And.Contain("LAPTOP"));
    }

    [Test]
    public void Roster_rows_and_the_api_key_get_no_grid_row_so_no_sign_in()
    {
        var grid = MeshLogins.Grid.From(
        [
            new("rig", "a@x.com", true),
            new("laptop", "amy@x.com", false, MeshLogins.RosterPublished),
            new("laptop", Billing.ApiKeyPerson.Email, false, MeshLogins.RosterPublished),
            new("rig", Billing.ApiKeyPerson.Email, true),
        ], ["rig", "laptop"]);

        Assert.That(grid.Logins, Is.EqualTo(new[] { "a@x.com" }), "M.ORCH-T3548: only a login some machine has a folder for");
        Assert.That(new MeshLogins.Row("laptop", "amy@x.com", false, MeshLogins.RosterPublished).IsRoster, Is.True);
        Assert.That(new MeshLogins.Row("laptop", "amy@x.com", false, DateTime.UtcNow).IsRoster, Is.False);
    }

    [Test]
    public void The_unreachable_banner_names_since_when_and_clears_once_back()
    {
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.MeshDownLine(new DateTime(2026, 12, 2, 14, 2, 0)),
            Is.EqualTo("Shared database unreachable since 14:02 - no new tickets"));
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.MeshDownLine(null), Is.Empty);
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

    [Test]
    public void The_global_login_is_published_signed_in_as_its_email_whatever_its_own_folder_says()
    {
        var root = Path.Combine(Path.GetTempPath(), "mesh-logins-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "ryan@x.com"));
            Directory.CreateDirectory(Path.Combine(root, "amy@x.com"));
            var home = Path.Combine(root, "home.json");
            File.WriteAllText(home, JsonSerializer.Serialize(new { oauthAccount = new { accountUuid = "acct-ryan", emailAddress = "Ryan@x.com" } }));

            var here = MeshLogins.Here(new AccountDirs(root, Path.Combine(root, "claude"), home));

            Assert.That(here, Is.EqualTo(new[] { new MeshLogins.Local("amy@x.com", false), new MeshLogins.Local("ryan@x.com", true) }),
                "the global login's folder is signed out, but its tab is signed in from ~/.claude");

            Directory.Delete(Path.Combine(root, "ryan@x.com"));
            Assert.That(MeshLogins.Here(new AccountDirs(root, Path.Combine(root, "claude"), home)),
                Is.EqualTo(new[] { new MeshLogins.Local("amy@x.com", false), new MeshLogins.Local("ryan@x.com", true) }),
                "a global login with no folder of its own is still published");

            File.WriteAllText(home, "{}");
            Assert.That(MeshLogins.Here(new AccountDirs(root, Path.Combine(root, "claude"), home)),
                Is.EqualTo(new[] { new MeshLogins.Local("amy@x.com", false) }), "a signed-out global login adds nothing");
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
    public void A_sidebar_login_with_no_folder_is_published_as_a_roster_row_and_kept_while_its_dashboard_lists_it()
    {
        var gamma = new MeshLogins(config! with { Machine = "gamma" });
        gamma.Publish([new("ryan@x.com", true)]);
        Assert.That(gamma.PublishUsage(
        [
            new("ryan@x.com", "Ryan", 10, 20, null, null),
            new("Amy@x.com", "Amy", null, null, null, null, MeshLogins.StatusLocked),
        ]), Is.True);

        IReadOnlyList<MeshLogins.Row> Gamma() => [.. gamma.Read().Where(r => r.Machine == "gamma").OrderBy(r => r.Login)];
        var rows = Gamma();
        Assert.That(rows.Select(r => (r.Login, r.SignedIn, r.IsRoster, r.Usage?.DisplayName)),
            Is.EqualTo(new[] { ("amy@x.com", false, true, (string?)"Amy"), ("ryan@x.com", true, false, (string?)"Ryan") }));

        gamma.Publish([new("ryan@x.com", true)], rosterSeconds: 600);
        Assert.That(Gamma().Select(r => (r.Login, r.IsRoster)), Is.EqualTo(new[] { ("amy@x.com", true), ("ryan@x.com", false) }),
            "the daemon's pass keeps a roster row its dashboard refreshed");

        gamma.Publish([], rosterSeconds: 600);
        Assert.That(Gamma().Select(r => (r.Login, r.SignedIn, r.IsRoster)), Is.EqualTo(new[] { ("amy@x.com", false, true), ("ryan@x.com", false, true) }),
            "a folder gone while its tab is still listed becomes a signed-out roster row");

        gamma.Publish([]);
        Assert.That(Gamma(), Is.Empty, "without the roster window, only what the daemon lists stays");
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
        Assert.That(columns, Is.EqualTo(new[] { "display_name", "five_hour_pct", "five_hour_resets_at", "login", "machine", "published", "signed_in",
            "status", "usage_at", "weekly_pct", "weekly_resets_at" }),
            "M.ORCH-T2814 added the usage columns and M.ORCH-T3541 the status on purpose; never a token or key");
    }
}
