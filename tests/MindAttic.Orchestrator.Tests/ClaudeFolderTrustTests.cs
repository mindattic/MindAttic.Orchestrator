using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Claude's folder trust recorded before a CLI starts (M.ORCH-T3534): a checkout in the workspace is trusted in the
/// login's .claude.json, anything outside it is left to ask. Every file is a scratch one, never ~/.claude.json.</summary>
public sealed class ClaudeFolderTrustTests
{
    private readonly TempDirs temps = new();
    private string dir = "";
    private string Workspace => Path.Combine(dir, "Projects", "MindAttic");
    private string Checkout => Path.Combine(Workspace, "MindAttic.Orchestrator");
    private string ConfigPath => Path.Combine(dir, ".claude.json");

    [SetUp]
    public void SetUp()
    {
        dir = temps.New();
        Directory.CreateDirectory(Checkout);
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private JsonObject Config() => (JsonObject)JsonNode.Parse(File.ReadAllText(ConfigPath))!;

    private static bool? TrustOf(JsonObject config, string key) =>
        config["projects"]?[key]?["hasTrustDialogAccepted"]?.GetValue<bool>();

    [Test]
    public void A_chats_folder_is_trusted_in_its_logins_claude_json_before_it_starts()
    {
        File.WriteAllText(ConfigPath, """{ "projects": {} }""");
        var launch = new ClaudeLaunch("claude.exe", Checkout, new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = dir }, ClaudeLaunchEnv.Token, ClaudeLaunchEnv.SettingSources);

        Assert.That(ClaudeFolderTrust.BeforeStart(launch, Workspace), Is.True);

        Assert.That(TrustOf(Config(), Checkout.Replace('\\', '/')), Is.True);
    }

    [Test]
    public void A_checkout_inside_the_workspace_is_trusted_under_its_forward_slash_key()
    {
        File.WriteAllText(ConfigPath, """{ "numStartups": 3, "projects": {} }""");

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.True);

