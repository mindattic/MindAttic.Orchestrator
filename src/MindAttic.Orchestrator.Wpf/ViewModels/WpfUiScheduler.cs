using System.Windows.Threading;
using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The dashboard model's scheduler in the desktop app (M.ORCH-T3679): the application's dispatcher. With no application (a test),
/// <see cref="Post"/> runs the work at once and <see cref="PostIdle"/> drops it, as the view models did before it.
/// </summary>
public sealed class WpfUiScheduler : IUiScheduler
{
    /// <summary>The one scheduler: it reads the application's dispatcher at each post.</summary>
    public static WpfUiScheduler Instance { get; } = new();

    private WpfUiScheduler() { }

    /// <inheritdoc/>
    public void Post(Action work)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher) dispatcher.BeginInvoke(work);
        else work();
    }

    /// <inheritdoc/>
    public void PostIdle(Action work) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(work, DispatcherPriority.Background);
}
