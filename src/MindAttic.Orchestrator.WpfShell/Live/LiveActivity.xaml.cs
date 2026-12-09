using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Live;

/// <summary>
/// panel/activity (M.ORCH-T4500), as Electron's live\LiveActivity.tsx: every running session with no ticket attributed (the
/// activity slice) as a card with its repo, how long it has run, what it is doing, the overdue flag past Core's grace period
/// and a button that jumps to its CLI. The run lengths are read again every 30 seconds.
/// </summary>
public partial class LiveActivity : UserControl, IDisposable
{
    /// <summary>How long a session may run with no ticket before its card is flagged: Core's LiveActivityModel.TicketlessFlagAfter.</summary>
    public static readonly TimeSpan TicketlessFlagAfter = TimeSpan.FromMinutes(15);

    private readonly SliceViewModel<LiveActivitySlice> _activity;
    private readonly DispatcherTimer _clock;

    public LiveActivity()
    {
        InitializeComponent();
        _activity = new SliceViewModel<LiveActivitySlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Activity, Dispatcher);
        _activity.PropertyChanged += (_, _) => Show();
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Show(), Dispatcher);
        _clock.Start();
    }

    /// <summary>"now", "4m", "2h", "3d": Core's Formatting.Span.</summary>
    public static string Span(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "now",
        < 60 => $"{(int)span.TotalMinutes}m",
        < 1440 => $"{(int)span.TotalHours}h",
        _ => $"{(int)span.TotalDays}d",
    };

    /// <summary>How long the row's session has run at <paramref name="now"/>.</summary>
    public static TimeSpan RunFor(LiveActivityRow row, DateTimeOffset now) =>
        DateTimeOffset.TryParse(row.StartedUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var started) ? now - started : TimeSpan.Zero;

    /// <summary>"No ticket after 16m - every request needs one": Core's LiveActivityModel.OverdueText; null before the grace period ends.</summary>
    public static string? OverdueText(LiveActivityRow row, DateTimeOffset now)
    {
        var ran = RunFor(row, now);
        return ran >= TicketlessFlagAfter ? $"No ticket after {Span(ran)} - every request needs one" : null;
    }

    public void Dispose()
    {
        _clock.Stop();
        _activity.Dispose();
    }

    private void Show()
    {
        if (_activity.Value is not { } activity) return;
        Connecting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;
        Empty.Visibility = activity.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Rows.Children.Clear();
        var now = DateTimeOffset.UtcNow;
        foreach (var row in activity.Rows) Rows.Children.Add(Card(row, now));
    }

    private static FrameworkElement Card(LiveActivityRow row, DateTimeOffset now)
    {
        var jump = LiveCard.IconButton("", $"Jump to the CLI on {row.Repo}",
            () => ((App)Application.Current).Navigator.Navigate(new OrchestratorRoute.Cli(row.SessionId)));
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = row.Summary, TextWrapping = TextWrapping.Wrap });
        if (OverdueText(row, now) is { } overdue) body.Children.Add(LiveCard.Text(overdue, "MaBad", new Thickness(0, 4, 0, 0)));
        var card = LiveCard.Create(row.Repo, Span(RunFor(row, now)), jump, body);
        AutomationProperties.SetName(card, $"{row.Repo}: {row.Summary}. No ticket attributed yet");
        AutomationProperties.SetAutomationId(card, "LiveActivityRow");
        return card;
    }
}

/// <summary>The Electron kit's Card as the WPF kit draws one: a MaCard border holding a title, a muted subtitle, actions at the right and a body.</summary>
internal static class LiveCard
{
    public static Border Create(string title, string? subtitle, FrameworkElement? actions, FrameworkElement body)
    {
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        if (actions is not null)
        {
            DockPanel.SetDock(actions, Dock.Right);
            head.Children.Add(actions);
        }
        var titles = new StackPanel();
        var heading = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        titles.Children.Add(heading);
        if (subtitle is { Length: > 0 }) titles.Children.Add(Text(subtitle, "MaMuted"));
        head.Children.Add(titles);

        var content = new StackPanel();
        content.Children.Add(head);
        content.Children.Add(body);
        var card = new Border { Child = content };
        card.SetResourceReference(FrameworkElement.StyleProperty, "MaCard");
        return card;
    }

    public static TextBlock Text(string text, string brush, Thickness margin = default)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    /// <summary>A glyph button named <paramref name="label"/> for screen readers and its tooltip.</summary>
    public static MaButton IconButton(string glyph, string label, Action click)
    {
        var button = new MaButton
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
            ToolTip = label,
            Padding = new Thickness(6, 4, 6, 4),
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }
}

/// <summary>Registers the Live activity and Host stats panels under their names in <see cref="OrchestratorPanels"/>.</summary>
public sealed class LiveModule : IShellModule
{
    public void Register(ShellRegistry registry)
    {
        registry.Panel("activity", () => new LiveActivity());
        registry.Panel("hostStats", () => new HostStats());
    }
}
