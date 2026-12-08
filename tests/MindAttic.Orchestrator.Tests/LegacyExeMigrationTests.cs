using MindAttic.Orchestrator.Setup;
using NUnit.Framework;
using static MindAttic.Orchestrator.Setup.LegacyExeMigration;

namespace MindAttic.Orchestrator.Tests;

// M.ORCH-T3636: an install moves a machine off MindAttic.Orchestrator.Desktop.exe onto MindAttic.Orchestrator.Wpf.exe.
public sealed class LegacyExeMigrationTests
{
    private const string Dir = @"R:\Apps\MindAttic.Orchestrator";
    private static readonly string OldExe = Path.Combine(Dir, "MindAttic.Orchestrator.Desktop.exe");
    private static readonly string NewExe = Path.Combine(Dir, "MindAttic.Orchestrator.Wpf.exe");

    private static Func<string, bool> Present(params string[] files) =>
        path => files.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> OldFiles() => [.. OldFileNames.Select(n => Path.Combine(Dir, n))];

    [Test]
    public void A_shortcut_to_the_old_exe_is_rewritten_to_the_new_one_keeping_its_args_working_folder_and_icon_index()
    {
        var link = new Shortcut(@"C:\Users\u\Desktop\Orchestrator.lnk", OldExe, "--start Foo", Dir, OldExe + ",2");
        var steps = Plan(Dir, [link], [], Present(NewExe));
        Assert.That(steps, Is.EqualTo(new Step[] { new RewriteShortcut(link, NewExe, NewExe + ",2") }));
    }

    [Test]
    public void A_shortcut_to_something_else_showing_the_old_exe_icon_only_gets_its_icon_rewritten()
    {
        var launcher = Path.Combine(Dir, Installer.LauncherName);
        var link = new Shortcut(@"C:\Start\MindAttic Orchestrator.lnk", launcher, "", Dir, OldExe + ",0");
        var steps = Plan(Dir, [link], [], Present(NewExe));
        Assert.That(steps, Is.EqualTo(new Step[] { new RewriteShortcut(link, launcher, NewExe + ",0") }));
    }

    [Test]
    public void A_task_running_the_old_exe_is_reregistered_on_the_new_one_and_others_are_left()
    {
        var old = new ScheduledTask(@"\MindAttic\Orchestrator dashboard", OldExe.ToUpperInvariant(), "--daemon");
        var other = new ScheduledTask(@"\MindAttic\Scheduler\Other", @"C:\Tools\other.exe", "");
        var steps = Plan(Dir, [], [old, other], Present(NewExe));
        Assert.That(steps, Is.EqualTo(new Step[] { new ReregisterTask(old, NewExe) }));
    }

    [Test]
    public void The_old_exe_files_are_removed_once_the_new_exe_is_in_place()
    {
        var steps = Plan(Dir, [], [], Present([NewExe, .. OldFiles()]));
        Assert.That(steps.OfType<DeleteFile>().Select(d => d.Path), Is.EquivalentTo(OldFiles()));
        Assert.That(OldFileNames, Is.EquivalentTo(new[]
        {
            "MindAttic.Orchestrator.Desktop.exe", "MindAttic.Orchestrator.Desktop.dll", "MindAttic.Orchestrator.Desktop.pdb",
            "MindAttic.Orchestrator.Desktop.deps.json", "MindAttic.Orchestrator.Desktop.runtimeconfig.json",
        }));
    }

    [Test]
    public void Nothing_is_planned_before_the_new_exe_is_in_place()
    {
        var link = new Shortcut(@"C:\Users\u\Desktop\Orchestrator.lnk", OldExe, "", Dir, OldExe + ",0");
        var task = new ScheduledTask(@"\MindAttic\Orchestrator dashboard", OldExe, "");
        Assert.That(Plan(Dir, [link], [task], Present(OldFiles().ToArray())), Is.Empty);
    }

    [Test]
    public void A_still_running_old_dashboard_keeps_its_files_but_its_links_still_move()
    {
        var link = new Shortcut(@"C:\Users\u\Desktop\Orchestrator.lnk", OldExe, "", Dir, OldExe + ",0");
        var steps = Plan(Dir, [link], [], Present([NewExe, .. OldFiles()]), oldExeRunning: true);
        Assert.That(steps.OfType<DeleteFile>(), Is.Empty);
        Assert.That(steps.OfType<RewriteShortcut>(), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_clean_node_plans_nothing()
    {
        var link = new Shortcut(@"C:\Start\MindAttic Orchestrator.lnk", Path.Combine(Dir, Installer.LauncherName), "", Dir, NewExe + ",0");
        var task = new ScheduledTask(@"\MindAttic\Scheduler\Orchestrator.Daemon", NewExe, "--daemon");
        Assert.That(Plan(Dir, [link], [task], Present(NewExe)), Is.Empty);
    }

    [Test]
    public void A_second_run_after_the_first_plans_nothing()
    {
        var link = new Shortcut(@"C:\Users\u\Desktop\Orchestrator.lnk", OldExe, "--start Foo", Dir, OldExe + ",0");
        var task = new ScheduledTask(@"\MindAttic\Orchestrator dashboard", OldExe, "--daemon");
        var files = new HashSet<string>([NewExe, .. OldFiles()], StringComparer.OrdinalIgnoreCase);
        var first = Plan(Dir, [link], [task], files.Contains);
        Assert.That(first, Has.Count.EqualTo(2 + OldFileNames.Count));

        // The first run's steps, applied.
        var links = first.OfType<RewriteShortcut>().Select(s => s.Shortcut with { Target = s.Target, IconLocation = s.IconLocation }).ToList();
        var tasks = first.OfType<ReregisterTask>().Select(t => t.Task with { ActionPath = t.ActionPath }).ToList();
        foreach (var d in first.OfType<DeleteFile>()) files.Remove(d.Path);

        Assert.That(Plan(Dir, links, tasks, files.Contains), Is.Empty);
    }
}
