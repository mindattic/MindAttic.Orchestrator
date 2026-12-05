using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2755: the handshake's verdict over what was observed of a node, and its wait.</summary>
public sealed class MeshHandshakeTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0);
    private const string App = "MindAttic.Orchestrator";
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private static readonly IReadOnlyList<(string, string)> Expected = [(App, "0123456")];

    private static MeshHandshake.Facts Facts(string commit = Sha, MeshDoctor.Health? gateway = null, MeshDoctor.Verdict doctor = MeshDoctor.Verdict.Ok,
        bool schema = true, int heartbeatSecondsAgo = 30, bool? dashboard = true, int? protocol = MeshClaims.Protocol, bool uiSchema = true) =>
        new(T0.AddSeconds(-heartbeatSecondsAgo), T0, null, gateway ?? new(true, false, "Answered in 12 ms"),
            [new("ping omni", MeshDoctor.Verdict.Ok, "Direct"), new("health omni", doctor, "detail")], schema,
            [new("omni", App, commit, "v42", false, T0, T0)], Dashboard: dashboard, Protocol: protocol, UiSchema: uiSchema);

    private static IReadOnlyList<MeshHandshake.Step> Evaluate(MeshHandshake.Facts f) => MeshHandshake.Evaluate("omni", f, Expected, 600);

    [Test]
    public void All_ok_passes_every_step()
    {
        var steps = Evaluate(Facts());
        Assert.That(steps.Select(s => s.Name), Is.EqualTo(new[] { "daemon", "protocol", "gateway", "dashboard", "doctor", "builds" }));
        Assert.That(steps.All(s => s.Ok), Is.True);
    }

    [Test]
    public void A_node_without_protocol_2_or_schema_10_fails_the_protocol_step()
    {
        Assert.That(MeshClaims.Protocol, Is.EqualTo(2));
        var old = Evaluate(Facts(protocol: 1)).Single(s => !s.Ok);
        Assert.That(old.Name, Is.EqualTo("protocol"));
        Assert.That(old.Detail, Does.Contain("protocol 1").And.Contain("not 2"));
        Assert.That(Evaluate(Facts(protocol: null)).Single(s => !s.Ok).Name, Is.EqualTo("protocol"));
        var schema = Evaluate(Facts(uiSchema: false)).Single(s => !s.Ok);
        Assert.That(schema.Name, Is.EqualTo("protocol"));
        Assert.That(schema.Detail, Does.Contain("v10"));
    }

    [Test]
    public void Gateway_down_fails_the_gateway_step()
    {
        var failed = Evaluate(Facts(gateway: new(false, false, "connection refused"))).First(s => !s.Ok);
        Assert.That(failed.Name, Is.EqualTo("gateway"));
        Assert.That(failed.Detail, Does.Contain("connection refused"));
    }

    [Test]
    public void Dashboard_in_session_0_or_unknown_fails_the_dashboard_step()
    {
        var failed = Evaluate(Facts(dashboard: false)).Single(s => !s.Ok);
        Assert.That(failed.Name, Is.EqualTo("dashboard"));
        Assert.That(failed.Detail, Does.Contain("session 0"));
        Assert.That(Evaluate(Facts(dashboard: null)).Single(s => !s.Ok).Name, Is.EqualTo("dashboard"));
    }

    [Test]
    public void Only_a_dashboard_outside_session_0_is_interactive()
    {
        Assert.That(MindAttic.Orchestrator.Sessions.DashboardPresence.InInteractiveSession([0]), Is.False);
        Assert.That(MindAttic.Orchestrator.Sessions.DashboardPresence.InInteractiveSession([]), Is.False);
        Assert.That(MindAttic.Orchestrator.Sessions.DashboardPresence.InInteractiveSession([0, 1]), Is.True);
    }

    [Test]
    public void Wrong_commit_fails_the_builds_step()
    {
        var failed = Evaluate(Facts(commit: "fedcba9876543210")).Single(s => !s.Ok);
        Assert.That(failed.Name, Is.EqualTo("builds"));
        Assert.That(failed.Detail, Does.Contain("fedcba9").And.Contain("0123456"));
    }

    [Test]
    public void Doctor_failing_fails_the_doctor_step_but_a_warning_passes()
    {
        var failed = Evaluate(Facts(doctor: MeshDoctor.Verdict.Fail)).Single(s => !s.Ok);
        Assert.That(failed.Name, Is.EqualTo("doctor"));
        Assert.That(failed.Detail, Does.Contain("health omni"));
        Assert.That(Evaluate(Facts(doctor: MeshDoctor.Verdict.Warn)).All(s => s.Ok), Is.True);
    }

    [Test]
    public void Doctor_checks_are_the_nodes_own()
    {
        MeshDoctor.Check[] checks =
        [
            new("tailscale", MeshDoctor.Verdict.Ok, ""), new("health omni", MeshDoctor.Verdict.Fail, ""),
            new("health snowcrash", MeshDoctor.Verdict.Ok, ""), new("firewall", MeshDoctor.Verdict.Ok, ""),
        ];
        Assert.That(MeshHandshake.DoctorChecksFor(checks, "omni", here: false).Select(c => c.Name), Is.EqualTo(new[] { "tailscale", "health omni" }));
        Assert.That(MeshHandshake.DoctorChecksFor(checks, "snowcrash", here: true).Select(c => c.Name), Is.EqualTo(new[] { "tailscale", "firewall" }));
    }

    [Test]
    public void Stale_heartbeat_fails_the_daemon_step()
    {
        Assert.That(Evaluate(Facts(heartbeatSecondsAgo: 900)).First(s => !s.Ok).Name, Is.EqualTo("daemon"));
    }

    [Test]
    public void Older_schema_says_v6_is_needed()
    {
        var failed = Evaluate(Facts(schema: false)).Single(s => !s.Ok);
        Assert.That(failed.Name, Is.EqualTo("builds"));
        Assert.That(failed.Detail, Does.Contain($"Schema v{MeshBuilds.SchemaVersion} needed"));
    }

    [Test]
    public void Timeout_reports_the_last_failure()
    {
        var now = T0;
        var outcome = MeshHandshake.Wait(() => Evaluate(Facts(commit: "fedcba9876543210")), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5),
            () => now, d => now += d);
        Assert.That(outcome.Ok, Is.False);
        Assert.That(outcome.TimedOut, Is.True);
        Assert.That(outcome.Attempts, Is.EqualTo(7));
        Assert.That(outcome.FirstFailed!.Name, Is.EqualTo("builds"));
    }

    [Test]
    public void Wait_stops_once_the_node_comes_up()
    {
        var now = T0;
        var calls = 0;
        var outcome = MeshHandshake.Wait(() => Evaluate(++calls < 3 ? Facts(gateway: new(false, false, "down")) : Facts()), TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(5), () => now, d => now += d);
        Assert.That(outcome.Ok, Is.True);
        Assert.That(outcome.Attempts, Is.EqualTo(3));
    }
}
