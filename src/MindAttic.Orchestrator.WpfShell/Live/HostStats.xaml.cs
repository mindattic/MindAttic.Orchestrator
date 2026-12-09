using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Live;

/// <summary>
/// panel/hostStats (M.ORCH-T4500), as Electron's live\HostStats.tsx and live.ts: this machine's Resources (each drive, RAM
/// in the memory guard's tone, the guard's and the disk hold's messages, /allocate paused and the connected members) and a
/// card per mesh node with its RAM and CPU now and their trend since the panel opened, the guard's tight and critical lines
/// marked on the RAM chart. Everything comes from the hostStats slice, whose memory part is the memory guard's state.
/// </summary>
public partial class HostStats : UserControl, IDisposable
{
    /// <summary>How many readings each node's charts keep.</summary>
    public const int HistoryLength = 60;

    private readonly SliceViewModel<HostStatsSlice> _stats;
    private readonly Dictionary<string, NodeTrend> _history = new(StringComparer.Ordinal);

    public HostStats()
    {
        InitializeComponent();
        _stats = new SliceViewModel<HostStatsSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.HostStats, Dispatcher);
        _stats.PropertyChanged += (_, _) => Show();
    }

    /// <summary>The brush a used share draws in, by Core's LoginCardsModel.BandOf: 67% up warns, 34% up is plain, below is good.</summary>
    public static string BandBrush(double? usedPercent) => usedPercent switch
    {
        null => "MaGood",
        >= 67 => "MaWarn",
        >= 34 => "MaAccent",
        _ => "MaGood",
    };

    /// <summary>"C:": the drive's own letter.</summary>
    public static string DriveLabel(DriveStat drive) => drive.Root.TrimEnd('\\', '/');

    /// <summary>"16.45 GB (12%) free": WPF's DriveStatusViewModel.FreeText.</summary>
    public static string DriveFreeText(DriveStat drive)
    {
        var share = drive.UsedPercent is { } used ? $" ({Fixed(Math.Clamp(100 - used, 0, 100), 0)}%)" : "";
        return $"{Fixed(drive.FreeGb, 2)} GB{share} free";
    }

    /// <summary>"31.3 GB (5%) Free": Core's HostStatsModel.RamFreeLine.</summary>
    public static string RamFreeLine(double freeGb, double freePercent) =>
        $"{Fixed(Math.Max(0, freeGb), 1)} GB ({Fixed(Math.Clamp(freePercent, 0, 100), 0)}%) Free";

    /// <summary>This machine's RAM line and its brush from the memory guard: muted at ok, warn while tight, bad from critical.</summary>
    public static (string Text, string Brush) RamReadout(HostStatsSlice stats)
    {
        var text = stats is { RamUsedPercent: { } used, RamFreeGb: { } free } ? RamFreeLine(free, 100 - used) : "";
        return (text, (stats.Memory?.Level ?? MemoryLevel.Ok) switch
        {
            MemoryLevel.Ok => "MaMuted",
            MemoryLevel.Tight => "MaWarn",
            _ => "MaBad",
        });
    }

    /// <summary>"Disk full Â· holding new work (D:\ 4.2 GB free)": Core's HostStatsModel.DiskHoldLine.</summary>
    public static string DiskHoldLine(DiskHold? hold) =>
        hold is null ? "" : $"Disk full Â· holding new work ({hold.Drive.Root} {Fixed(hold.Drive.FreeGb, 1)} GB free)";

    /// <summary>The line under the bars (Core's ResourceWarnMessage and ResourceBadMessage): the guard holding work, then past tight and the disk hold.</summary>
    public static (string Warn, string Bad) ResourceMessages(HostStatsSlice stats)
    {
        var level = stats.Memory?.Level;
        var warn = level == MemoryLevel.Tight ? "Holding new work" : "";
        var ram = level is MemoryLevel.Critical or MemoryLevel.Emergency ? $"RAM {stats.Memory?.Key ?? LevelName(level.Value)}" : "";
        return (warn, string.Join(" Â· ", new[] { ram, DiskHoldLine(stats.DiskHold) }.Where(part => part.Length > 0)));
    }

    /// <summary>A node's RAM used share: the slice's, else worked out from its totals.</summary>
    public static double? NodeRamUsed(NodeHostStats node) =>
        node.RamUsedPercent ?? (node.RamTotal > 0 ? 100.0 * (node.RamTotal - node.RamFree) / node.RamTotal : null);

    /// <summary>"12.4 of 64.0 GB free Â· CPU 23% Â· fits 3 more Â· 5s ago": a node's line under its name.</summary>
    public static string NodeLine(NodeHostStats node)
    {
        var parts = new List<string> { $"{Fixed(node.RamFreeGb, 1)} of {Fixed(node.RamTotalGb, 1)} GB free" };
        if (node.CpuPercent is { } cpu) parts.Add($"CPU {Fixed(cpu, 0)}%");
        if (node.AdmissionFits is { } fits) parts.Add($"fits {fits} more");
        parts.Add(node.AgeSeconds < 60 ? $"{node.AgeSeconds}s ago" : $"{LiveActivity.Span(TimeSpan.FromSeconds(node.AgeSeconds))} ago");
        return string.Join(" Â· ", parts);
    }

    /// <summary>The RAM chart's markers: the guard's tight and critical free-RAM lines as used shares of the node's RAM, else the high band.</summary>
    public static IReadOnlyList<(double Value, string Label, string Brush)> RamThresholds(NodeHostStats node, MemoryLines? lines)
    {
        var marks = new List<(double, string, string)>();
        if (lines is not null && UsedAt(lines.TightGb, node.RamTotalGb) is { } tight) marks.Add((tight, "Tight", "MaWarn"));
        if (lines is not null && UsedAt(lines.CriticalGb, node.RamTotalGb) is { } critical) marks.Add((critical, "Critical", "MaBad"));
        return marks.Count > 0 ? marks : [(67, "High", "MaWarn")];
    }

    public void Dispose() => _stats.Dispose();

    private static double? UsedAt(double freeGb, double totalGb) =>
        totalGb > 0 && freeGb > 0 && freeGb < totalGb ? 100 * (1 - freeGb / totalGb) : null;

    private static string Fixed(double value, int digits) => value.ToString($"F{digits}", CultureInfo.InvariantCulture);

    private static string Percent(double? value) => value is { } v ? $"{Fixed(v, 0)}%" : "â€”";

    private static string LevelName(MemoryLevel level) => level.ToString().ToLowerInvariant();

    private void Show()
    {
        if (_stats.Value is not { } stats) return;
        Connecting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;
        Remember(stats.Nodes);
        Cards.Children.Clear();
        Cards.Children.Add(ResourcesCard(stats));
        foreach (var node in stats.Nodes) Cards.Children.Add(NodeCard(node, stats));
    }

    /// <summary>Adds each node's reading to its history when it is a new measurement, and drops nodes no longer in the slice.</summary>
    private void Remember(IReadOnlyList<NodeHostStats> nodes)
    {
        foreach (var gone in _history.Keys.Except(nodes.Select(node => node.Machine)).ToList()) _history.Remove(gone);
        foreach (var node in nodes)
        {
            if (_history.TryGetValue(node.Machine, out var trend) && trend.MeasuredUtc == node.MeasuredUtc) continue;
            trend ??= _history[node.Machine] = new NodeTrend();
            trend.MeasuredUtc = node.MeasuredUtc;
            var at = DateTime.TryParse(node.MeasuredUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var measured)
                ? measured : DateTime.UtcNow;
            trend.Add(at, NodeRamUsed(node), node.CpuPercent);
        }
    }

    private static FrameworkElement ResourcesCard(HostStatsSlice stats)
    {
        var body = new StackPanel();
        foreach (var drive in stats.Drives)
            body.Children.Add(BarRow(DriveLabel(drive), drive.UsedPercent, DriveFreeText(drive), "MaMuted", $"Free space on {DriveLabel(drive)}"));
        var ram = RamReadout(stats);
        body.Children.Add(BarRow("RAM", stats.RamUsedPercent, ram.Text, ram.Brush, stats.Memory?.Why ?? "RAM"));

        var (warn, bad) = ResourceMessages(stats);
        if (warn.Length > 0 || bad.Length > 0)
        {
            var messages = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            AutomationProperties.SetLiveSetting(messages, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(messages, "ResourceMessages");
            if (warn.Length > 0) messages.Inlines.Add(Run(warn, "MaWarn"));
            if (warn.Length > 0 && bad.Length > 0) messages.Inlines.Add(Run(" Â· ", "MaMuted"));
            if (bad.Length > 0) messages.Inlines.Add(Run(bad, "MaBad"));
            body.Children.Add(messages);
        }

        var flags = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (stats.AllocatePaused)
        {
            var paused = new MaBadge { Content = "/allocate paused", Margin = new Thickness(0, 0, 8, 0) };
            paused.SetResourceReference(StyleProperty, "MaTag");
            paused.SetResourceReference(ForegroundProperty, "MaWarn");
            flags.Children.Add(paused);
        }
        if (stats.ConnectedMembers.Count > 0) flags.Children.Add(LiveCard.Text($"Connected: {string.Join(", ", stats.ConnectedMembers)}", "MaMuted"));
        if (flags.Children.Count > 0) body.Children.Add(flags);

        var card = LiveCard.Create("Resources", null, null, body);
        AutomationProperties.SetName(card, "This machine's disk and RAM use");
        AutomationProperties.SetAutomationId(card, "Resources");
        return card;
    }

    /// <summary>One bar row: a label, a bar in its band's brush and the text after it.</summary>
    private static FrameworkElement BarRow(string label, double? used, string text, string textBrush, string tip)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = tip };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = Math.Max(0, used ?? 0), Height = 8, VerticalAlignment = VerticalAlignment.Center };
        bar.SetResourceReference(StyleProperty, "MaProgressBar");
        bar.SetResourceReference(ForegroundProperty, BandBrush(used));
        AutomationProperties.SetName(bar, $"{label} used");
        var after = LiveCard.Text(text, textBrush, new Thickness(8, 0, 0, 0));
        after.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(after, 2);
        row.Children.Add(name);
        row.Children.Add(bar);
        row.Children.Add(after);
        AutomationProperties.SetAutomationId(row, "HostBar");
        return row;
    }

    private FrameworkElement NodeCard(NodeHostStats node, HostStatsSlice stats)
    {
        FrameworkElement? badge = null;
        if (node.AdmissionLevel is { } level && level != MemoryLevel2.Ok)
        {
            var admission = new MaBadge { Content = level.ToString().ToLowerInvariant(), VerticalAlignment = VerticalAlignment.Top };
            admission.SetResourceReference(StyleProperty, "MaTag");
            admission.SetResourceReference(ForegroundProperty, level == MemoryLevel2.Tight ? "MaWarn" : "MaBad");
            badge = admission;
        }
        _history.TryGetValue(node.Machine, out var trend);
        var ramUsed = NodeRamUsed(node);
        var body = new StackPanel();
        var ramMarks = RamThresholds(node, stats.Memory?.Lines);
        body.Children.Add(TrendRow("RAM", $"{node.Machine} RAM used", trend?.Ram, ramUsed, ramMarks));
        body.Children.Add(TrendRow("CPU", $"{node.Machine} CPU", trend?.Cpu, node.CpuPercent, [(67, "High", "MaWarn")]));
        var card = LiveCard.Create(node.Machine, NodeLine(node), badge, body);
        AutomationProperties.SetName(card, node.Machine);
        AutomationProperties.SetAutomationId(card, "HostNode");
        return card;
    }

    /// <summary>A label, the share's trend as a compact kit line chart with its markers, and the share now.</summary>
    private FrameworkElement TrendRow(string label, string name, IReadOnlyList<(DateTime At, double? Value)>? readings,
        double? now, IReadOnlyList<(double Value, string Label, string Brush)> marks)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        var points = (readings ?? []).Where(reading => reading.Value is not null).Select(reading => new MaChartPoint(reading.At, reading.Value!.Value)).ToList();
        var start = points.Count > 0 ? points[0].AtUtc : DateTime.UtcNow;
        var end = points.Count > 1 ? points[^1].AtUtc : start.AddMinutes(1);
        var lines = marks.Select(mark => MaChartReferenceLine.Level(start, end, mark.Value, TryFindResource(mark.Brush) as Brush, MaLineDash.Dashed, 1, mark.Label)).ToList();
        var chart = new MaLineChart { Compact = true, Height = 48, Data = new MaLineChartData(start, end, points, null, null, lines) };
        AutomationProperties.SetName(chart, name);
        var nowText = new TextBlock { Text = Percent(now), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var labelText = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chart, 1);
        Grid.SetColumn(nowText, 2);
        row.Children.Add(labelText);
        row.Children.Add(chart);
        row.Children.Add(nowText);
        return row;
    }

    private static System.Windows.Documents.Run Run(string text, string brush)
    {
        var run = new System.Windows.Documents.Run(text);
        run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, brush);
        return run;
    }

    /// <summary>One node's readings since the panel opened, oldest first, at most <see cref="HistoryLength"/>.</summary>
    private sealed class NodeTrend
    {
        private readonly List<(DateTime, double?)> _ram = [];
        private readonly List<(DateTime, double?)> _cpu = [];

        public string? MeasuredUtc { get; set; }

        public IReadOnlyList<(DateTime At, double? Value)> Ram => _ram;

        public IReadOnlyList<(DateTime At, double? Value)> Cpu => _cpu;

        public void Add(DateTime at, double? ram, double? cpu)
        {
            _ram.Add((at, ram));
            _cpu.Add((at, cpu));
            if (_ram.Count > HistoryLength) _ram.RemoveAt(0);
            if (_cpu.Count > HistoryLength) _cpu.RemoveAt(0);
        }
    }
}
