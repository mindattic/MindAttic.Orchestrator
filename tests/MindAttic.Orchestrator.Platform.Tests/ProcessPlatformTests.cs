using MindAttic.Orchestrator.Platform.Processes;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3953: the Linux parser over a recorded /proc, the macOS parser over recorded ps output, and the tree walk.</summary>
public class ProcessPlatformTests
{
    // Recorded from an Ubuntu 24.04 box: a TermHost (comm cut at 15) running bash running claude.
    private static readonly Dictionary<string, (string Stat, string Cmdline)> Proc = new()
    {
        ["1"] = ("1 (systemd) S 0 1 1 0 -1 4194560", "/sbin/init\0splash\0"),
        ["812"] = ("812 (MindAttic.Orches) S 1 812 812 0 -1", "/opt/mindattic/MindAttic.Orchestrator.TermHost\0--pipe\0t1\0"),
        ["900"] = ("900 (bash) S 812 900 900 34816 900", "-bash\0"),
        ["901"] = ("901 (claude) S 900 901 900 34816 901", "claude\0--resume\0my session\0"),
        ["2"] = ("2 (kthreadd) S 0 0 0 0 -1", ""),
        ["950"] = ("950 (odd ) name)) S 901 950 900 0 -1", "node\0"),
    };

    private static string ProcRoot()
    {
        var root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "proc-" + Guid.NewGuid().ToString("N"));
        foreach (var (pid, (stat, cmdline)) in Proc)
        {
            Directory.CreateDirectory(Path.Combine(root, pid));
            File.WriteAllText(Path.Combine(root, pid, "stat"), stat);
            File.WriteAllText(Path.Combine(root, pid, "cmdline"), cmdline);
        }
        Directory.CreateDirectory(Path.Combine(root, "sys"));
        return root;
    }

    [Test]
    public void Linux_snapshot_reads_parents_and_full_names()
    {
        var snap = new LinuxProcesses(ProcRoot()).Snapshot();
        Assert.That(snap[812], Is.EqualTo(new ProcessEntry(1, "MindAttic.Orchestrator.TermHost")), "argv[0], not the cut comm");
        Assert.That(snap[901], Is.EqualTo(new ProcessEntry(900, "claude")));
        Assert.That(snap[2], Is.EqualTo(new ProcessEntry(0, "kthreadd")), "comm when argv is empty");
        Assert.That(snap[950].Parent, Is.EqualTo(901), "comm with parentheses runs to the last one");
        Assert.That(snap, Has.Count.EqualTo(Proc.Count));
    }

    [Test]
    public void Linux_command_line_joins_argv_quoting_spaces()
    {
        var linux = new LinuxProcesses(ProcRoot());
        Assert.That(linux.CommandLine(901), Is.EqualTo("claude --resume 'my session'"));
        Assert.That(linux.CommandLine(2), Is.Null);
        Assert.That(linux.CommandLine(4242), Is.Null);
    }

    // Recorded from macOS 14: ps -axo pid=,ppid=,comm=
    private const string Ps = """
            1     0 /sbin/launchd
          512     1 /Applications/Google Chrome.app/Contents/MacOS/Google Chrome
          700     1 /usr/local/mindattic/MindAttic.Orchestrator.TermHost
          701   700 /bin/zsh
          702   701 claude
        """;

    [Test]
    public void Mac_ps_gives_parents_and_file_names()
    {
        var snap = MacProcesses.ParsePs(Ps);
        Assert.That(snap[512], Is.EqualTo(new ProcessEntry(1, "Google Chrome")));
        Assert.That(snap[700], Is.EqualTo(new ProcessEntry(1, "MindAttic.Orchestrator.TermHost")));
        Assert.That(snap[702], Is.EqualTo(new ProcessEntry(701, "claude")));
        Assert.That(snap, Has.Count.EqualTo(5));
    }

    [Test]
    public void Tree_is_the_root_then_each_level_and_ends_a_cycle()
    {
        var snap = MacProcesses.ParsePs(Ps).ToDictionary(p => p.Key, p => p.Value);
        Assert.That(ProcessPlatform.TreeOf(snap, 700), Is.EqualTo(new[] { 700, 701, 702 }));
        snap[700] = new(702, "loop");
        Assert.That(ProcessPlatform.TreeOf(snap, 700), Is.EqualTo(new[] { 700, 701, 702 }));
    }

    [Test]
    public void Scripts_start_through_the_interpreter_their_extension_calls_for()
    {
        var unix = new LinuxProcesses().ScriptStart("/x/run.sh", ["a"]);
        Assert.That(unix.FileName, Is.EqualTo("/bin/sh"));
        Assert.That(unix.ArgumentList, Is.EqualTo(new[] { "/x/run.sh", "a" }));
        Assert.That(new MacProcesses().ScriptStart("/x/run.ps1", []).FileName, Is.EqualTo("pwsh"));
        Assert.That(new LinuxProcesses().ShellStart("echo hi").ArgumentList, Is.EqualTo(new[] { "-c", "echo hi" }));
    }
}
