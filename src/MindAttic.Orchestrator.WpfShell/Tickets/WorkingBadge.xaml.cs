using System.Windows;
using System.Windows.Controls;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>A worked leaf's badge (M.ORCH-T4522): a click opens its CLI in Code when that CLI is a tab here.</summary>
public partial class WorkingBadge : UserControl
{
    public WorkingBadge() => InitializeComponent();

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is WorkingView { Route: { } route }) ((App)Application.Current).Navigator.Navigate(route);
    }
}