        Assert.That(TrustOf(Config(), Checkout.Replace('\\', '/')), Is.True);
    }

    [Test]
    public void A_folder_outside_the_workspace_is_left_untouched()
    {
        var outside = Path.Combine(dir, "Elsewhere", "Repo");
        Directory.CreateDirectory(outside);
        const string original = """{ "projects": {} }""";
        File.WriteAllText(ConfigPath, original);

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, outside, Workspace), Is.False);
        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Workspace + "Other", Workspace), Is.False, "a sibling sharing the root's prefix");

        Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo(original));
    }

    [Test]
    public void Every_other_key_is_kept()
    {
        var key = Checkout.Replace('\\', '/');
        File.WriteAllText(ConfigPath, $$"""
            {
              "oauthAccount": { "emailAddress": "someone@example.com" },
              "customApiKeyResponses": { "approved": ["abc"], "rejected": [] },
              "bigNumber": 12345678901234567890,
              "projects": {
                "D:/Other": { "allowedTools": ["Bash"], "hasTrustDialogAccepted": false },
                "{{key}}": { "allowedTools": ["Read"], "lastCost": 1.5 }
              }
            }
            """);

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.True);

        var config = Config();
        Assert.Multiple(() =>
        {
            Assert.That(config["oauthAccount"]?["emailAddress"]?.GetValue<string>(), Is.EqualTo("someone@example.com"));
            Assert.That(config["customApiKeyResponses"]?["approved"]?[0]?.GetValue<string>(), Is.EqualTo("abc"));
            Assert.That(File.ReadAllText(ConfigPath), Does.Contain("12345678901234567890"));
            Assert.That(TrustOf(config, "D:/Other"), Is.False);
            Assert.That(config["projects"]?["D:/Other"]?["allowedTools"]?[0]?.GetValue<string>(), Is.EqualTo("Bash"));
            Assert.That(TrustOf(config, key), Is.True);
            Assert.That(config["projects"]?[key]?["allowedTools"]?[0]?.GetValue<string>(), Is.EqualTo("Read"));
            Assert.That(config["projects"]?[key]?["lastCost"]?.GetValue<double>(), Is.EqualTo(1.5));
        });
    }

    [Test]
    public void An_already_trusted_folder_leaves_the_file_as_it_was()
    {
        var original = new JsonObject
        {
            ["projects"] = new JsonObject { [Checkout] = new JsonObject { ["hasTrustDialogAccepted"] = true } },
        }.ToJsonString();
        File.WriteAllText(ConfigPath, original);

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.False, "trusted under the backslash key older Claude Codes wrote");
        Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo(original));
    }

    [Test]
    public void A_missing_file_is_left_missing()
    {
        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.False);

        Assert.That(File.Exists(ConfigPath), Is.False, "a file made here would hold no oauthAccount or customApiKeyResponses");
    }

    [Test]
    public void An_empty_file_is_left_as_it_is()
    {
        File.WriteAllText(ConfigPath, "");

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.False);

        Assert.That(File.ReadAllText(ConfigPath), Is.Empty);
    }

    [Test]
    public void A_login_and_its_key_choices_survive_the_trust_write()
    {
        File.WriteAllText(ConfigPath, """
            {
              "oauthAccount": { "accountUuid": "acc", "emailAddress": "someone@example.com", "organizationType": "claude_max" },
              "customApiKeyResponses": { "approved": [], "rejected": ["abcdefghijklmnopqrst"] }
            }
            """);

        Assert.That(ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace), Is.True);

        var (login, choice) = MindAttic.Orchestrator.Billing.ClaudeKeyChoice.Read(ConfigPath, "abcdefghijklmnopqrst");
        Assert.That((login?.Email, login?.Plan, choice), Is.EqualTo(("someone@example.com", "Claude Max", MindAttic.Orchestrator.Billing.KeyChoice.Rejected)));
    }

    [Test]
    public void A_missing_config_folder_is_left_missing()
    {
        var path = Path.Combine(dir, "no-such-login", ".claude.json");

        Assert.That(ClaudeFolderTrust.Record(path, Checkout, Workspace), Is.False);
        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public void A_file_that_is_not_a_json_object_is_left_as_it_is()
    {
        File.WriteAllText(ConfigPath, "not json");

        Assert.Throws<InvalidDataException>(() => ClaudeFolderTrust.Record(ConfigPath, Checkout, Workspace));
        Assert.That(File.ReadAllText(ConfigPath), Is.EqualTo("not json"));
    }

    [Test]
    public void Only_a_claude_command_line_counts_as_starting_claude()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClaudeFolderTrust.StartsClaude("claude --model x \"hi\""), Is.True);
            Assert.That(ClaudeFolderTrust.StartsClaude("\"C:\\Users\\x\\.local\\bin\\claude.exe\" --resume abc"), Is.True);
            Assert.That(ClaudeFolderTrust.StartsClaude("codex --yolo"), Is.False);
            Assert.That(ClaudeFolderTrust.StartsClaude("powershell.exe -NoLogo -EncodedCommand abc"), Is.False);
        });
    }

    [Test]
    public void A_claude_launch_spec_names_its_logins_config()
    {
        var spec = new CliLaunchSpec { ExePath = "claude", WorkingDirectory = Checkout, RepoFullName = "MindAttic.Orchestrator", ConfigDir = dir };

        Assert.That(spec.ToTermLaunchSpec().ClaudeConfigPath, Is.EqualTo(ConfigPath));
    }

    [Test]
    public void A_claude_launch_spec_removes_every_variable_that_outranks_its_login()
    {
        var spec = new CliLaunchSpec { ExePath = "claude", WorkingDirectory = Checkout, RepoFullName = "MindAttic.Orchestrator", ConfigDir = dir };

        var environment = spec.ToTermLaunchSpec().Environment;

        Assert.Multiple(() =>
        {
            foreach (var variable in LoginTokens.Outranking)
                Assert.That(environment.TryGetValue(variable, out var value) && value is null, Is.True, variable + " is removed");
        });
    }

    [Test]
    public void A_subscription_claude_pane_starts_without_an_api_key()
    {
        var request = new PaneRequest("SE: Repo", Checkout)
        {
            Command = ["claude"], Repo = "Repo", DirectClaude = true, ConfigDir = Path.Combine(dir, ".claude-accounts", "someone@example.com"),
        };

        var environment = TermLaunchSpec.From(request).Environment;

        Assert.Multiple(() =>
        {
            Assert.That(request.UsesApiKey, Is.False);
            foreach (var variable in LoginTokens.Outranking)
                Assert.That(environment.TryGetValue(variable, out var value) && value is null, Is.True, variable + " is removed");
        });
    }

    [Test]
    public void A_pane_that_is_not_claude_keeps_its_environment_as_it_was()
    {
        var request = new PaneRequest("Shell", Checkout) { Command = ["pwsh"] };

        Assert.That(TermLaunchSpec.From(request).Environment, Is.Empty);
    }
}
