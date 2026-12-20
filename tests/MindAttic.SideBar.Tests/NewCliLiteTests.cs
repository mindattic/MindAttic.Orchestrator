using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5344, M.ORCH-T5490: a Lite CLI is a chat on any login (the API key's needs its Vault key); never a terminal, a command line or an elevated start.</summary>
public sealed class NewCliLiteTests
{
    private static readonly IReadOnlyList<CliProviderChoice> NoProviders = [];

    private Func<string?> _liteKey = null!;

    [SetUp]
    public void StubTheVaultKey()
    {
        _liteKey = NewCli.LiteKey;
        NewCli.LiteKey = () => "sk-ant-test";
    }

    [TearDown]
    public void RestoreTheVaultKey() => NewCli.LiteKey = _liteKey;

    private static NewCliCommand Lite(string login = ApiKeyPerson.Email) => new(login, "Repo") { Provider = Providers.Lite };

    [TestCase("Lite")]
    [TestCase("lite")]
    [TestCase("LITE")]
    public void IsLite_matches_the_provider_in_any_case(string provider) => Assert.That(NewCli.IsLite(provider), Is.True);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Claude")]
    [TestCase("Codex")]
    public void IsLite_is_false_for_every_other_provider(string? provider) => Assert.That(NewCli.IsLite(provider), Is.False);

    [Test]
    public void A_Lite_chat_on_the_API_key_login_is_allowed_even_though_no_launcher_lists_it()
    {
        Assert.That(NewCli.Problems(Lite(), NoProviders), Is.Empty);
        Assert.That(NewCli.Problems(Lite() with { Kind = NewCli.Chat }, NoProviders), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void A_Lite_CLI_with_no_Vault_key_is_refused_with_its_reason(string? key)
    {
        NewCli.LiteKey = () => key;
        Assert.That(NewCli.Problems(Lite(), NoProviders), Has.Some.Contain("none is set"));
    }

    [Test]
    public void A_Lite_CLI_on_a_member_login_needs_no_Vault_key()
    {
        // M.ORCH-T5490: a member's CliLite runs Claude Code on that login's plan, so neither the API key login nor its key is needed.
        NewCli.LiteKey = () => null;
        Assert.That(NewCli.Problems(Lite("a@b.com"), NoProviders), Is.Empty);
    }

    [Test]
    public void A_Lite_CLI_as_a_terminal_a_command_line_or_elevated_is_refused()
    {
        Assert.That(NewCli.Problems(Lite() with { Kind = NewCli.Terminal }, NoProviders), Has.Some.Contain("chat only"));
        Assert.That(NewCli.Problems(Lite() with { CommandLine = "node x.js" }, NoProviders), Has.Some.Contain("chat only"));
        Assert.That(NewCli.Problems(Lite() with { Elevated = true }, NoProviders), Has.Some.Contain("chat only"));
    }

    [Test]
    public void Lite_is_a_chat_provider()
    {
        Assert.That(NewCli.IsChatProvider(Providers.Lite), Is.True);
        Assert.That(NewCli.ChatProviderOf("lite"), Is.EqualTo(Providers.Lite));
    }
}
