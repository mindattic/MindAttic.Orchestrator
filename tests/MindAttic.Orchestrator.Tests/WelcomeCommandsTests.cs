using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using BuildSaid = MindAttic.Orchestrator.Ui.WelcomeBuildEvent;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Welcome over the contract (M.ORCH-T4199): the slice follows the model's reads, a build is started off the caller
/// and said as welcome.build events, a second one is refused while it runs, and every cmd.welcome.* is handled in Core.</summary>
[TestFixture]
public sealed class WelcomeCommandsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private WelcomeMachine Machine(bool claude = true) => new()
    {
        Missing = () => [],
        GitHubSignedIn = () => true,
        WorkspaceRoot = temps.New,
        ClaudeSignedIn = () => claude,
    };

    [Test]
    public async Task The_slice_follows_a_recheck()
    {
        var welcome = new WelcomeCommands(new WelcomeModel(Machine(claude: false)));
        var changes = 0;
        welcome.Source.Changed += () => changes++;

        Assert.That(await welcome.RecheckAsync(), Is.True);

        Assert.That(changes, Is.GreaterThan(0));
        Assert.That(welcome.Source.Value.Status.GitHubSignedIn, Is.True);
        Assert.That(welcome.Source.Value.Status.ClaudeSignedIn, Is.False);
        Assert.That(welcome.Source.Value.Needed, Is.True);
        Assert.That(welcome.Source.Value.Busy, Is.False);
    }

    [Test]
    public async Task A_build_is_said_as_events_and_a_second_is_refused_while_it_runs()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var machine = Machine() with
        {
            CloneWorkspace = async (_, progress) =>
            {
                progress.Report("cloning");
                running.SetResult();
                await gate.Task;
                throw new InvalidOperationException("no manifest");
            },
        };
        var welcome = new WelcomeCommands(new WelcomeModel(machine));
        var said = new List<(string Name, BuildSaid Event)>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        welcome.Published += (name, e) =>
        {
            lock (said) said.Add((name, (BuildSaid)e));
            if (((BuildSaid)e).Kind == BuildSaid.ErrorKind) ended.SetResult();
        };

        Assert.That(welcome.StartBuild(temps.New()), Is.True);
        await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(welcome.StartBuild(temps.New()), Is.False);
        Assert.That(await welcome.RecheckAsync(), Is.False);
        gate.SetResult();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));

        lock (said)
        {
            Assert.That(said.Select(s => s.Name).Distinct(), Is.EqualTo(new[] { WelcomeCommands.BuildEvent }));
            Assert.That(said.Select(s => s.Event.Kind), Is.EqualTo(new[] { BuildSaid.Line, BuildSaid.ErrorKind }));
            Assert.That(said[^1].Event.Message, Is.EqualTo("no manifest"));
        }
    }

    [Test]
    public void Every_welcome_command_is_handled_in_Core()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });

        foreach (var name in new[]
                 {
                     WelcomeRecheckCommand.Name, WelcomeInstallToolsCommand.Name, WelcomeConnectGitHubCommand.Name, WelcomeSignInClaudeCommand.Name,
                     WelcomeStartEmptyWorkspaceCommand.Name, WelcomeUseWorkspaceCommand.Name, WelcomeCreateRepoCommand.CommandName,
                     WelcomeBuildCommand.Name, WelcomeAnswerAppsCommand.Name,
                 })
            Assert.That(model.Commands.Find(name)?.Handled, Is.True, name);
    }

    [Test]
    public async Task A_blank_folder_and_a_bad_repo_name_are_refused()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });

        Assert.That((await model.Commands.InvokeAsync(WelcomeBuildCommand.Name, new WelcomeBuildCommand(" "))).Ok, Is.False);
        Assert.That((await model.Commands.InvokeAsync(WelcomeCreateRepoCommand.CommandName, new WelcomeCreateRepoCommand("not a name!", true, null))).Ok, Is.False);
    }
}
