using System.Net;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Platform;
using MindAttic.SideBar.Settings;
using NUnit.Framework;
using static MindAttic.SideBar.Mesh.MeshDoctor;
using static MindAttic.SideBar.Mesh.MeshExposure;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5195: <c>orchestrator mesh doctor</c>'s <c>exposure</c> check, judged on made-up sockets and rules.</summary>
public sealed class MeshExposureTests
{
    private static OrchestratorSettings Under(string transport) => new() { Gateway = new GatewaySettings { MeshTransport = transport } };

    private static Listener Tcp(string? process, string address, int port) => new(process, "TCP", IPAddress.Parse(address), port);
    private static Listener Quic(string address = "::") => new(SideBarNames.Gateway, "UDP", IPAddress.Parse(address), new OrchestratorSettings().MeshQuicPort);

    private static Rule QuicRule(string profiles) =>
        new("{1}", $"{TransportRulePrefix} QUIC (UDP 7445)", true, "UDP", new OrchestratorSettings().MeshQuicPort.ToString(), "Any", profiles);

    private static readonly Rule SqlRule = new(SqlRuleName, "MindAttic SQL Server (tailnet only)", true, "TCP", "1433", "100.64.0.0/10", "Any");

    [TestCase("0.0.0.0")]
    [TestCase("::")]
    [TestCase("100.64.0.8")]
    public void SqlBeyondLoopback_FailsUnderMindattic_IsListedWhileTailscaleIsUsed(string address)
    {
        var seen = new MeshExposure.Snapshot([Tcp("sqlservr", address, 1433)], []);
        var fail = Judge(seen, Under("mindattic"));
        Assert.That(fail.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(fail.Detail, Does.Contain("1433"));
        foreach (var transport in new[] { "tailscale", "both" })
        {
            var ok = Judge(seen, Under(transport));
            Assert.That(ok.Verdict, Is.EqualTo(Verdict.Ok));
            Assert.That(ok.Detail, Does.Contain("1433"));
        }
    }

    [Test]
    public void GatewayBeyondLoopback_FailsUnderMindattic()
    {
        var port = new GatewaySettings().Port;
        Assert.That(Judge(new([Tcp(SideBarNames.Gateway, "100.64.0.8", port)], []), Under("mindattic")).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(Judge(new([Tcp(null, "100.64.0.8", port)], []), Under("mindattic")).Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(Judge(new([Tcp(SideBarNames.Gateway, "100.64.0.8", port)], []), Under("both")).Verdict, Is.EqualTo(Verdict.Ok));
    }

    [Test]
    public void LoopbackAndOtherProgramsSockets_AreNotListed()
    {
        var check = Judge(new([Tcp("sqlservr", "127.0.0.1", 1433), Tcp("sqlservr", "::1", 1433), Tcp("svchost", "0.0.0.0", 3389)], []), Under("mindattic"));
        Assert.That(check.Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(check.Detail, Is.EqualTo("Nothing listens beyond loopback."));
    }

    [Test]
    public void QuicOnThePrivateProfile_IsOkWithItsScope_OnPublicWarns()
    {
        var ok = Judge(new([Quic()], [QuicRule("Domain, Private")]), Under("mindattic"));
        Assert.That(ok.Verdict, Is.EqualTo(Verdict.Ok));
        Assert.That(ok.Detail, Does.Contain("7445").And.Contain("Domain, Private profiles from any address"));
        Assert.That(Judge(new([Quic()], [QuicRule("Any")]), Under("mindattic")).Verdict, Is.EqualTo(Verdict.Warn));
    }

    [Test]
    public void TheOldSqlRule_WarnsUnderMindatticOnly()
    {
        var warn = Judge(new([], [SqlRule]), Under("mindattic"));
        Assert.That(warn.Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(warn.Detail, Does.Contain(SqlRuleName));
        Assert.That(Judge(new([], [SqlRule]), Under("both")).Verdict, Is.EqualTo(Verdict.Ok));
    }

    [Test]
    public void AnUnlistedOrchestratorListener_AndAnUnreadFirewall_Warn()
    {
        Assert.That(Judge(new([Tcp(SideBarNames.UiHost, "0.0.0.0", 5000)], []), Under("both")).Verdict, Is.EqualTo(Verdict.Warn));
        Assert.That(Judge(new([], null), Under("both")).Verdict, Is.EqualTo(Verdict.Warn));
    }
}
