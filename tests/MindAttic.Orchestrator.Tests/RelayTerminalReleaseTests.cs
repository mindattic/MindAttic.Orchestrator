using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A closed terminal tab lets go of its control, renderer and handlers (M.ORCH-T3193).</summary>
public sealed class RelayTerminalReleaseTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Terminal, WeakReference Renderer) OpenAndClose()
    {
        var terminal = new RelayTerminal(TerminalThemes.Campbell) { OutputTap = _ => { }, InputTap = _ => { } };
        var renderer = terminal.Terminal;
        var host = new Grid();
        host.Children.Add(terminal);
        TerminalScrollbar.Hide(terminal);
        terminal.Dispose();
        host.Children.Remove(terminal);
        Assert.That(terminal.Content, Is.Null, "a disposed terminal holds no renderer");
        return (new WeakReference(terminal), new WeakReference(renderer));
    }

    [Test, Apartment(ApartmentState.STA)]
    public void A_disposed_terminal_and_its_renderer_are_collected()
    {
        var (terminal, renderer) = OpenAndClose();
        for (var i = 0; i < 5 && (terminal.IsAlive || renderer.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.That(terminal.IsAlive, Is.False, "the terminal control is still reachable after Dispose");
        Assert.That(renderer.IsAlive, Is.False, "the renderer is still reachable after Dispose");
    }
}
