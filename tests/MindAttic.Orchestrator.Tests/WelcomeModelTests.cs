using MindAttic.Orchestrator.Setup;
using MindAttic.Orchestrator.Ui;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Welcome in Core (M.ORCH-T4058): the status over a fixture machine, a step's note and recheck, one step at a
/// time, the first repo's name rule, and the build's events with the apps question; nothing is installed, signed in or cloned.</summary>
public sealed class WelcomeModelTests
{
    private string root = "";

    [SetUp]
    public void MakeRoot() => root = Directory.CreateTempSubdirectory("welcome-model-").FullName;

    [TearDown]
    public void DropRoot()
    {
        try { Directory.Delete(root, true); }
        catch (IOException) { }
    }

    private WelcomeMachine Machine(IReadOnlyList<SetupTools.Tool>? missing = null, bool gitHub = true, bool claude = true) => new()
    {
        Missing = () => missing ?? [],
        GitHubSignedIn = () => gitHub,
        WorkspaceRoot = () => root,
        ClaudeSignedIn = () => claude,
        Find = exe => exe,
        Run = (_, _, _) => Task.FromResult((0, "set")),
        RunVisible = _ => Task.FromResult(0),
        SaveWorkspaceRoot = _ => null,
        SignIn = email => $"Signed in as {email}.",
        Reveal = _ => { },
        CloneWorkspace = (_, _) => Task.FromResult(new BootstrapResult(0, 0, [])),
        Manifest = _ => null,
        Apps = _ => [],
        InstallApps = (_, _) => Task.FromResult<IReadOnlyList<string>>([]),
    };

