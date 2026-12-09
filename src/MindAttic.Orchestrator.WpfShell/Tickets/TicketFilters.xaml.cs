using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>A filter's choice: its value (null for the "all" choice) and what the list shows.</summary>
public sealed record FilterChoice(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The filters over the ticket tree (M.ORCH-T4521), as Electron's TicketFilters.tsx: find by part of an id or a name, the
/// repo, status and level pickers (each with its "all" choice first) and Approved only. <see cref="Changed"/> fires with
/// the new <see cref="Filter"/> on every change the user makes; <see cref="Found"/> fires with Find's text on Enter, so a
/// ticket id typed whole opens it (M.ORCH-T4522).
/// </summary>
public partial class TicketFilters : UserControl
{
    private bool _setting = true;

    public TicketFilters()
    {
        InitializeComponent();
        _setting = false;
        Fill(Repo, [], "All repos");
        Fill(Status, [], "Any status");
        Fill(Level, TicketNodes.Levels, "Any level");
    }

    public TicketFilter Filter { get; private set; } = TicketFilter.None;

    public event Action<TicketFilter>? Changed;

    public event Action<string>? Found;

    private void OnFindKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Found?.Invoke(Find.Text);
    }

    /// <summary>The repos and statuses the slice has; a choice made stays picked.</summary>
    public void SetChoices(IReadOnlyList<string> repos, IReadOnlyList<string> statuses)
    {
        Fill(Repo, repos, "All repos");
        Fill(Status, statuses, "Any status");
    }

    private void Fill(MaPicker picker, IReadOnlyList<string> values, string all)
    {
        var picked = (picker.SelectedItem as FilterChoice)?.Value;
        List<FilterChoice> choices = [new(null, all), .. values.Select(value => new FilterChoice(value, value))];
        if (picked is not null && !values.Contains(picked)) choices.Add(new(picked, picked));
        if (picker.ItemsSource is IReadOnlyList<FilterChoice> shown && shown.SequenceEqual(choices)) return;
        _setting = true;
        try
        {
            picker.ItemsSource = choices;
            picker.SelectedItem = choices.First(choice => choice.Value == picked);
        }
        finally { _setting = false; }
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (_setting) return;
        Filter = new TicketFilter(
            (Repo.SelectedItem as FilterChoice)?.Value,
            (Status.SelectedItem as FilterChoice)?.Value,
            (Level.SelectedItem as FilterChoice)?.Value,
            Approved.IsChecked == true,
            Find.Text);
        Changed?.Invoke(Filter);
    }
}
