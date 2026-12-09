using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>One usage window as a login card has it, the 5-hour and weekly ones in one shape.</summary>
public sealed record UsageReading(double? Used, string? ResetAt, double Bar, UsageBand Band)
{
    public static UsageReading Of(UsageWindow window) => new(window.Used, window.ResetAt, window.Bar, window.Band);

    public static UsageReading Of(UsageWindow2 window) => new(window.Used, window.ResetAt, window.Bar, (UsageBand)(int)window.Band);
}

/// <summary>
/// A tab status's badge, as Electron's theme\variants.ts registers them: busy, goal, asking, idle and locked draw one, in
/// their word and an icon; disabled and no status draw none.
/// </summary>
public sealed record StatusBadge(string Word, string Glyph, MaTone Tone)
{
    public static StatusBadge? Of(TabState2? state) => state switch
    {
        TabState2.Busy => new("Working", "", MaTone.Good),
        TabState2.Goal => new("Working toward a goal", "", MaTone.Good),
        TabState2.Asking => new("Waiting on you", "", MaTone.Warn),
        TabState2.Idle => new("Idle", "", MaTone.Muted),
        TabState2.Locked => new("Locked", "", MaTone.Bad),
        _ => null,
    };
}

/// <summary>Which kit brush a badge or bar is drawn in: MaGood, MaAccent, MaWarn, MaBad or MaMuted.</summary>
public enum MaTone
{
    Good,
    Accent,
    Warn,
    Bad,
    Muted,
}

/// <summary>One of a login row's small usage bars (M.ORCH-T4409), as Electron's UsageBar.tsx: its fill, band and tip.</summary>
public sealed class UsageBarView(string label, string what) : ObservableObject
{
    private UsageReading? _reading;
    private long? _cutoff;

    /// <summary>"wk" or "5h".</summary>
    public string Label { get; } = label;

    /// <summary>The fill, 0 to 100: Core's never-negative used percent, held at the bar's end past it.</summary>
    public double Value => _reading is null ? 0 : LoginCards.BarValue(_reading);

    /// <summary>The bar's tone, as WPF's BandBrush: low is good, mid plain, high warns.</summary>
    public MaTone Tone => _reading is null ? MaTone.Good : LoginCards.BandTone(_reading.Band);

    /// <summary>"Weekly: 42% used, resets in 3hr 14m; cutoff 90%", counted down to now each time it is read.</summary>
    public string Tip => _reading is null ? string.Empty : LoginCards.UsageTip(what, _reading, _cutoff, DateTimeOffset.UtcNow);

    public void Set(UsageReading reading, long? cutoff)
    {
        if (Equals(reading, _reading) && cutoff == _cutoff) return;
        _reading = reading;
        _cutoff = cutoff;
        Refresh();
    }

    /// <summary>Raises every property again, so the tip's countdown is read afresh.</summary>
    public void Refresh()
    {
        Raise(nameof(Value));
        Raise(nameof(Tone));
        Raise(nameof(Tip));
    }
}

/// <summary>What a login row shows from the logins and charts slices (M.ORCH-T4409): its colour and its two bars.</summary>
public sealed class LoginCardView : ObservableObject
{
    private Brush? _colour;
    private string? _colourText;
    private bool _hasCard;
    private bool _showFiveHour = true;

    public Brush? Colour
    {
        get => _colour;
        private set => Set(ref _colour, value);
    }

    /// <summary>Whether the logins slice has this login's card; with none there are no bars.</summary>
    public bool HasCard
    {
        get => _hasCard;
        private set => Set(ref _hasCard, value);
    }

    /// <summary>Whether the 5-hour bar shows: not when the login's chart has no 5-hour window.</summary>
    public bool ShowFiveHour
    {
        get => _showFiveHour;
        private set => Set(ref _showFiveHour, value);
    }

    public UsageBarView Weekly { get; } = new("wk", "Weekly");

    public UsageBarView FiveHour { get; } = new("5h", "5-hour");

