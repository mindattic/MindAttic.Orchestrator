using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;
using MindAttic.Orchestrator.WpfShell.Tickets;

namespace MindAttic.Orchestrator.WpfShell.Pacing;

/// <summary>
/// panel/guard (M.ORCH-T4549), as Electron's selfmanage\GuardPanel.tsx and guard.ts, over Core's guard slice: the memory
/// guard's level and reading, what it holds back, its last actions in UiHost's process, Reclaim now (cmd.guard.reclaim), Hold or
/// Release new work (cmd.guard.hold, the master /allocate switch) and its lines (cmd.guard.setThresholds). A line's box shows
/// the line held until it is typed in, and Save sends only the changed ones. Nothing changes on its own: each control sends
/// only what the person sets, on a pool thread, and is disabled while its call is out.
/// </summary>
public partial class GuardPanel : UserControl, IDisposable
{
    /// <summary>The guard's lines in the order the panel lists them, each with its label, unit, value and Save's param.</summary>
    public static readonly IReadOnlyList<LineField> LineFields =
    [
        new("startPercent", "Start watching at RAM in use", "%", l => l.StartPercent, (p, v) => p with { StartPercent = v }),
        new("tightGb", "Tight under free RAM", "GB", l => l.TightGb, (p, v) => p with { TightGb = v }),
        new("criticalGb", "Critical under free RAM", "GB", l => l.CriticalGb, (p, v) => p with { CriticalGb = v }),
        new("emergencyGb", "Emergency under free RAM", "GB", l => l.EmergencyGb, (p, v) => p with { EmergencyGb = v }),
        new("perSubagentGb", "RAM counted per subagent", "GB", l => l.PerSubagentGb, (p, v) => p with { PerSubagentGb = v }),
        new("tightCommitPercent", "Tight at commit", "%", l => l.TightCommitPercent, (p, v) => p with { TightCommitPercent = v }),
        new("criticalCommitPercent", "Critical at commit", "%", l => l.CriticalCommitPercent, (p, v) => p with { CriticalCommitPercent = v }),
        new("emergencyCommitPercent", "Emergency at commit", "%", l => l.EmergencyCommitPercent, (p, v) => p with { EmergencyCommitPercent = v }),
        new("resumeMarginGb", "Resume margin, free RAM", "GB", l => l.ResumeMarginGb, (p, v) => p with { ResumeMarginGb = v }),
        new("resumeMarginCommit", "Resume margin, commit", "%", l => l.ResumeMarginCommit, (p, v) => p with { ResumeMarginCommit = v }),
    ];

    private readonly OrchestratorClient _client = ((App)Application.Current).Host.Client;
    private readonly SliceViewModel<GuardSlice> _guard;
    private readonly Dictionary<string, TextBox> _boxes = [];
    private readonly Dictionary<string, string> _drafts = [];
    private bool _filling;

    public GuardPanel()
    {
        InitializeComponent();
        foreach (var field in LineFields) AddLine(field);
        _guard = new SliceViewModel<GuardSlice>(_client, OrchestratorStatePaths.Guard, Dispatcher);
        _guard.PropertyChanged += (_, _) => Show();
    }

    /// <summary>The level as its badge reads it, and the badge's brush: off, dormant, no reading yet, or the level in its tone.</summary>
    public static (string Label, string Brush) LevelBadge(GuardSlice guard) =>
        !guard.Enabled ? ("off", "MaMuted")
        : guard.Dormant ? ("dormant", "MaMuted")
        : guard.Level is not { } level ? ("no reading", "MaMuted")
        : level switch
        {
            MemoryLevel4.Ok => ("ok", "MaGood"),
            MemoryLevel4.Tight => ("tight", "MaWarn"),
            MemoryLevel4.Critical => ("critical", "MaBad"),
            _ => ("emergency", "MaBad"),
        };

