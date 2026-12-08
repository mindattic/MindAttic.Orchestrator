using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The commit windows' work in Core (M.ORCH-T4102): each project's changed-file count, a run's per-result events in the
/// order they land (MindAttic.Tickets last) with its totals, Commit + push all's lines, exit code and default message, and a
/// failure of the run contained. Git is a fake runner over empty folders with no ticket database.</summary>
public sealed class CommitRunsTests
{
    private string root = "";

    [SetUp]
    public void SetUp() => root = Directory.CreateTempSubdirectory("commit-runs-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    private RosterProject Project(string name, bool cloned = true)
    {
        var path = Path.Combine(root, name);
        if (cloned) Directory.CreateDirectory(path);
        return new(name, path, null) { NotCloned = !cloned };
    }

    private CommitRuns Runs(IProcessRunner git, params RosterProject[] projects) =>
        new(_ => Task.FromResult<IReadOnlyList<RosterProject>?>(projects), root, git);

    private static List<(string Name, object Payload)> Heard(CommitRuns runs)
    {
        var heard = new List<(string, object)>();
        runs.Published += (name, payload) => { lock (heard) heard.Add((name, payload)); };
        return heard;
    }

    private static ProcessResult Ok(string output = "") => new(0, output, "", false);

    /// <summary>A git where every repo is on main with <paramref name="status"/>'s porcelain lines (by folder name; none: clean and
    /// not ahead) and every other step works.</summary>
    private static FakeGit Git(Func<string, string>? status = null, Func<string, bool>? pushFails = null) => new(args =>
    {
        var repo = Path.GetFileName(args[1]);
        return args[2] switch
        {
            "rev-parse" when args[3] == "--abbrev-ref" => Ok("main\n"),
            "rev-parse" => Ok("abc1234\n"),
            "status" => Ok(status?.Invoke(repo) ?? ""),
            "rev-list" => Ok("0\n"),
            "push" when pushFails?.Invoke(repo) == true => new(1, "", "rejected", false),
            _ => Ok(),
        };
    });

    [Test]
    public async Task Changes_AnswerEachProjectHere_WithItsCount_NullForNoCheckout()
    {
        var git = new FakeGit(args => Path.GetFileName(args[1]) switch
        {
            "A" => Ok(" M one.cs\n?? two.cs\n"),
            "B" => Ok(),
            _ => new(128, "", "not a git repository", false),
        });
        var runs = Runs(git, Project("A"), Project("Gone", cloned: false), Project("B"), Project("C"));

        var changes = await runs.ChangesAsync();

        Assert.That(changes.Select(c => (c.Name, c.Changed)), Is.EqualTo(new (string, int?)[] { ("A", 2), ("B", 0), ("C", null) }));
        Assert.That(changes[0].Path, Is.EqualTo(Path.Combine(root, "A")));
    }

    [Test]
    public async Task Run_TellsEachResultAsItLands_TicketsRepoLast_AndCountsThem()
    {
        var git = Git(repo => repo == "Clean" ? "" : " M file.cs\n", repo => repo == "Bad");
        var runs = Runs(git, Project(ProjectCommit.TicketsRepoName), Project("A"), Project("Bad"), Project("Clean"), Project("NotPicked"));
        var heard = Heard(runs);

        var totals = await runs.RunAsync(new([ProjectCommit.TicketsRepoName, "a", "Bad", "Clean", "Unknown"], "  Fix it (M.ORCH-T4102)  "));

        Assert.That(heard.Select(h => h.Name), Is.All.EqualTo(CommitRuns.ResultEvent));
        var results = heard.Select(h => (CommitResultLine)h.Payload).ToList();
        Assert.That(results.Select(r => (r.Project, r.Outcome)), Is.EqualTo(new[]
        {
            ("A", "Pushed"), ("Bad", "Failed"), ("Clean", "NothingToDo"), (ProjectCommit.TicketsRepoName, "Pushed"),
        }));
        Assert.That(results[0].TicketId, Is.EqualTo("M.ORCH-T4102"));
        Assert.That(results[0].TicketCreated, Is.False);
        Assert.That(results[1].Detail, Does.Contain("push"));
        Assert.That(totals, Is.EqualTo(new CommitRunTotals(2, 1, 1)));
        Assert.That(git.Messages, Is.All.EqualTo("Fix it (M.ORCH-T4102)"));
    }

    [Test]
    public async Task Run_ContainsAFailureOfTheRunItself()
    {
        var runs = Runs(new FakeGit(_ => throw new InvalidOperationException("git blew up")), Project("A"));
        var heard = Heard(runs);

        var totals = await runs.RunAsync(new(["A"], "Fix it"));

        Assert.That(totals, Is.EqualTo(new CommitRunTotals(0, 0, 1, "git blew up")));
        Assert.That(heard, Is.Empty);
    }

    [Test]
    public async Task All_CommitsEveryClonedProject_UnderTheDefaultMessage_EachLineAnEvent()
    {
        var git = Git(repo => repo == "A" ? " M file.cs\n" : "");
        var runs = Runs(git, Project("A"), Project("Gone", cloned: false), Project("B"));
        var heard = Heard(runs);

        var exit = await runs.AllAsync(new());

        Assert.That(exit, Is.Zero);
        Assert.That(heard.Select(h => h.Name), Is.All.EqualTo(CommitRuns.LineEvent));
        var lines = heard.Select(h => ((CommitOutputLine)h.Payload).Line).ToList();
        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines[0], Does.StartWith("A: Committed and pushed"));
        Assert.That(lines[1], Is.EqualTo("B: Nothing to commit or push."));
        Assert.That(git.Messages, Is.EqualTo(new[] { CommitRuns.DefaultAllMessage }));
    }

    [Test]
    public async Task All_UsesTheGivenMessage_AndAnswersOneWhenAProjectFails()
    {
        var git = Git(_ => " M file.cs\n", repo => repo == "B");
        var runs = Runs(git, Project("A"), Project("B"));

        var exit = await runs.AllAsync(new("  Mine  "));

        Assert.That(exit, Is.EqualTo(1));
        Assert.That(git.Messages, Is.All.EqualTo("Mine"));
    }

    [Test]
    public async Task All_AnswersMinusOne_WhenTheRosterIsNotLoaded_OrTheRunFails()
    {
        var unread = new CommitRuns(_ => Task.FromResult<IReadOnlyList<RosterProject>?>(null), root, Git());
        var heard = Heard(unread);
        Assert.That(await unread.AllAsync(new()), Is.EqualTo(-1));
        Assert.That(((CommitOutputLine)heard.Single().Payload).Line, Is.EqualTo("The project list isn't loaded yet."));

        var failing = Runs(new FakeGit(_ => throw new InvalidOperationException("git blew up")), Project("A"));
        heard = Heard(failing);
        Assert.That(await failing.AllAsync(new()), Is.EqualTo(-1));
        Assert.That(((CommitOutputLine)heard.Single().Payload).Line, Is.EqualTo("git blew up"));
    }

    private sealed class FakeGit(Func<IReadOnlyList<string>, ProcessResult> run) : IProcessRunner
    {
        private readonly List<string> messages = [];

        /// <summary>Each commit's message, in order.</summary>
        public IReadOnlyList<string> Messages { get { lock (messages) return [.. messages]; } }

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout)
        {
            if (args[2] == "commit") lock (messages) messages.Add(args[^1]);
            return run(args);
        }

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string?> environment) =>
            Run(file, args, timeout);
    }
}
