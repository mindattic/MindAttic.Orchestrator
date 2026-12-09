using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using MindAttic.Orchestrator.Client.Routing;

namespace MindAttic.Orchestrator.WpfShell.Shared;

/// <summary>
/// A ticket id that opens it in the Tickets tab (tickets/{id}), as Electron's shared\TicketLink.tsx (M.ORCH-T4496): the kit's
/// MaHyperlink in a TextBlock, the id upper-cased in the route as ticketLinks.ts's ticketRoute does.
/// </summary>
public sealed class TicketLink : TextBlock
{
    public TicketLink(string id)
    {
        var link = new Hyperlink(new Run(id)) { ToolTip = $"Open {id} in Tickets" };
        link.SetResourceReference(StyleProperty, "MaHyperlink");
        link.Click += (_, e) =>
        {
            e.Handled = true;
            ((App)Application.Current).Navigator.Navigate(new OrchestratorRoute.Tickets(id.ToUpperInvariant()));
        };
        AutomationProperties.SetName(link, id);
        Inlines.Add(link);
        VerticalAlignment = VerticalAlignment.Center;
    }
}
