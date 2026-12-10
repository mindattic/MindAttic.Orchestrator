using MindAttic.Orchestrator.Platform.Services;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3972: the systemd user unit for each service, and the systemctl calls install and remove make (a fake runner).</summary>
public class LinuxSystemdTests
{
    private string folder = "";
    private List<string> calls = [];

    [SetUp]
    public void SetUp()
    {
        folder = Path.Combine(Path.GetTempPath(), "systemd-" + Guid.NewGuid().ToString("N"));
        calls = [];
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private LinuxSystemd Make(int code = 0, string output = "") =>
        new(folder, (file, args) => { calls.Add(file + " " + string.Join(' ', args)); return (code, output); });

    [TestCase("MindAttic.Orchestrator.Daemon", "mindattic.orchestrator.daemon.service")]
    [TestCase("MindAttic.Orchestrator.Gateway", "mindattic.orchestrator.gateway.service")]
    [TestCase("MindAttic Orchestrator", "mindattic-orchestrator.service")]
    public void Unit_names(string name, string unit) => Assert.That(LinuxSystemd.UnitName(name), Is.EqualTo(unit));

    [TestCase("MindAttic.Orchestrator.Daemon", "/opt/mindattic/orchestrator/MindAttic.Orchestrator.Daemon", "--daemon")]
    [TestCase("MindAttic.Orchestrator.Gateway", "/opt/mindattic/orchestrator/MindAttic.Orchestrator.Gateway", "--gateway")]
    public void The_unit_for_each_service(string name, string exe, string arg)
    {
        var text = LinuxSystemd.UnitText(name, exe, [arg]);
        Assert.That(text, Does.Contain("Description=" + name + "\n"));
        Assert.That(text, Does.Contain("ExecStart=" + exe + " " + arg + "\n"));
        Assert.That(text, Does.Contain("WorkingDirectory=/opt/mindattic/orchestrator\n"));
        Assert.That(text, Does.Contain("Restart=on-failure\n"));
        Assert.That(text, Does.Contain("[Install]\nWantedBy=default.target\n"));
    }

    [Test]
    public void ExecStart_quotes_a_path_with_a_space() =>
        Assert.That(LinuxSystemd.ExecStart("/home/a b/daemon", ["--daemon"]), Is.EqualTo("\"/home/a b/daemon\" --daemon"));

    [Test]
    public void Install_writes_the_unit_then_reloads_enables_and_starts_it()
    {
        Make().SetLogonStart("MindAttic.Orchestrator.Daemon", "/opt/m/daemon", ["--daemon"]);
        Assert.That(File.Exists(Path.Combine(folder, "mindattic.orchestrator.daemon.service")));
        Assert.That(calls, Is.EqualTo(new[]
        {
            "systemctl --user daemon-reload",
            "systemctl --user enable --now mindattic.orchestrator.daemon.service",
            "systemctl --user restart mindattic.orchestrator.daemon.service",
        }));
    }

    [Test]
    public void Installing_the_same_unit_again_only_makes_sure_it_is_enabled()
    {
        var systemd = Make();
        systemd.SetLogonStart("D", "/opt/m/daemon", ["--daemon"]);
        calls.Clear();
        systemd.SetLogonStart("D", "/opt/m/daemon", ["--daemon"]);
        Assert.That(calls, Is.EqualTo(new[] { "systemctl --user daemon-reload", "systemctl --user enable d.service" }));
        Assert.That(systemd.LogonStart("D"), Is.EqualTo("/opt/m/daemon --daemon"));
    }

    [Test]
    public void Remove_disables_stops_deletes_and_reloads()
    {
        var systemd = Make();
        systemd.SetLogonStart("D", "/opt/m/daemon", []);
        calls.Clear();
        systemd.RemoveLogonStart("D");
        Assert.That(calls, Is.EqualTo(new[] { "systemctl --user disable --now d.service", "systemctl --user daemon-reload" }));
        Assert.That(systemd.LogonStart("D"), Is.Null);
    }

    [Test]
    public void Removing_a_unit_that_is_not_there_runs_nothing()
    {
        Make().RemoveLogonStart("D");
        Assert.That(calls, Is.Empty);
    }

    [Test]
    public void Jobs_are_user_units()
    {
        var systemd = Make();
        Assert.That(systemd.JobExists("D"), Is.True);
        systemd.EndJob("D");
        Assert.That(calls, Is.EqualTo(new[] { "systemctl --user cat d.service", "systemctl --user stop d.service" }));
        Assert.That(Make(code: 1).JobExists("D"), Is.False);
    }

    [TestCase(0, "Linger=yes\n", true)]
    [TestCase(0, "Linger=no\n", false)]
    [TestCase(1, "", null)]
    public void Lingering(int code, string output, bool? on)
    {
        Assert.That(Make(code, output).LingerEnabled("ryan"), Is.EqualTo(on));
        Assert.That(calls, Is.EqualTo(new[] { "loginctl show-user ryan -p Linger" }));
    }
}
