using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>The Roadmap lives in Tickets Desktop (M.ORCH-T2525, M.TIX-T541): the sidebar row and the Dashboard menu's item
/// open it there.</summary>
public sealed partial class MainViewModel
{
    private ICommand? showRoadmapCommand;

    /// <summary>The sidebar's Roadmap row and the Dashboard menu's Roadmap item: Tickets Desktop's Roadmap, where it was left.</summary>
    public ICommand ShowRoadmapCommand => Root.showRoadmapCommand ??= new RelayCommand(() =>
    {
        if (MindAttic.Orchestrator.Tickets.TicketsDesktop.OpenRoadmap(null, aggregator.Options) is { } error)
            Toasts.Insert(0, new ToastViewModel("Couldn't open the Roadmap in Tickets Desktop", error, Palette.Over, null));
    });
}