    [Test]
    public async Task The_status_names_the_missing_tools_and_an_empty_workspace()
    {
        var model = new WelcomeModel(Machine([new("the GitHub CLI", "gh", ""), new("Claude Code", "claude", "")], gitHub: true, claude: false));

        var status = await model.RefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(status.MissingTools, Is.EqualTo(new[] { "the GitHub CLI", "Claude Code" }));
            Assert.That(status.ClaudeMissing, Is.True);
            Assert.That(status.GitHubSignedIn, Is.False, "gh is missing, so it isn't asked");
            Assert.That(status.WorkspaceRoot, Is.EqualTo(root));
            Assert.That(status.WorkspaceEmpty, Is.True);
            Assert.That(status.ClaudeSignedIn, Is.False);
            Assert.That(status.FirstRepo, Is.Null);
            Assert.That(status.Needed, Is.True);
        });
    }

    [Test]
    public async Task A_git_repo_already_in_the_workspace_is_the_first_repo()
    {
        Directory.CreateDirectory(Path.Combine(root, "Mine", ".git"));
        var model = new WelcomeModel(Machine());

        var status = await model.RefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(status.WorkspaceEmpty, Is.False);
            Assert.That(status.FirstRepo, Is.EqualTo(Path.Combine(root, "Mine")));
            Assert.That(status.Needed, Is.False);
        });
    }

    [Test]
    public async Task Installing_runs_the_missing_tools_installers_and_says_so()
    {
        string? script = null;
        var model = new WelcomeModel(Machine([new("git", "git", "install git"), new("Python 3", "python", "install python")]) with
        {
            RunVisible = s => { script = s; return Task.FromResult(0); },
        });
        var changes = 0;
        model.Changed += () => changes++;

        Assert.That(await model.InstallToolsAsync(), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(script, Is.EqualTo("install git\ninstall python"));
            Assert.That(model.Note, Is.EqualTo("Tools installed."));
            Assert.That(model.Busy, Is.False);
            Assert.That(changes, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task A_second_step_waits_for_the_first()
    {
        var gate = new TaskCompletionSource<int>();
        var model = new WelcomeModel(Machine() with { RunVisible = _ => gate.Task });

        var first = model.ConnectGitHubAsync();
        Assert.That(model.Busy, Is.True);
        Assert.That(await model.SignInClaudeAsync("a@b.com"), Is.False);
        gate.SetResult(1);

        Assert.That(await first, Is.True);
        Assert.That(model.Note, Does.StartWith("GitHub isn't connected yet"));
    }

    [Test]
    public async Task Signing_in_needs_a_whole_email_and_a_step_that_throws_is_said()
    {
        var model = new WelcomeModel(Machine() with { SignIn = _ => throw new InvalidOperationException("no browser") });

        await model.SignInClaudeAsync("not an email");
        Assert.That(model.Note, Is.EqualTo("Type your Claude account's whole email first."));

        await model.SignInClaudeAsync("new@company.com");
        Assert.That(model.Note, Is.EqualTo("That didn't finish: no browser"));
    }

    [Test]
    public async Task An_empty_workspace_gets_a_readme_and_is_saved()
    {
        string? saved = null;
        var model = new WelcomeModel(Machine() with { SaveWorkspaceRoot = f => { saved = f; return null; } });

        await model.StartEmptyWorkspaceAsync(root);

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(root, "README.md")), Is.True);
            Assert.That(saved, Is.EqualTo(root));
            Assert.That(model.Status.WorkspaceEmpty, Is.False);
        });
    }

    [Test]
    public async Task The_first_repo_is_created_committed_and_opened()
    {
        var ran = new List<string>();
        string? opened = null;
        var model = new WelcomeModel(Machine() with
        {
            Run = (exe, args, _) => { ran.Add(exe + " " + string.Join(' ', args)); return Task.FromResult((0, "set")); },
            Reveal = dir => opened = dir,
        });

        await model.CreateFirstRepoAsync("bad name", true, null);
        Assert.That(ran, Is.Empty);
        Assert.That(model.CreatedRepo, Is.Null);

        await model.CreateFirstRepoAsync(" Mine ", true, "My code");

        Assert.Multiple(() =>
        {
            Assert.That(ran[0], Is.EqualTo("gh repo create Mine --private --clone --description My code"));
            Assert.That(ran[^1], Is.EqualTo("git push -u origin main"));
            Assert.That(model.CreatedRepo, Is.EqualTo("Mine"));
            Assert.That(opened, Is.EqualTo(Path.Combine(root, "Mine")));
            Assert.That(File.ReadAllText(Path.Combine(root, "Mine", "README.md")), Is.EqualTo("# Mine\n\nHello World\n"));
            Assert.That(model.Status.FirstRepo, Is.EqualTo(Path.Combine(root, "Mine")));
        });
    }

    [TestCase("Mine", true)]
    [TestCase("a.b-c_d", true)]
    [TestCase("", false)]
    [TestCase("..", false)]
    [TestCase("two words", false)]
    public void A_repo_name_is_letters_digits_dot_dash_and_underscore(string name, bool ok) =>
        Assert.That(WelcomeModel.IsRepoName(name), Is.EqualTo(ok));

    [Test]
    public async Task The_build_says_its_lines_the_result_with_retries_and_asks_about_the_apps()
    {
        var events = new List<WelcomeBuildEvent>();
        string? saved = null;
        WelcomeModel? model = null;
        model = new WelcomeModel(Machine() with
        {
            CloneWorkspace = (_, progress) => { progress.Report("A: cloned"); return Task.FromResult(new BootstrapResult(1, 2, ["B: denied"])); },
            Manifest = f => new WorkspaceManifest(f, [new("A", "https://x/a.git"), new("B", "https://x/b.git")]),
            SaveWorkspaceRoot = f => { saved = f; return null; },
            Apps = _ => ["A"],
            InstallApps = (_, progress) => { progress.Report("A: installed"); return Task.FromResult<IReadOnlyList<string>>(["A: exit 1"]); },
        });

        var built = await model.BuildAsync(root, e =>
        {
            events.Add(e);
            if (e.Kind == WelcomeBuildEvent.AskAppsKind) Assert.That(model.AnswerApps(true), Is.True);
        });

        Assert.Multiple(() =>
        {
            Assert.That(built, Is.True);
            Assert.That(saved, Is.EqualTo(root));
            Assert.That(events.Select(e => e.Kind), Is.EqualTo(new[] { "line", "cloned", "askApps", "line", "appsDone" }));
            Assert.That(events[0].Text, Is.EqualTo("A: cloned"));
            Assert.That((events[1].Cloned, events[1].AlreadyThere), Is.EqualTo((1, 2)));
            Assert.That(events[1].Failed, Is.EqualTo(new[] { "B: denied" }));
            Assert.That(events[1].Retries, Is.EqualTo(new[] { $"git clone https://x/b.git \"{Path.Combine(root, "B")}\"" }));
            Assert.That(events[2].Apps, Is.EqualTo(new[] { "A" }));
            Assert.That(events[4].Failed, Is.EqualTo(new[] { "A: exit 1" }));
            Assert.That(model.AnswerApps(true), Is.False, "nothing is asking once the build is done");
            Assert.That(model.Busy, Is.False);
        });
    }

    [Test]
    public async Task A_build_that_fails_says_why_and_saves_nothing()
    {
        var events = new List<WelcomeBuildEvent>();
        var saved = false;
        var model = new WelcomeModel(Machine() with
        {
            CloneWorkspace = (_, _) => throw new InvalidOperationException("git isn't installed"),
            SaveWorkspaceRoot = _ => { saved = true; return null; },
        });

        Assert.That(await model.BuildAsync(root, events.Add), Is.False);

        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.False);
            Assert.That(events.Single().Kind, Is.EqualTo(WelcomeBuildEvent.ErrorKind));
            Assert.That(events.Single().Message, Is.EqualTo("git isn't installed"));
        });
    }
}
