using MindAttic.Orchestrator.Term.Wpf;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A peer CLI's tab keeps reattaching while its gateway is unreachable, and says what it is reconnecting to (M.ORCH-T2873).</summary>
[TestFixture]
public sealed class PeerTabReattachTests
{
    [Test]
    public void ListedByAnOnlineGateway_KeepsReattaching() =>
        Assert.That(SidebarRules.KeepReattaching(sourceKnown: true, online: true, listed: true), Is.True);

    [Test]
    public void UnreachableGateway_KeepsReattaching() =>
        Assert.That(SidebarRules.KeepReattaching(sourceKnown: true, online: false, listed: false), Is.True);

    [Test]
    public void UnreachableGatewayLastListingIt_KeepsReattaching() =>
        Assert.That(SidebarRules.KeepReattaching(sourceKnown: true, online: false, listed: true), Is.True);

    [Test]
    public void OnlineGatewayWithoutTheCli_EndsIt() =>
        Assert.That(SidebarRules.KeepReattaching(sourceKnown: true, online: true, listed: false), Is.False);

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void MachineNoLongerRead_EndsIt(bool online, bool listed) =>
        Assert.That(SidebarRules.KeepReattaching(sourceKnown: false, online, listed), Is.False);

    [Test]
    public void StartedHere_NoReadYet_KeepsWaiting() =>
        Assert.That(SidebarRules.StartPending(new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc), null), Is.True);

    [Test]
    public void StartedHere_ReadBeforeTheStart_KeepsWaiting() =>
        Assert.That(SidebarRules.StartPending(new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc), new DateTime(2026, 1, 1, 0, 0, 4, DateTimeKind.Utc)), Is.True);

    [Test]
    public void StartedHere_ReadAfterTheStart_FallsBackToTheNormalRule() =>
        Assert.That(SidebarRules.StartPending(new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc), new DateTime(2026, 1, 1, 0, 0, 6, DateTimeKind.Utc)), Is.False);

    [Test]
    public void NotStartedHere_NeverWaits() =>
        Assert.That(SidebarRules.StartPending(null, null), Is.False);

    [Test]
    public void StateText_NamesTheNode() =>
        Assert.That(TerminalPaneViewModel.ReconnectingText("RIG"), Is.EqualTo("Reconnecting to RIG"));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void StateText_WithoutANode_StaysPlain(string? node) =>
        Assert.That(TerminalPaneViewModel.ReconnectingText(node), Is.EqualTo("reconnecting"));

    [Test]
    public void PaneNotice_IsItsOwnLine() =>
        Assert.That(RelayConnection.ReconnectingNotice(" RIG "), Does.StartWith("\r\n").And.Contain("Reconnecting to RIG").And.EndWith("\r\n"));
}
