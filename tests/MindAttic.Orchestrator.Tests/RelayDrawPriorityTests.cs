using System.Windows.Threading;
using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A CLI's output is drawn behind the keys typed meanwhile, not ahead of them (M.ORCH-T2919).</summary>
public sealed class RelayDrawPriorityTests
{
    /// <summary>Output used to be posted through the dispatcher's SynchronizationContext, at Normal priority, which WPF runs
    /// ahead of queued input. Drawn at Input priority, Normal work posted after it (as a keystroke's own handling is) goes first.</summary>
    [Test, Apartment(ApartmentState.STA)]
    public void Output_is_drawn_after_normal_priority_work_posted_behind_it()
    {
        var order = new List<string>();
        var never = new TaskCompletionSource<Stream>();
        var connection = new RelayConnection("test-draw-priority", _ => never.Task);
        connection.TerminalOutput += (_, _) => order.Add("output");
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            // Start() writes win32-input-mode to the renderer: output, posted before the Normal work below.
            connection.Start();
            dispatcher.BeginInvoke(DispatcherPriority.Normal, () => order.Add("normal"));
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        });
        Dispatcher.PushFrame(frame);
        connection.Close();

        Assert.That(order, Is.EqualTo(new[] { "normal", "output" }));
        Assert.That(RelayConnection.DrawPriority, Is.LessThan(DispatcherPriority.Normal));
    }
}
