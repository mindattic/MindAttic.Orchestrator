using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using MindAttic.Orchestrator.Client.Routing;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>
/// Ticket ids in text (M.ORCH-T4522), as Electron's shared\ticketLinks.ts and TicketLink.tsx: each id opens the Tickets
/// area on it (tickets/{id}). <c>tickets:TicketLinks.Text="{Binding ...}"</c> on a TextBlock fills it with the text, every
/// ticket id in it a link.
/// </summary>
public static partial class TicketLinks
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TicketLinks), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(TextBlock block) => (string?)block.GetValue(TextProperty);

    public static void SetText(TextBlock block, string? value) => block.SetValue(TextProperty, value);

    /// <summary>Where a ticket id goes: the Tickets area on that ticket.</summary>
    public static OrchestratorRoute Route(string id) => new OrchestratorRoute.Tickets(id.ToUpperInvariant());

    /// <summary><paramref name="text"/> split into plain runs and ticket ids, in order; text with no id is one plain run.</summary>
    public static IReadOnlyList<(string Text, bool Ticket)> Parts(string text)
    {
        var parts = new List<(string, bool)>();
        var at = 0;
        foreach (Match match in TicketInText().Matches(text))
        {
            if (match.Index > at) parts.Add((text[at..match.Index], false));
            parts.Add((match.Value, true));
            at = match.Index + match.Length;
        }
        if (at < text.Length || parts.Count == 0) parts.Add((text[at..], false));
        return parts;
    }

    /// <summary>A ticket id inside text, as the tickets CLI files them (Core's TicketsDesktop.IsTicketId), on word boundaries.</summary>
    [GeneratedRegex(@"\b[A-Z][A-Z0-9]*(?:\.[A-Z0-9]+)*-T\d+\b")]
    private static partial Regex TicketInText();

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBlock block) return;
        block.Inlines.Clear();
        foreach (var (text, ticket) in Parts((string?)e.NewValue ?? ""))
        {
            if (!ticket)
            {
                block.Inlines.Add(new Run(text));
                continue;
            }
            var link = new Hyperlink(new Run(text)) { ToolTip = $"Open {text} in Tickets" };
            link.Click += (_, args) =>
            {
                args.Handled = true;
                ((App)Application.Current).Navigator.Navigate(Route(text));
            };
            block.Inlines.Add(link);
        }
    }
}
