using System.Globalization;

namespace MindAttic.Orchestrator.FrontendStress.Load;

/// <summary>The fake CLIs of one load (M.ORCH-T4264): each one's tab name and the command line a host runs it with.</summary>
public static class CliLoad
{
    /// <summary>Every tab the harness starts is named with this first, so stopping closes these and nothing else.</summary>
    public const string TabPrefix = "stress-";

    public static string TabName(int index) => TabPrefix + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>True for a tab the harness named: the prefix and then a number only.</summary>
    public static bool IsTab(string title) =>
        title.StartsWith(TabPrefix, StringComparison.Ordinal) && title.Length > TabPrefix.Length
        && title.AsSpan(TabPrefix.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>The command line of fake CLI <paramref name="index"/>: this program in fake-cli mode at the rate given, with
    /// the settings file this run read.</summary>
    public static string CommandLine(StressOptions options, int index, long bytesPerSecond)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "frontend-stress.exe");
        var program = File.Exists(exe) ? Quote(exe) : $"dotnet {Quote(Path.Combine(AppContext.BaseDirectory, "frontend-stress.dll"))}";
        var settings = options.SettingsPath is null ? "" : $" --settings {Quote(options.SettingsPath)}";
        return string.Create(CultureInfo.InvariantCulture,
            $"{program} {FakeCli.VerbName} {TabName(index)}{settings} --bytes-per-second {bytesPerSecond}");
    }

    static string Quote(string path) => $"\"{path}\"";
}
