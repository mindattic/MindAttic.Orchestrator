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
/// The weekly window as the library's <see cref="MaLineChart"/> draws it (M.ORCH-T1403): the same drawing rules as
/// <see cref="UtilizationChartData"/>'s 5-hour chart (target line, pace line to the reset, the week's own line coloured by
/// whether each stretch is above or below pace, and the dotted projection), over <see cref="WeeklyUtilizationSeries"/>'s
/// week-long <see cref="Utilization"/> instead of the 5-hour one. <see cref="Formatting.FiveHourPercent"/> is reused for the
/// percent text here too: the same "a whole percent hides the last stretch's movement near the stop line" reasoning holds
/// for the week as much as the 5-hour window, so a second formatter would only duplicate it.
/// </summary>
public static class WeeklyUtilizationChartData
{
    /// <summary>What the chart draws for <paramref name="u"/>: Core's weekly series (<see cref="LoginCharts.Weekly"/>, M.ORCH-T3681).</summary>
    public static MaLineChartData From(Utilization u, UtilizationChartData.ChartBrushes brushes) => From(u, brushes, compact: false);

    /// <summary>Binds the view model's <see cref="MainViewModel.WeeklyUtilization"/> to <see cref="MaLineChart.Data"/>.</summary>
    public static IValueConverter Converter { get; } = new WeeklyUtilizationConverter();

    /// <summary>The same drawn compact (M.ORCH-T1887, the chart under a solo Ultra login's CLI): the same lines with one
    /// label only, the percent the week is predicted to end at, as <see cref="UtilizationChartData.From"/>'s compact form.</summary>
    public static IValueConverter CompactConverter { get; } = new WeeklyUtilizationConverter(compact: true);

    /// <summary><see cref="From(Utilization, UtilizationChartData.ChartBrushes)"/>, optionally with only the projection's percent labelled.</summary>
    public static MaLineChartData From(Utilization u, UtilizationChartData.ChartBrushes brushes, bool compact) =>
        UtilizationChartData.ToChart(LoginCharts.Weekly(u, compact), brushes);

    private sealed class WeeklyUtilizationConverter(bool compact = false) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is Utilization u ? From(u, UtilizationChartData.ThemeBrushes(), compact) : null;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
