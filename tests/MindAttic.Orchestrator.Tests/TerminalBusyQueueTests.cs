using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3165: while a CLI pane's own badge reads Busy, what is typed into it is diverted into a busy line and a plain
/// Enter queues it (PromptQueue.Add on the shared UI replica, under the pane's queue session id); idle typing and a CLI asking
/// the person are never diverted, and Ctrl+C still reaches the CLI.</summary>
public sealed class TerminalBusyQueueTests
{
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    private static AgentBoardRow Row(AgentState state, bool asking = false) =>
        new("s1", "Repo", null, null, DateTime.UtcNow, DateTime.UtcNow, state, "", false, default, []) { Asking = asking };

    private (TerminalPaneViewModel Pane, MeshUiReplica Replica) Pane(bool menu = false)
    {
        var replica = new MeshUiReplica(null);
        var pane = new TerminalPaneViewModel(new PaneRequest("RD: Repo [Claude]", temp.New()) { Repo = "Repo", CommandLine = "cmd.exe", IsMenu = menu }, hosted: true)
        {
            SessionId = "s1",
        };
        pane.Enqueue = (session, text) => PromptQueue.Add(replica, session, text, "rig");
        return (pane, replica);
    }

    private static string[] Queued(MeshUiReplica replica) => [.. PromptQueue.Items(replica, "s1").Select(p => p.Text)];

    [Test, Apartment(ApartmentState.STA)]
    public void Busy_diverts_typing_and_Enter_queues_one_item()
    {
        var (pane, replica) = Pane();
        pane.ApplyAgentStatus(Row(AgentState.Working), DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.True);

        foreach (var key in new[] { "f", "i", "x", " ", "i", "t" })
            Assert.That(pane.DivertInput(key), Is.True, "typed while busy, nothing reaches the CLI");
        Assert.That(pane.BusyLineText, Is.EqualTo("fix it"));
        Assert.That(pane.ShowsBusyLine, Is.True);
        Assert.That(Queued(replica), Is.Empty, "nothing is queued before Enter");

        Assert.That(pane.DivertInput("\r"), Is.True);
        Assert.That(Queued(replica), Is.EqualTo(new[] { "fix it" }), "Enter queues the line once");
        Assert.That(pane.BusyLineText, Is.Empty);
        Assert.That(pane.ShowsBusyLine, Is.False);

        Assert.That(pane.DivertInput("\r"), Is.True, "an empty Enter is still kept from the busy CLI");
        Assert.That(Queued(replica), Has.Length.EqualTo(1), "but queues nothing");
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Idle_typing_writes_straight_through()
    {
        var (pane, replica) = Pane();
        Assert.That(pane.DivertInput("a"), Is.False, "a fresh pane is idle");
        pane.ApplyAgentStatus(Row(AgentState.Waiting), DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.False);
        Assert.That(pane.DivertInput("a"), Is.False);
        Assert.That(pane.DivertInput("\r"), Is.False);
        Assert.That(pane.BusyLineText, Is.Empty);
        Assert.That(Queued(replica), Is.Empty);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Asking_never_diverts()
    {
        var (pane, replica) = Pane();
        pane.ApplyAgentStatus(Row(AgentState.Working, asking: true), DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.False);
        Assert.That(pane.DivertInput("y"), Is.False);
        Assert.That(pane.DivertInput("\r"), Is.False);
        Assert.That(Queued(replica), Is.Empty);

        // An Enter typed to answer it presumes busy, but the pane still reads asking until a status read says otherwise.
        pane.Presume(DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.False);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Ctrl_C_is_still_sent_while_busy()
    {
        var (pane, replica) = Pane();
        pane.ApplyAgentStatus(Row(AgentState.Working), DateTime.UtcNow);
        pane.DivertInput("a");
        Assert.That(pane.DivertInput("\u0003"), Is.False, "Ctrl+C passes through to interrupt the CLI");
        // win32-input-mode Ctrl+C key-down: Vk 67, Uc 3, LeftCtrl.
        Assert.That(pane.DivertInput("\u001b[67;46;3;1;8;1_"), Is.False);
        Assert.That(Queued(replica), Is.Empty);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void A_menu_pane_never_diverts()
    {
        var (pane, _) = Pane(menu: true);
        pane.Presume(DateTime.UtcNow);
        pane.ApplyAgentStatus(Row(AgentState.Working), DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.False);
        Assert.That(pane.DivertInput("a"), Is.False);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Going_idle_hands_the_half_typed_line_over_and_stops_diverting()
    {
        var (pane, replica) = Pane();
        pane.ApplyAgentStatus(Row(AgentState.Working), DateTime.UtcNow);
        pane.DivertInput("n");
        pane.DivertInput("e");
        Assert.That(pane.BusyLineText, Is.EqualTo("ne"));

        pane.ApplyAgentStatus(Row(AgentState.Waiting), DateTime.UtcNow);
        Assert.That(pane.DivertsInput, Is.False);
        Assert.That(pane.BusyLineText, Is.Empty, "the half-typed line is typed into the idle CLI, not kept");
        Assert.That(Queued(replica), Is.Empty, "and never queued");
        Assert.That(pane.DivertInput("x"), Is.False);
    }
}
