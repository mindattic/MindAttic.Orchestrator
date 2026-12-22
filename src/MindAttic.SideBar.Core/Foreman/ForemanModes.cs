namespace MindAttic.SideBar.Foreman;

/// <summary>What the Foreman, which keeps every open CLI busy, does (M.ORCH-T5547,
/// <see cref="Settings.OrchestratorSettings.ForemanMode"/>).</summary>
public static class ForemanModes
{
    /// <summary><see cref="Off"/>: nothing. <see cref="Watch"/>: decides and shows, types nothing. <see cref="On"/>: gives idle CLIs
    /// their next work.</summary>
    public const string Off = "off", Watch = "watch", On = "on", Default = Off;

    public static IReadOnlyList<string> Names { get; } = [Off, Watch, On];

    /// <summary>The mode named by <paramref name="value"/> (any case, trimmed); null when it names none.</summary>
    public static string? Normalize(string? value) =>
        Names.FirstOrDefault(n => string.Equals(n, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}
