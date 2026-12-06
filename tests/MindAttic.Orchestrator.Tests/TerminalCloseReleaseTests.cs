using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3192: a closed tab's view model is released, so nothing long-lived (a timer, a service, the tab host) keeps
/// it and its native terminal alive for the rest of the dashboard's run.</summary>
public sealed class TerminalCloseReleaseTests
{
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    // Not inlined: the locals must be dead once this returns, or the JIT keeps the pane reachable from the test's frame.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private WeakReference OpenAndClose(TerminalsViewModel terminals)
    {
        var pane = new TerminalPaneViewModel(new PaneRequest("T: Repo", temp.New()) { CommandLine = "cmd.exe" });
        terminals.Panes.Add(pane);
        terminals.SelectedPane = pane;
        pane.Ended = true;
        terminals.Close(pane);
        return new WeakReference(pane);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void A_closed_tab_view_model_is_collected()
    {
        var terminals = new TerminalsViewModel();
        var weak = OpenAndClose(terminals);
        // Selecting a tab queues its focus and slow-show work on this thread's dispatcher, closures that hold the pane until they
        // run. The dashboard's dispatcher runs them; this test thread has no message loop, so drain them here.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        for (var i = 0; i < 5 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.That(weak.IsAlive, Is.False, "a closed tab must not stay reachable from the terminals list, a timer or the tab host");
        GC.KeepAlive(terminals);
    }
}
