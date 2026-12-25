using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using System.Text.Json.Nodes;
using NUnit.Framework;
using static MindAttic.SideBar.Mesh.MeshDoctor;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2709: <c>orchestrator mesh doctor</c>'s checks, each judged on fakes.</summary>
public sealed class MeshDoctorTests
{
    private const string MeshConn = "Server=100.64.0.9;Database=MindAttic.Mesh;User ID=u;Password=p";
    private const string TicketsConn = "Server=tcp:100.64.0.9,1433;Database=MindAttic.Tickets;User ID=u;Password=p";

    private static MeshMembers.Member Member(string machine, string? url = "https://100.64.0.7:7443", string? pin = "AB") =>
        new(machine, 1, "1", url, pin, DateTime.UtcNow, null);

    [Test]
    public void Tailscale_FailsWhenAbsentStoppedOrAddressless_OkWhenRunning()
    {
        Assert.That(MeshDoctor.Tailscale(null, null).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(MeshDoctor.Tailscale("Stopped", null).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(MeshDoctor.Tailscale("Running", null).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(MeshDoctor.Tailscale("Running", "100.64.0.8").Verdict, Is.EqualTo(Verdict.Ok));
    }

    [Test]
    public void ParsePing_ReadsDirectAndDerpPongs()
    {
        var direct = ParsePing("pong from rig (100.64.0.7) via 192.0.2.4:41641 in 3ms");
        Assert.That(direct, Is.Not.Null);
        Assert.That(direct!.Relayed, Is.False);
        Assert.That(direct.Ms, Is.EqualTo(3));
        var relayed = ParsePing("pong from rig (100.64.0.7) via DERP(nyc) in 42ms\ndirect connection not established");
        Assert.That(relayed!.Relayed, Is.True);
        Assert.That(relayed.Via, Is.EqualTo("DERP(nyc)"));
        Assert.That(ParsePing("timeout waiting for ping reply"), Is.Null);
        Assert.That(ParsePing(null), Is.Null);
    }

    [Test]
    public void Ping_DirectIsOk_RelayedWarns_NoPongFails()
    {
        Assert.That(Ping("rig", new("100.64.0.7", "192.0.2.4:41641", 3)).Verdict, Is.EqualTo(Verdict.Ok));
        var derp = Ping("rig", new("100.64.0.7", "DERP(nyc)", 42));
        Assert.That(derp.Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(derp.Detail, Does.Contain("works but slower"));
        Assert.That(Ping("rig", null).Verdict, Is.EqualTo(Verdict.Fail));
    }

    [Test]
    public void PingTarget_IsTheGatewayHost_ElseTheName()
    {
        Assert.That(PingTarget(Member("rig")), Is.EqualTo("100.64.0.7"));
        Assert.That(PingTarget(Member("rig", url: null)), Is.EqualTo("rig"));
    }

    [Test]
    public void GatewayHealth_Verdicts()
    {
        Assert.That(GatewayHealth(Member("rig"), new(true, false, "Answered in 9 ms")).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(GatewayHealth(Member("rig", pin: null), new(true, false, "Answered in 9 ms")).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(GatewayHealth(Member("rig", url: null), null).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(GatewayHealth(Member("rig"), new(false, false, "refused")).Verdict, Is.EqualTo(Verdict.Fail));
        var pin = GatewayHealth(Member("rig"), new(false, true, "ssl"));
        Assert.That(pin.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(pin.Detail, Does.Contain("pinned"));
    }

    [Test]
    public void Database_FastIsOk_SlowWarns_FailingFails()
    {
        Assert.That(Database("db mesh", MeshConn, _ => TimeSpan.FromMilliseconds(80), 1500).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Database("db mesh", MeshConn, _ => TimeSpan.FromMilliseconds(2400), 1500).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Database("db mesh", MeshConn, _ => throw new InvalidOperationException("no"), 1500).Verdict, Is.EqualTo(Verdict.Fail));
    }

    [Test]
    public void SameInstance_MatchesAsMeshFenceDoes_AndFailsOnAMismatch()
    {
        Assert.That(SameInstance(MeshConn, TicketsConn).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance($"Server={Environment.MachineName};Database=a", "Server=localhost;Database=b").Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance("Server=.;Database=a", "Server=localhost;Database=b").Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance(@"Server=.\SQLEXPRESS;Database=a", @"Server=tcp:localhost\SQLEXPRESS;Database=b").Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance("Server=rig.tail1.ts.net.;Database=a", "Server=rig.tail1.ts.net,1433;Database=b").Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance("Server=rig;Database=a", "Server=rig.tail1.ts.net;Database=b").Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(SameInstance(@"Server=.\SQLEXPRESS;Database=a", "Server=.;Database=b").Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(SameInstance("Server=100.64.0.9,1434;Database=a", TicketsConn).Verdict, Is.EqualTo(Verdict.Fail));
        var off = SameInstance(MeshConn, "Server=100.64.0.10;Database=MindAttic.Tickets");
        Assert.That(off.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(off.Detail, Does.Contain("fenced close is off"));
        Assert.That(SameInstance(MeshConn, null).Verdict, Is.EqualTo(Verdict.Warn));
    }

    [Test]
    public void Dns_AgreeingIsOk_DisagreeingOrMissingWarns_UnknownNameSkips()
    {
        Assert.That(Dns("rig", "100.64.0.7", ["100.64.0.7"]).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Dns("rig", "100.64.0.7", ["10.2.0.1"]).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Dns("rig", "100.64.0.7", []).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Dns("rig", null, []).Verdict, Is.EqualTo(Verdict.Ok));
    }

    private static FirewallRule Ours(string interfaces = "Tailscale", bool enabled = true) => new(SqlRuleName, "MindAttic SQL", enabled, "1433", interfaces);

    [Test]
    public void Firewall_Verdicts()
    {
        Assert.That(Firewall(true, true, [Ours()]).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Firewall(false, true, []).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Firewall(true, true, null).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Firewall(true, true, []).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Firewall(true, true, [Ours(enabled: false)]).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Firewall(true, true, [Ours("Any")]).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(Firewall(true, false, [Ours()]).Verdict, Is.EqualTo(Verdict.Fail));
        var broad = Firewall(false, true, [Ours(), new("SQL", "SQL Server", true, "1000-2000", "Any")]);
        Assert.That(broad.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(Firewall(true, true, [Ours(), new("SQL", "SQL Server", false, "1433", "Any")]).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Firewall(true, true, [Ours(), new("Web", "Web", true, "80,443", "Any")]).Verdict, Is.EqualTo(Verdict.Ok));
    }

    [Test]
    public void Covers1433_ReadsSinglePortsListsAndRanges()
    {
        Assert.That(Covers1433("1433"), Is.True);
        Assert.That(Covers1433("80, 1433"), Is.True);
        Assert.That(Covers1433("1400-1500"), Is.True);
        Assert.That(Covers1433("14330"), Is.False);
        Assert.That(Covers1433("1434-2000"), Is.False);
    }

    [Test]
    public void Clock_WarnsPastTheLimit()
    {
        Assert.That(Clock(TimeSpan.FromSeconds(2), 5).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Clock(TimeSpan.FromSeconds(-9), 5).Verdict, Is.EqualTo(Verdict.Warn));
    }

    private static Probes Healthy() => new()
    {
        Config = () => new MeshConfig(MeshConn, "pc"),
        TicketsConnection = () => TicketsConn,
        TailscaleState = () => "Running",
        SelfIpv4 = () => "100.64.0.8",
        Members = _ => [Member("pc"), Member("rig")],
        Ping = _ => "pong from rig (100.64.0.7) via 192.0.2.4:41641 in 3ms",
        Health = _ => new(true, false, "Answered in 9 ms"),
        Open = _ => TimeSpan.FromMilliseconds(40),
        TailscaleIp = _ => "100.64.0.7",
        Resolve = _ => ["100.64.0.7"],
        IsWindows = true,
        SqlListens1433 = () => false,
        TailscaleAdapterExists = () => true,
        FirewallRules = () => [],
        Exposure = () => new([], []),
        ClockSkew = _ => TimeSpan.Zero,
    };

    [Test]
    public void Run_AllHealthy_IsAllOkAndSkipsThisMachine()
    {
        var checks = Run(Healthy(), new OrchestratorSettings());
        Assert.That(checks.Select(c => c.Verdict), Is.All.EqualTo(Verdict.Ok), string.Join("\n", checks));
        Assert.That(checks.Select(c => c.Name), Does.Contain("ping rig").And.Not.Contain("ping pc"));
        Assert.That(ExitCode(checks), Is.EqualTo(0));
    }

    [Test]
    public void Run_ExitIsOneOnAWarnAndTwoOnAFail_AndAThrowingProbeFailsOnlyItsCheck()
    {
        var relayed = Healthy();
        var warn = Run(new Probes
        {
            Config = relayed.Config, TicketsConnection = relayed.TicketsConnection, TailscaleState = relayed.TailscaleState, SelfIpv4 = relayed.SelfIpv4,
            Members = relayed.Members, Ping = _ => "pong from rig (100.64.0.7) via DERP(nyc) in 40ms", Health = relayed.Health, Open = relayed.Open,
            TailscaleIp = relayed.TailscaleIp, Resolve = relayed.Resolve, IsWindows = false, Exposure = relayed.Exposure, ClockSkew = relayed.ClockSkew,
        }, new OrchestratorSettings());
        Assert.That(ExitCode(warn), Is.EqualTo(1));

        var fail = Run(new Probes
        {
            Config = relayed.Config, TicketsConnection = relayed.TicketsConnection, TailscaleState = relayed.TailscaleState, SelfIpv4 = relayed.SelfIpv4,
            Members = relayed.Members, Ping = relayed.Ping, Health = relayed.Health, Open = relayed.Open, TailscaleIp = relayed.TailscaleIp,
            Resolve = relayed.Resolve, IsWindows = false, Exposure = relayed.Exposure, ClockSkew = _ => throw new InvalidOperationException("down"),
        }, new OrchestratorSettings());
        Assert.That(ExitCode(fail), Is.EqualTo(2));
        Assert.That(fail.Single(c => c.Verdict == Verdict.Fail).Name, Is.EqualTo("clock"));
    }

    private static readonly OrchestratorSettings SpokeSettings = new() { MeshStoreAccess = "hub", MeshHubMachine = "rig" };

    private static MeshHubOptions Spoke => MeshHubOptions.From(SpokeSettings);

    [Test]
    public void Hub_ReachableIsOk_WithItsPathLatencyAndAccess()
    {
        var checks = MeshDoctor.Hub(Spoke, new(PeerPaths.Relay, null), () => MeshSchema.Version, 60_000);
        Assert.That(checks.Select(c => (c.Name, c.Verdict)), Is.EqualTo(new[] { ("hub", Verdict.Ok), ("hub schema", Verdict.Ok) }));
        Assert.That(checks[0].Detail, Does.Contain("relay").And.Contain("MeshStoreAccess is hub"));
        var figures = System.Text.Json.JsonSerializer.SerializeToNode(checks[0].Figures)!;
        Assert.That(figures["path"]!.GetValue<string>(), Is.EqualTo(PeerPaths.Relay));
        Assert.That(figures["latencyMs"]!.GetValue<double>(), Is.GreaterThanOrEqualTo(0));
    }

    [Test]
    public void Hub_UnreachableFails_NamingTheUrlTried()
    {
        var check = MeshDoctor.Hub(Spoke, new(null, "https://100.64.0.7:7443"), () => throw new MeshStoreException(MeshStoreException.Unavailable, "no route"), 60_000).Single();
        Assert.That(check.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(check.Detail, Does.StartWith("Hub unreachable").And.Contain("https://100.64.0.7:7443").And.Contain("no route"));
        Assert.That(MeshDoctor.Hub(Spoke with { HubMachine = null }, new(null, null), () => MeshSchema.Version, 60_000).Single().Detail, Does.Contain("no hub is named"));
    }

    [Test]
    public void HubSchema_BehindWarns_UnderTheRequiredFails()
    {
        Assert.That(HubSchema(MeshSchema.Required - 1).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(HubSchema(MeshSchema.Version - 1).Verdict, Is.EqualTo(MeshSchema.Version - 1 < MeshSchema.Required ? Verdict.Fail : Verdict.Warn));
        Assert.That(HubSchema(MeshSchema.Version + 1).Verdict, Is.EqualTo(Verdict.Ok));
    }

    private static IReadOnlyList<Check> RunSpoke(Func<string, JsonNode?> hub) => Run(new Probes
    {
        Config = () => new MeshConfig(MeshConn, "pc"), TailscaleState = () => "Running", SelfIpv4 = () => "100.64.0.8",
        TicketsConnection = () => throw new InvalidOperationException("a spoke has no Tickets connection"),
        Members = _ => throw new InvalidOperationException("a spoke opens no SQL"), Open = _ => throw new InvalidOperationException("a spoke opens no SQL"),
        ClockSkew = _ => throw new InvalidOperationException("a spoke opens no SQL"),
        HubStore = (c, s) => c.Store(s, (method, _, _) => Task.FromResult(hub(method))),
        Ping = _ => "pong from rig (100.64.0.7) via 192.0.2.4:41641 in 3ms", Health = _ => new(true, false, "Answered in 9 ms"),
        LinkHealth = _ => new(true, false, "Answered in 9 ms", Via: ViaLink), Links = _ => [Link(PeerPaths.Lan)], Rendezvous = _ => null,
        TailscaleIp = _ => "100.64.0.7", Resolve = _ => ["100.64.0.7"], IsWindows = false, IsLinux = false, TailscaleMtu = () => 1280, Exposure = () => new([], []),
    }, SpokeSettings);

    [Test]
    public void Run_OnASpoke_AsksTheHubAndNeverSql()
    {
        var checks = RunSpoke(method => method switch
        {
            HubMeshStore.MembersRead => new JsonArray(new JsonObject { ["machine"] = "rig", ["protocol"] = 1, ["gatewayUrl"] = "https://100.64.0.7:7443", ["gatewayPin"] = "AB", ["lastSeen"] = "2026-12-24T10:00:00" }),
            HubMeshStore.SchemaRead => new JsonObject { ["version"] = MeshSchema.Version },
            HubMeshStore.Now => new JsonObject { ["dbNow"] = DateTime.UtcNow },
            _ => throw new InvalidOperationException(method),
        });
        Assert.That(checks.Select(c => c.Verdict), Is.All.EqualTo(Verdict.Ok), string.Join("\n", checks));
        Assert.That(checks.Select(c => c.Name), Does.Contain("hub").And.Contain("hub schema").And.Contain("clock").And.Contain("health rig")
            .And.Not.Contain("db mesh").And.Not.Contain("db tickets").And.Not.Contain("same instance"));
    }

    [Test]
    public void Run_OnASpokeWithTheHubDown_FailsMembersAndHubOnly()
    {
        var checks = RunSpoke(_ => throw new MeshStoreException(MeshStoreException.Unavailable, "down"));
        Assert.That(checks.Where(c => c.Verdict == Verdict.Fail).Select(c => c.Name), Is.EqualTo(new[] { "members", "hub" }));
        Assert.That(checks.Select(c => c.Name), Does.Not.Contain("clock"));
    }

    [Test]
    public void SqlSteps_DontApplyOnASpoke_AndTheSummaryNamesTheHub()
    {
        Assert.That(Spoke.NotOnSpoke("pc", "The mesh SQL login"), Does.Contain("doesn't apply on a spoke").And.Contain("rig"));
        Assert.That(Spoke.NotOnSpoke("rig", "The mesh SQL login"), Is.Null, "the hub keeps its own SQL");
        Assert.That(MeshHubOptions.Default.NotOnSpoke("pc", "The mesh SQL login"), Is.Null);
        Assert.That(Spoke.Describe("pc"), Does.Contain("Store access: hub").And.Contain("the hub rig"));
    }

    private static MeshPaths.Link Link(string path) => new("PEER", "rig", path, 12, true);

    [Test]
    public void Rendezvous_RegisteredIsOk_OnlyRelayWarns_UnregisteredFails()
    {
        var up = new RendezvousStatus("rdv.example.com:7446", true, DateTimeOffset.UtcNow, 42, "203.0.113.9:40000", 5, 6);
        var ok = Rendezvous("rdv.example.com", up, [Link(PeerPaths.Relay), Link(PeerPaths.Punched)]);
        Assert.That(ok.Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(ok.Detail, Does.Contain("42 ms").And.Contain("203.0.113.9:40000").And.Contain("v5 there, v6 here"));
        Assert.That(Rendezvous("rdv.example.com", up, null).Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(Rendezvous("rdv.example.com", up, [Link(PeerPaths.Relay)]).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Rendezvous("rdv.example.com", up with { Reflexive = null }, []).Verdict, Is.EqualTo(Verdict.Warn));
        var off = Rendezvous("rdv.example.com", up with { Registered = false, Problem = "no route" }, []);
        Assert.That(off.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(off.Detail, Does.Contain("no route"));
        Assert.That(Rendezvous("rdv.example.com", null, []).Verdict, Is.EqualTo(Verdict.Fail));
    }

    [Test]
    public void Run_NotInAMesh_FailsAndStops()
    {
        var checks = Run(new Probes { Config = () => null, TailscaleState = () => "Running", SelfIpv4 = () => "100.64.0.8" }, new OrchestratorSettings());
        Assert.That(checks.Select(c => c.Name), Is.EqualTo(new[] { "tailscale", "mesh" }));
        Assert.That(ExitCode(checks), Is.EqualTo(2));
    }
}