    internal void Set(LoginCard? card, LoginChart? chart)
    {
        HasCard = card is not null;
        ShowFiveHour = chart is null || chart.FiveHour is not null;
        if (card is null) return;
        if (!string.Equals(card.Color, _colourText, StringComparison.OrdinalIgnoreCase))
        {
            _colourText = card.Color;
            Colour = LoginCards.BrushOf(card.Color);
        }
        Weekly.Set(UsageReading.Of(card.Weekly), chart?.WeeklyCutoffPercent);
        FiveHour.Set(UsageReading.Of(card.FiveHour), chart?.FiveHourCutoffPercent);
    }
}

/// <summary>
/// The logins and charts slices for the login rows (M.ORCH-T4409), as Electron's loginCards.ts: each login's card found by
/// its email, one <see cref="LoginCardView"/> per email for the window's life, set again as either slice changes.
/// </summary>
public sealed class LoginCards
{
    private static LoginCards? _shared;

    private readonly SliceViewModel<LoginsSlice> _logins;
    private readonly SliceViewModel<ChartsSlice> _charts;
    private readonly Dictionary<string, LoginCardView> _views = new(StringComparer.OrdinalIgnoreCase);

    private LoginCards(OrchestratorClient client, Dispatcher dispatcher)
    {
        _logins = new(client, OrchestratorStatePaths.Logins, dispatcher);
        _charts = new(client, OrchestratorStatePaths.Charts, dispatcher);
        _logins.PropertyChanged += (_, _) => Update();
        _charts.PropertyChanged += (_, _) => Update();
    }

    /// <summary>The window's one instance; made on the UI thread on first use.</summary>
    public static LoginCards Shared => _shared ??= new(((App)Application.Current).Host.Client, Application.Current.Dispatcher);

    /// <summary>The view of login <paramref name="email"/>'s card.</summary>
    public LoginCardView Of(string email)
    {
        if (_views.TryGetValue(email, out var view)) return view;
        view = new LoginCardView();
        _views[email] = view;
        Update(email, view);
        return view;
    }

    private void Update()
    {
        foreach (var (email, view) in _views) Update(email, view);
    }

    private void Update(string email, LoginCardView view) =>
        view.Set(
            _logins.Value?.Logins.FirstOrDefault(card => string.Equals(card.Email, email, StringComparison.OrdinalIgnoreCase)),
            _charts.Value?.Charts.FirstOrDefault(chart => string.Equals(chart.Email, email, StringComparison.OrdinalIgnoreCase)));

    public static double BarValue(UsageReading reading) => Math.Min(100, Math.Max(0, reading.Bar));

    public static MaTone BandTone(UsageBand band) => band switch
    {
        UsageBand.High => MaTone.Warn,
        UsageBand.Mid => MaTone.Accent,
        _ => MaTone.Good,
    };

    /// <summary>"2d 3hr 14m", "3hr 14m", "14m": the time left to <paramref name="resetAt"/>, rounded down to the minute; null with no reset.</summary>
    public static string? Countdown(string? resetAt, DateTimeOffset now)
    {
        if (resetAt is null || !DateTimeOffset.TryParse(resetAt, out var at)) return null;
        var minutes = Math.Max(0, (long)Math.Floor((at - now).TotalMinutes));
        var days = minutes / 1440;
        var hours = minutes / 60 % 24;
        var parts = new List<string>();
        if (days > 0) parts.Add($"{days}d");
        if (days > 0 || hours > 0) parts.Add($"{hours}hr");
        parts.Add($"{minutes % 60}m");
        return string.Join(" ", parts);
    }

    /// <summary>A bar's tip: "5-hour: 42% used, resets in 3hr 14m; cutoff 98%". The cutoff is the login's own, only shown.</summary>
    public static string UsageTip(string what, UsageReading reading, long? cutoff, DateTimeOffset now)
    {
        var used = reading.Used is { } percent ? $"{Math.Round(percent, MidpointRounding.AwayFromZero)}% used" : "no reading yet";
        var reset = Countdown(reading.ResetAt, now) is { } left ? $", resets in {left}" : "";
        var limit = cutoff is { } at ? $"; cutoff {at}%" : "";
        return $"{what}: {used}{reset}{limit}";
    }

    /// <summary>A login's colour as a frozen brush; null for none or one that doesn't parse, which draws MaMuted.</summary>
    public static Brush? BrushOf(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return null;
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
