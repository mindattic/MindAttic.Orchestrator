using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Which process names are a dashboard (M.ORCH-T3635): the WPF one under its new and old names, and the Electron one.</summary>
public sealed class AppExesTests
{
    [TestCase("MindAttic.Orchestrator.Wpf")]
    [TestCase("MindAttic.Orchestrator.Wpf.exe")]
    [TestCase("MindAttic.Orchestrator.Desktop")]
    [TestCase("MindAttic.Orchestrator.Desktop.exe")]
    [TestCase("MindAttic.Orchestrator.Electron")]
    [TestCase("MindAttic.Orchestrator.Electron.exe")]
    [TestCase("mindattic.orchestrator.wpf.EXE")]
    public void A_dashboard_process_is_recognised(string name) => Assert.That(AppExes.IsDashboardProcess(name), Is.True);

    [TestCase("MindAttic.Orchestrator.Daemon")]
    [TestCase("MindAttic.Orchestrator.TermHost.exe")]
    [TestCase("MindAttic.Orchestrator.UiHost")]
    [TestCase("MindAttic.Orchestrator.ChatHost")]
    [TestCase("MindAttic.Tickets.Desktop")]
    [TestCase("MindAttic.Orchestrator")]
    [TestCase("")]
    public void Anything_else_is_not_a_dashboard(string name) => Assert.That(AppExes.IsDashboardProcess(name), Is.False);

    [Test]
    public void The_wpf_names_are_the_new_one_then_the_legacy_one() =>
        Assert.That(AppExes.WpfNames, Is.EqualTo(new[] { "MindAttic.Orchestrator.Wpf", "MindAttic.Orchestrator.Desktop" }));
}