    /// <summary>"12.3 GB free · 64% in use · commit 71% (45.1 of 63.5 GB)", or that there is no reading yet.</summary>
    public static string ReadingText(MemoryReading2? reading)
    {
        if (reading is null) return "No reading yet";
        var commit = $"commit {Fixed(reading.CommitPercent, 0)}% ({Fixed(reading.CommitGb, 1)} of {Fixed(reading.CommitLimitGb, 1)} GB)";
        return $"{Fixed(reading.FreeGb, 1)} GB free · {Fixed(reading.UsedPercent, 0)}% in use · {commit}"
            + (reading.CommitCounted ? "" : ", not counted") + (reading.Simulated ? " · simulated" : "");
    }

    /// <summary>How many more subagents fit, or nothing while there is no reading.</summary>
    public static string FitsText(long? fits) =>
        fits is not { } count ? "" : count == 1 ? "1 more subagent fits" : $"{count} more subagents fit";

    /// <summary>An action's time of day on this machine, or its text as sent when it isn't a time.</summary>
    public static string ActionTime(string atUtc) =>
        DateTimeOffset.TryParse(atUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.LocalDateTime.ToString("T", CultureInfo.CurrentCulture)
            : atUtc;

    /// <summary>What the hold button does: release new work while it's held by hand, else hold it.</summary>
    public static (string Label, bool Hold) HoldAction(bool heldByHand) =>
        heldByHand ? ("Release new work", false) : ("Hold new work", true);

    /// <summary>
    /// Save's cmd.guard.setThresholds params: only the lines whose typed value differs from the one held, or the problem that
    /// stops it. Core checks each line's range and refuses the lot when one is outside it.
    /// </summary>
    public static (CmdGuardSetThresholdsParams? Params, string? Problem) ThresholdParams(MemoryLines2 lines, IReadOnlyDictionary<string, string> drafts)
    {
        var request = new CmdGuardSetThresholdsParams();
        var changed = false;
        foreach (var field in LineFields)
        {
            if (!drafts.TryGetValue(field.Name, out var draft)) continue;
            var typed = draft.Trim();
            if (typed.Length == 0 || !double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                return (null, $"{field.Label} must be a number.");
            if (value == field.Value(lines)) continue;
            request = field.With(request, value);
            changed = true;
        }
        return changed ? (request, null) : (null, "No line was changed.");
    }

    public void Dispose() => _guard.Dispose();

    private static string Fixed(double value, int digits) => value.ToString($"F{digits}", CultureInfo.InvariantCulture);

    private void AddLine(LineField field)
    {
        var row = Lines.RowDefinitions.Count;
        Lines.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = $"{field.Label} ({field.Unit})", Margin = new Thickness(0, 0, 12, 6), VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox { Margin = new Thickness(0, 0, 0, 6) };
        box.SetResourceReference(StyleProperty, "MaTextBox");
        AutomationProperties.SetName(box, field.Label);
        AutomationProperties.SetAutomationId(box, $"GuardLine-{field.Name}");
        box.TextChanged += (_, _) =>
        {
            if (_filling) return;
            _drafts[field.Name] = box.Text;
            Revert.IsEnabled = true;
        };
        Grid.SetRow(label, row);
        Grid.SetRow(box, row);
        Grid.SetColumn(box, 1);
        Lines.Children.Add(label);
        Lines.Children.Add(box);
        _boxes[field.Name] = box;
    }

    private void Show()
    {
        if (_guard.Value is not { } guard) return;
        Waiting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;

        var (label, brush) = LevelBadge(guard);
        Level.Content = label;
        Level.SetResourceReference(ForegroundProperty, brush);
        var fits = FitsText(guard.Fits);
        Reading.Text = ReadingText(guard.Reading) + (fits.Length > 0 ? $" · {fits}" : "");
        Why.Text = guard.Why;
        Why.Visibility = string.IsNullOrEmpty(guard.Why) ? Visibility.Collapsed : Visibility.Visible;

        var hold = HoldAction(guard.HeldByHand);
        Hold.Content = hold.Label;
        AutomationProperties.SetName(Hold, $"{hold.Label}: the master /allocate switch");

        Held.Children.Clear();
        if (guard.Held.Count == 0) Held.Children.Add(Muted("Nothing is held."));
        foreach (var line in guard.Held) Held.Children.Add(Linked(line));

        Actions.Children.Clear();
        if (guard.Actions.Count == 0) Actions.Children.Add(Muted("The guard has done nothing since UiHost started."));
        foreach (var action in guard.Actions)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var time = Muted(ActionTime(action.AtUtc));
            time.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(time, Dock.Left);
            var kind = new MaBadge { Content = action.Kind, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            kind.SetResourceReference(StyleProperty, "MaTag");
            DockPanel.SetDock(kind, Dock.Left);
            row.Children.Add(time);
            row.Children.Add(kind);
            row.Children.Add(Linked(action.Text));
            Actions.Children.Add(row);
        }

        FillLines(guard.Lines);
    }

    /// <summary>Each box not typed in shows the line held now.</summary>
    private void FillLines(MemoryLines2 lines)
    {
        _filling = true;
        foreach (var field in LineFields)
            if (!_drafts.ContainsKey(field.Name))
                _boxes[field.Name].Text = field.Value(lines).ToString(CultureInfo.InvariantCulture);
        _filling = false;
        Revert.IsEnabled = _drafts.Count > 0;
    }

    private void OnHold(object sender, RoutedEventArgs e)
    {
        if (_guard.Value is not { } guard) return;
        var hold = HoldAction(guard.HeldByHand).Hold;
        Send(Hold, hold ? "New work not held" : "New work not released", () =>
            _client.CallAsync<object>(OrchestratorMethodNames.CmdGuardHold, new CmdGuardHoldParams(hold)));
    }

    private void OnReclaim(object sender, RoutedEventArgs e) =>
        Send(Reclaim, "Reclaim didn't run", () => _client.CallAsync<object>(OrchestratorMethodNames.CmdGuardReclaim, new CmdGuardReclaimParams()));

    private void OnRevert(object sender, RoutedEventArgs e)
    {
        _drafts.Clear();
        ShowProblem(null);
        if (_guard.Value is { } guard) FillLines(guard.Lines);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_guard.Value is not { } guard) return;
        var (request, problem) = ThresholdParams(guard.Lines, _drafts);
        ShowProblem(problem);
        if (request is null) return;
        Save.IsEnabled = false;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                if (await _client.CallAsync<bool?>(OrchestratorMethodNames.CmdGuardSetThresholds, request).ConfigureAwait(false) != true)
                    error = "The lines weren't saved: one is outside its range.";
            }
            catch (Exception failure)
            {
                error = failure.Message;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                Save.IsEnabled = true;
                ShowProblem(error);
                if (error is not null) return;
                _drafts.Clear();
                if (_guard.Value is { } now) FillLines(now.Lines);
            });
        });
    }

    private void ShowProblem(string? problem)
    {
        Problem.Text = problem ?? "";
        Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        return block;
    }

    private static TextBlock Linked(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        TicketLinks.SetText(block, text);
        return block;
    }

    /// <summary>
    /// Runs <paramref name="call"/> on a pool thread with <paramref name="control"/> disabled until it ends; when it fails, a
    /// warning titled <paramref name="failed"/> says why.
    /// </summary>
    private void Send(UIElement control, string failed, Func<Task> call)
    {
        control.IsEnabled = false;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                control.IsEnabled = true;
                if (error is not null) MaMessageBox.Show(Window.GetWindow(this) ?? Application.Current.MainWindow, error, failed, MessageBoxButton.OK, MessageBoxImage.Warning);
            });
        });
    }

    /// <summary>One of the guard's lines: its contract name, label, unit, the value held and how Save's params take it.</summary>
    public sealed record LineField(
        string Name,
        string Label,
        string Unit,
        Func<MemoryLines2, double> Value,
        Func<CmdGuardSetThresholdsParams, double, CmdGuardSetThresholdsParams> With);
}

/// <summary>Registers the Memory guard panel under its name in <see cref="Client.Routing.OrchestratorPanels"/>.</summary>
public sealed class GuardModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("guard", () => new GuardPanel());
}
