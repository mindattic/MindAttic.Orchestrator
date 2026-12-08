using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The 5-hour window as the library's <see cref="MaLineChart"/> draws it (M.ORCH-T531; the chart itself was the dashboard's
/// own UtilizationChart, M.ORCH-T191). The target is a level line in MaAccent labelled 'NN% target'; the pace line reaches
/// it exactly at the reset (straight on the linear profile, the front-loaded curve otherwise, M.ORCH-T234); the window's
/// own line is MaBad on each stretch that ended above the pace and MaGood below; and, dotted, where the recent rate ends up
/// by the reset, in MaBad past 100%, MaWarn past the target, else MaGood. Between windows it's the last one as it ended,
/// labelled 'ended NN%' with no projection, or with none on record just the empty axis (M.ORCH-T502). The caption under
/// the chart says the same in words, so nothing is told by colour alone. With nothing running on the login it's labelled
/// 'idle NN%' against the target only: a real running window keeps its own climb rather than flattening to a line at its
/// current %, so a momentary idle read never erases genuine history (M.ORCH-T629, M.ORCH-T787); without a real window,
/// it is that flat line.
/// </summary>
public static class UtilizationChartData
{
    /// <summary>The brushes the chart's data is drawn in.</summary>
    public sealed record ChartBrushes(Brush Accent, Brush Good, Brush Warn, Brush Bad);

    /// <summary>The theme's MaAccent, MaGood, MaWarn and MaBad (the library theme's own outside the app, in tests).</summary>
    public static ChartBrushes ThemeBrushes() => new(Palette.Accent, Palette.Working, Palette.Waiting, Palette.Over);

    /// <summary>What the chart draws for <paramref name="u"/>: Core's 5-hour series (<see cref="LoginCharts.FiveHour"/>,
    /// M.ORCH-T3681) in these brushes. <paramref name="compact"/> (M.ORCH-T1814; the chart under each CLI since M.ORCH-T1887) is
    /// the same lines with one label only: the percent the window is predicted to end at.</summary>
    public static MaLineChartData From(Utilization u, ChartBrushes brushes, bool compact = false) =>
        ToChart(LoginCharts.FiveHour(u, compact), brushes);

    /// <summary><paramref name="series"/> as the library chart draws it, each tone in its brush.</summary>
    public static MaLineChartData ToChart(ChartSeries series, ChartBrushes brushes)
    {
        Brush? Of(ChartTone? tone) => tone switch
        {
            ChartTone.Accent => brushes.Accent,
            ChartTone.Good => brushes.Good,
            ChartTone.Warn => brushes.Warn,
            ChartTone.Bad => brushes.Bad,
            _ => null,
        };
        MaChartPoint Point(ChartPoint p) => new(p.AtUtc, p.Percent, Of(p.Tone));
        return new MaLineChartData(series.StartUtc, series.EndUtc, [.. series.Points.Select(Point)], series.EndLabel,
            series.Projection is { } j ? new MaChartProjection(j.AtUtc, j.Percent, Of(j.Tone), j.Label) : null,
            series.ReferenceLines is { } lines
                ? [.. lines.Select(l => new MaChartReferenceLine([.. l.Path.Select(Point)], Of(l.Tone), (MaLineDash)l.Dash, l.Thickness, l.Label))]
                : null);
    }

    /// <summary>Binds the view model's <see cref="Utilization"/> to <see cref="MaLineChart.Data"/>.</summary>
    public static IValueConverter Converter { get; } = new UtilizationConverter();

    /// <summary>The same drawn compact, for the chart under each CLI (M.ORCH-T1887): the predicted percent is its only label.</summary>
    public static IValueConverter CompactConverter { get; } = new UtilizationConverter(compact: true);

    private sealed class UtilizationConverter(bool compact = false) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is Utilization u ? From(u, ThemeBrushes(), compact) : null;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
