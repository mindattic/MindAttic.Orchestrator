using System.Text.Json;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The New CLI dialog's command in Core (M.ORCH-T3741): its provider, page kind and model checks, its JSON payload,
/// the providers it offers, where a repo or folder runs, and a start Core leaves to its host.</summary>
[TestFixture]
public sealed class NewCliTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = static _ => null,
        };
    }

    private static readonly IReadOnlyList<CliProviderChoice> Providers =
        [new("Claude", "Claude Code", ["claude-sonnet-5-5"]), new("Codex", "OpenAI Codex", []), new("Kimi", "Kimi Code", [])];

    [Test]
    public void A_known_provider_terminal_or_chat_for_Claude_passes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo"), Providers), Is.Empty);
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Provider = "codex", Kind = NewCli.Terminal }, Providers), Is.Empty);
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Kind = NewCli.Chat, Model = "claude-opus-4-8", Elevated = true }, Providers), Is.Empty);
        });
    }

    [Test]
    public void An_unknown_provider_a_chat_off_Claude_a_bad_kind_or_model_is_refused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Provider = "Nope" }, Providers).Single(), Does.Contain("Not a provider"));
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Provider = "Kimi", Kind = NewCli.Chat }, Providers).Single(), Does.Contain("Only Claude"));
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Kind = "window" }, Providers).Single(), Does.Contain("page kind"));
            Assert.That(NewCli.Problems(new NewCliCommand("a@b.com", "Repo") { Model = "two words" }, Providers).Single(), Does.Contain("model"));
        });
    }

    [Test]
    public async Task The_contract_payload_binds_every_field_and_a_bad_one_is_refused_before_the_host_runs()
    {
        var commands = NewModel().Commands;
        NewCliCommand? seen = null;
        commands.Handle<NewCliCommand, bool>(NewCliCommand.Name, p => (seen = p) is not null);

        var ok = await commands.InvokeAsync(NewCliCommand.Name, JsonDocument.Parse(
            """{"login":"a@b.com","repo":"D:\\Work","provider":"Claude","model":"claude-opus-4-8","kind":"chat","elevated":true}""").RootElement.Clone());
        var refused = await commands.InvokeAsync(NewCliCommand.Name, JsonDocument.Parse(
            """{"login":"a@b.com","repo":"Repo","provider":"Nope"}""").RootElement.Clone());

        Assert.Multiple(() =>
        {
            Assert.That(ok.Ok, Is.True, string.Join(" ", ok.Problems));
            Assert.That(seen, Is.EqualTo(new NewCliCommand("a@b.com", @"D:\Work") { Provider = "Claude", Model = "claude-opus-4-8", Kind = NewCli.Chat, Elevated = true }));
            Assert.That(refused.Ok, Is.False);
        });
    }

    [Test]
    public void Core_runs_the_start_and_lists_the_providers_so_UiHost_can()
    {
        var commands = NewModel().Commands;

        Assert.Multiple(() =>
        {
            Assert.That(commands.Find(NewCliCommand.Name)?.Handled, Is.True);
            Assert.That(commands.Find(CliProvidersCommand.Name)?.Handled, Is.True);
        });
    }

    [Test]
    public void The_providers_are_the_Launchers_with_their_current_model_first()
    {
        var settings = Path.Combine(temps.New(), "settings.json");
        File.WriteAllText(settings, """{"agentProviders":[{"key":"Claude","name":"Claude Code","runCommand":"claude --model claude-haiku-4-5"}]}""");

        var claude = NewCli.Providers(settings).Single();

        Assert.Multiple(() =>
        {
            Assert.That(claude.Key, Is.EqualTo("Claude"));
            Assert.That(claude.Models[0], Is.EqualTo("claude-haiku-4-5"));
            Assert.That(claude.Models, Has.Count.EqualTo(LauncherProviders.KnownModels["Claude"].Count));
        });
    }

    [Test]
    public void A_folder_runs_as_itself_a_repo_name_at_its_roster_path_anything_else_nowhere()
    {
        var folder = Path.Combine(temps.New(), "Scratch");
        Directory.CreateDirectory(folder);
        IReadOnlyList<RosterProject> Roster() => [new("MindAttic.Orchestrator", @"D:\Projects\MindAttic\MindAttic.Orchestrator", null)];

        Assert.Multiple(() =>
        {
            Assert.That(NewCli.Directory(folder + Path.DirectorySeparatorChar, Roster), Is.EqualTo(("Scratch", folder + Path.DirectorySeparatorChar)));
            Assert.That(NewCli.Directory("mindattic.orchestrator", Roster), Is.EqualTo(("MindAttic.Orchestrator", @"D:\Projects\MindAttic\MindAttic.Orchestrator")));
            Assert.That(NewCli.Directory("Nope", Roster), Is.Null);
            Assert.That(NewCli.Directory(Path.Combine(folder, "missing"), Roster), Is.Null);
        });
    }

    [Test]
    public void A_peer_machine_or_a_chat_isnt_started_here()
    {
        var model = NewModel();

        Assert.Multiple(() =>
        {
            Assert.That(NewCli.Start(model, new NewCliCommand("a@b.com", "Repo", Machine: "Omni")), Is.False);
            Assert.That(NewCli.Start(model, new NewCliCommand("a@b.com", "Repo") { Kind = NewCli.Chat }), Is.False);
        });
    }
    private sealed class FakeStarter(List<string> ran, PeerStart answer) : NewCli.IGatewayStarter
    {
        public Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct)
        {
            ran.Add($"{repo} {login} {prompt}");
            return Task.FromResult(answer);
        }

        public void Dispose() { }
    }

    [Test]
    public async Task Another_machine_starts_it_through_its_gateway_paired_here()
    {
        var model = NewModel();
        model.Store.SaveSettings(new OrchestratorSettings { Gateway = new GatewaySettings { Remotes = [new GatewayRemote { Name = "Omni", Url = "https://omni:7443" }] } });
        var ran = new List<string>();

        var started = await NewCli.StartOnPeerAsync(model, new NewCliCommand("a@b.com", "Repo", Machine: "omni", Prompt: "go"), CancellationToken.None,
            _ => new FakeStarter(ran, new PeerStart(0, "started", "s1")));
        var refused = await NewCli.StartOnPeerAsync(model, new NewCliCommand("a@b.com", "Repo", Machine: "omni"), CancellationToken.None,
            _ => new FakeStarter(ran, new PeerStart(1, "a@b.com is locked")));
        var unpaired = await NewCli.StartOnPeerAsync(model, new NewCliCommand("a@b.com", "Repo", Machine: "Elsewhere"), CancellationToken.None,
            _ => new FakeStarter(ran, new PeerStart(0, "")));

        Assert.That((started, refused, unpaired), Is.EqualTo((true, false, false)));
        Assert.That(ran, Is.EqualTo(new[] { "Repo a@b.com go", "Repo a@b.com " }));
        Assert.That(NewCli.IsPeer(model, "omni"), Is.True);
        Assert.That(NewCli.IsPeer(model, null), Is.False);
        Assert.That(model.MeshFeed.Said[Ui.Dashboard.Sidebar.SidebarRules.SaidKey("Elsewhere", "a@b.com")], Does.Contain("no gateway to Elsewhere"),
            "a peer start's answer stays under the login (M.ORCH-T4061)");
    }
}
