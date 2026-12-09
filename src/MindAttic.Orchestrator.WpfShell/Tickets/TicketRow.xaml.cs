using System.Windows.Controls;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>One row of the ticket tree (M.ORCH-T4521); its DataContext is the row's <see cref="TicketItem"/>.</summary>
public partial class TicketRow : UserControl
{
    public TicketRow() => InitializeComponent();
}
