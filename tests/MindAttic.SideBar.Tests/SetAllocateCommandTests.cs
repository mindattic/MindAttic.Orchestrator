using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Ui.Dashboard.Unattended;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>cmd.allocate.set (M.ORCH-T4096): which open CLIs a command names, the repos on leaves a CLI working, which CLIs a
/// switch changes, what the check refuses, and the marks <see cref="CliMarks.SetAllocate"/> writes. Nothing here reaches a
/// running CLI: the CLIs are made up and the switch is a seam.</summary>
public sealed class SetAllocateCommandTests
{
    private static UnattendedCli Cli(string session, int pid, string repo, bool allocate = false, params string[] repos) =>
        new(session, pid, repo, null, allocate, repos, Idle: true);

    private static UnattendedSlice Slice(params UnattendedCli[] clis) => new(true, true, null, [], clis);

    [Test]
    public void A_command_names_its_sessions_the_others_or_all()
    {
        var slice = Slice(Cli("a", 1, "A"), Cli("b", 2, "B"), Cli("c", 3, "C"));
        Assert.That(UnattendedCommands.Pick(slice, new(["A"])).Select(c => c.Pid), Is.EqualTo(new[] { 1 }));
        Assert.That(UnattendedCommands.Pick(slice, new(["a"], SetAllocateCommand.Others)).Select(c => c.Pid), Is.EqualTo(new[] { 2, 3 }));
        Assert.That(UnattendedCommands.Pick(slice, new(null, SetAllocateCommand.All)).Select(c => c.Pid), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(UnattendedCommands.Pick(slice, new(["nobody"])), Is.Empty);
    }

    [Test]
    public void On_adds_the_CLIs_own_repo_and_drops_the_all_star()
    {
        Assert.That(UnattendedCommands.ReposOn(Cli("a", 1, "A")), Is.EqualTo(new[] { "A" }));
        Assert.That(UnattendedCommands.ReposOn(Cli("r", 9, MindAttic.SideBar.StatusAggregator.WorkspaceRootName)), Is.EqualTo(new[] { "*" }), "the workspace root: every child repo");
        Assert.That(UnattendedCommands.ReposOn(Cli("a", 1, "A", true, "*", "B", "a")), Is.EqualTo(new[] { "B", "A" }));
        Assert.That(UnattendedCommands.ReposOn(Cli("a", 1, "")), Is.Null);
    }

    [Test]
    public void A_switch_changes_only_the_CLIs_it_would_change()
    {
        var clis = new[] { Cli("a", 1, "A"), Cli("b", 2, "B", true, "B"), Cli("c", 3, "") };
        var set = new List<(int Pid, string? Repos)>();
        bool Set(int pid, IReadOnlyList<string>? repos)
        {
            set.Add((pid, repos is null ? null : string.Join(",", repos)));
            return true;
        }

        Assert.That(UnattendedCommands.SetAllocate(clis, on: true, Set), Is.EqualTo(1), "b is on already and c has no repo");
        Assert.That(set, Is.EqualTo(new[] { (1, (string?)"A") }));
        set.Clear();
        Assert.That(UnattendedCommands.SetAllocate(clis, on: false, Set), Is.EqualTo(1), "only b is on");
        Assert.That(set, Is.EqualTo(new[] { (2, (string?)null) }));
        Assert.That(UnattendedCommands.SetAllocate(clis, on: false, (_, _) => false), Is.Zero, "a switch that couldn't be written isn't counted");
    }

    [Test]
    public void A_command_with_no_CLI_or_an_unknown_target_is_refused()
    {
        Assert.That(UnattendedCommands.AllocateProblems(new(["a"])), Is.Empty);
        Assert.That(UnattendedCommands.AllocateProblems(new(null, SetAllocateCommand.Others)), Is.Empty);
        Assert.That(UnattendedCommands.AllocateProblems(new()), Has.Exactly(1).Contains("Name the CLIs"));
        Assert.That(UnattendedCommands.AllocateProblems(new(["a"], "everyone")), Has.Exactly(1).Contains("Not a target"));
    }

    [Test]
    public void The_marks_say_on_for_the_repos_and_wind_when_off()
    {
        var dir = Path.Combine(Path.GetTempPath(), "allocset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // The marks go to a scratch database of this test's own: the live one is SQL Server on a configured machine, which a test never reaches.
        var live = CliMarks.Db;
        CliMarks.Db = () => new Settings.OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
        try
        {
            CliMarks.Db().Open().Dispose();
            File.WriteAllText(Path.Combine(dir, "noallocate-7"), "wind"); // written while the database was held
            Assert.That(CliMarks.SetAllocate(dir, 7, ["Prose", "Other"]), Is.True);
            Assert.That(CliMarks.Read(dir, CliMarks.Allocate)[7], Is.EqualTo("Prose,Other"));
            Assert.That(CliMarks.Read(dir, CliMarks.NoAllocate).ContainsKey(7), Is.False, "the noallocate file no longer holds it off");

            Assert.That(CliMarks.SetAllocate(dir, 7, null), Is.True);
            Assert.That(CliMarks.Read(dir, CliMarks.Allocate).ContainsKey(7), Is.False);
            Assert.That(CliMarks.Read(dir, CliMarks.NoAllocate)[7], Is.EqualTo("wind"));
        }
        finally
        {
            CliMarks.Db = live;
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
