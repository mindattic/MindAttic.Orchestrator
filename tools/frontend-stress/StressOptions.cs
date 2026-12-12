using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress;

public sealed class FrontendOptions
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";

    /// <summary>What it draws in, which says how it takes a debugging port: <see cref="Frontends.Electron"/> or
    /// <see cref="Frontends.WebView2"/>.</summary>
    public string Engine { get; set; } = Frontends.WebView2;

    /// <summary>The WebView2 user data folder of a frontend that draws in one; its WebView2 processes are found by it.</summary>
    public string UserDataFolder { get; set; } = "";
}

/// <summary>A host every frontend shares, sampled apart from them. CommandLine, when given, must be part of the process's
/// command line too.</summary>
public sealed class HostOptions
{
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string CommandLine { get; set; } = "";
}

/// <summary>A scenario's own counts and rate; null takes the run's.</summary>
public sealed class ScenarioOptions
{
    public string Name { get; set; } = "";
    public List<int>? CliCounts { get; set; }
    public long? BytesPerSecondPerCli { get; set; }
}

public sealed class ThresholdOptions
{
    public double LeakMbPerHour { get; set; } = 20;
    public double EchoMs { get; set; } = 50;
    public double StallMs { get; set; } = 250;
    /// <summary>A frame gap or long task over this many milliseconds is counted.</summary>
    public double FrameMs { get; set; } = 50;
    /// <summary>Two frontends whose numbers on a ranking key are this many percent apart or less are tied on it (M.ORCH-T4275).</summary>
    public double TieMarginPercent { get; set; } = 10;
}

/// <summary>Every count and threshold of the harness (M.ORCH-T4180): the defaults here, then stress.settings.json, then the
/// command line.</summary>
public sealed class StressOptions
{
    public const string SettingsFileName = "stress.settings.json";

    public List<FrontendOptions> Frontends { get; set; } =
    [
        new() { Name = "electron", Exe = DefaultExe("Electron"), Engine = Drive.Frontends.Electron },
        new() { Name = "tauri", Exe = DefaultExe("Tauri") },
        new() { Name = "maui", Exe = DefaultExe("Maui") },
        new() { Name = "wpf", Exe = DefaultExe("WpfShell") },
    ];

    public List<HostOptions> Hosts { get; set; } =
    [
        new() { Name = "uihost", Image = "MindAttic.Orchestrator.UiHost.exe" },
        new() { Name = "chathost", Image = "MindAttic.Orchestrator.ChatHost.exe" },
        new() { Name = "termhost", Image = "MindAttic.Orchestrator.TermHost.exe" },
    ];

    public List<int> CliCounts { get; set; } = [4, 16, 32];
    public long BytesPerSecondPerCli { get; set; } = 16384;

    /// <summary>A fake CLI writes this many times a second, in lines of this many bytes.</summary>
    public double FakeCliWritesPerSecond { get; set; } = 20;
    public int FakeCliLineBytes { get; set; } = 96;

    /// <summary>The fake CLIs one load starts; null takes the largest of <see cref="CliCounts"/>.</summary>
    public int? Clis { get; private set; }

    /// <summary>Load closes the harness's tabs in place of starting any.</summary>
    public bool Stop { get; private set; }

    /// <summary>The discovery file of the UiHost load starts its fake CLIs on. %VAR% is expanded.</summary>
    public string UiHostFile { get; set; } = @"%LOCALAPPDATA%\MindAttic\Orchestrator\uihost.json";

    /// <summary>The fake chats one load opens on a fake ChatHost; 0 opens none and starts no ChatHost.</summary>
    public int Chats { get; set; }

    /// <summary>Turns a minute the chat driver sends each idle fake chat.</summary>
    public double ChatTurnsPerMinute { get; set; } = 6;

    /// <summary>The ChatHost exe load starts with --fake. %VAR% is expanded.</summary>
    public string ChatHostExe { get; set; } = @"%MINDATTIC_RELEASE%MindAttic.Orchestrator\ChatHost\MindAttic.Orchestrator.ChatHost.exe";

    /// <summary>The fake ChatHost's discovery file, in the stress folder and never the real ChatHost's. %VAR% is expanded.</summary>
    public string ChatHostFile { get; set; } = @"%LOCALAPPDATA%\MindAttic\Orchestrator\stress\chathost.json";

    /// <summary>The fake engine's pace: milliseconds between its deltas and characters in each.</summary>
    public int FakeChatDeltaMs { get; set; } = 30;
    public int FakeChatChunkChars { get; set; } = 24;

    public List<ScenarioOptions> Scenarios { get; set; } =
    [
        new() { Name = "idle", CliCounts = [0], BytesPerSecondPerCli = 0 },
        new() { Name = "stream" },
    ];

    public double SettleSeconds { get; set; } = 30;
    public double MeasureSeconds { get; set; } = 120;
    public double SampleSeconds { get; set; } = 1;
    public int Repeats { get; set; } = 3;
    public double SoakHours { get; set; } = 8;
    /// <summary>Seconds between the tab switches the tab switch probe sends.</summary>
    public double TabSwitchSeconds { get; set; } = 1;
    /// <summary>Markers each echo probe types and times, and the seconds between them.</summary>
    public int EchoCount { get; set; } = 20;
    public double EchoSeconds { get; set; } = 0.5;
    public ThresholdOptions Thresholds { get; set; } = new();

    /// <summary>How long a started frontend has to open its debugging port, and each DevTools command to answer.</summary>
    public double DriveTimeoutSeconds { get; set; } = 30;
    /// <summary>How long one start has to paint and to show its first stress- tab, counted from when its page answers.</summary>
    public double StartupTimeoutSeconds { get; set; } = 60;
    public string ResultsRoot { get; set; } = "";

    /// <summary>The settings file read, or null when the defaults stood alone.</summary>
    public string? SettingsPath { get; private set; }

    /// <summary>What followed the verb and was not an option.</summary>
    public List<string> Arguments { get; } = [];

    public bool Help { get; private set; }

    static string DefaultExe(string frontend) =>
        $@"%MINDATTIC_RELEASE%MindAttic.Orchestrator\{frontend}\MindAttic.Orchestrator.{frontend}.exe";

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static readonly (string Option, string Help)[] OptionHelp =
    [
        ("--settings <file>", $"the settings file ({SettingsFileName} beside the program)"),
        ("--frontends <a,b>", "only these frontends, by name"),
        ("--scenarios <a,b>", "only these scenarios, by name"),
        ("--<frontend>-exe <path>", "a frontend's exe, e.g. --electron-exe"),
        ("--cli-counts <n,n>", "CLIs streaming at once, one run per count"),
        ("--bytes-per-second <n>", "bytes a second each CLI writes"),
        ("--clis <n>", "fake CLIs load starts (the largest CLI count)"),
        ("--stop", "load closes every stress-N tab in place of starting any"),
        ("--uihost-file <file>", "the discovery file of the UiHost load uses"),
        ("--chats <n>", "fake chats load opens on a fake ChatHost (0, none)"),
        ("--chat-turns-per-minute <n>", "turns a minute sent to each idle fake chat"),
        ("--chat-host-exe <path>", "the ChatHost exe load starts with --fake"),
        ("--chat-host-file <file>", @"the fake ChatHost's discovery file, in a stress\ folder"),
        ("--fake-chat-delta-ms <n>", "milliseconds between a fake chat's deltas"),
        ("--fake-chat-chunk-chars <n>", "characters in a fake chat's delta"),
        ("--fake-cli-writes-per-second <n>", "times a second a fake CLI writes"),
        ("--fake-cli-line-bytes <n>", "bytes in a fake CLI's line"),
        ("--settle-seconds <n>", "seconds under load before measuring"),
        ("--measure-seconds <n>", "seconds measured"),
        ("--sample-seconds <n>", "seconds between samples"),
        ("--repeats <n>", "times each run is repeated"),
        ("--soak-hours <n>", "hours a soak lasts"),
        ("--leak-mb-per-hour <n>", "memory growth that fails a run"),
        ("--echo-ms <n>", "input-to-echo p95 that fails a run"),
        ("--stall-ms <n>", "time without an answer that counts as a stall"),
        ("--tie-margin-percent <n>", "the report's tie margin on a ranking key"),
        ("--frame-ms <n>", "frame gap or long task that is counted"),
        ("--tab-switch-seconds <n>", "seconds between the probe's tab switches"),
        ("--echo-count <n>", "markers each echo probe types and times"),
        ("--echo-seconds <n>", "seconds between the echo probes' markers"),
        ("--drive-timeout-seconds <n>", "seconds for a frontend's debugging port, and each command on it"),
        ("--startup-timeout-seconds <n>", "seconds one start has to paint and show its first stress-N tab"),
        ("--results-root <dir>", @"where results\<utc>\<frontend>\ goes"),
    ];

    /// <summary>Reads the settings file, then lays the command line's options over it. False with the reason when either
    /// is wrong.</summary>
    public static bool TryLoad(IReadOnlyList<string> args, out StressOptions options, out string error)
    {
        options = new StressOptions();
        error = "";

        string? named = null;
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] == "--settings") named = args[i + 1];
        var path = named ?? Path.Combine(AppContext.BaseDirectory, SettingsFileName);
        if (File.Exists(path))
        {
            try
            {
                options = JsonSerializer.Deserialize<StressOptions>(File.ReadAllText(path), Json) ?? new StressOptions();
            }
            catch (JsonException ex)
            {
                error = $"{path}: {ex.Message}";
                return false;
            }
            options.SettingsPath = Path.GetFullPath(path);
        }
        else if (named is not null)
        {
            error = $"settings file not found: {named}";
            return false;
        }

        return options.Apply(args, out error) && options.Validate(out error);
    }

    bool Apply(IReadOnlyList<string> args, out string error)
    {
        error = "";
        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (name is "--help" or "-h" or "-?") { Help = true; continue; }
            if (name == "--stop") { Stop = true; continue; }
            if (!name.StartsWith("--", StringComparison.Ordinal)) { Arguments.Add(name); continue; }
            if (i + 1 >= args.Count) { error = $"{name} needs a value"; return false; }
            var value = args[++i];
            var ok = true;
            switch (name)
            {
                case "--settings": break;
                case "--frontends":
                    ok = Keep(Frontends, Names(value), f => f.Name, out var noFrontend);
                    if (!ok) { error = $"no frontend named {noFrontend}"; return false; }
                    break;
                case "--scenarios":
                    ok = Keep(Scenarios, Names(value), s => s.Name, out var noScenario);
                    if (!ok) { error = $"no scenario named {noScenario}"; return false; }
                    break;
                case "--cli-counts":
                    var counts = new List<int>();
                    foreach (var part in Names(value))
                        ok &= int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && Add(counts, n);
                    if (ok)
                    {
                        CliCounts = counts;
                        foreach (var s in Scenarios.Where(s => BytesOf(s) > 0)) s.CliCounts = null;
                    }
                    break;
                case "--bytes-per-second":
                    ok = long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes);
                    if (ok)
                    {
                        BytesPerSecondPerCli = bytes;
                        foreach (var s in Scenarios.Where(s => s.BytesPerSecondPerCli is > 0)) s.BytesPerSecondPerCli = null;
                    }
                    break;
                case "--clis": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var clis); if (ok) Clis = clis; break;
                case "--fake-cli-writes-per-second": ok = Number(value, out var writes); if (ok) FakeCliWritesPerSecond = writes; break;
                case "--fake-cli-line-bytes": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var lineBytes); if (ok) FakeCliLineBytes = lineBytes; break;
                case "--settle-seconds": ok = Number(value, out var settle); if (ok) SettleSeconds = settle; break;
                case "--measure-seconds": ok = Number(value, out var measure); if (ok) MeasureSeconds = measure; break;
                case "--sample-seconds": ok = Number(value, out var sample); if (ok) SampleSeconds = sample; break;
                case "--soak-hours": ok = Number(value, out var soak); if (ok) SoakHours = soak; break;
                case "--repeats": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var repeats); if (ok) Repeats = repeats; break;
                case "--leak-mb-per-hour": ok = Number(value, out var leak); if (ok) Thresholds.LeakMbPerHour = leak; break;
                case "--echo-ms": ok = Number(value, out var echo); if (ok) Thresholds.EchoMs = echo; break;
                case "--stall-ms": ok = Number(value, out var stall); if (ok) Thresholds.StallMs = stall; break;
                case "--tie-margin-percent": ok = Number(value, out var tie); if (ok) Thresholds.TieMarginPercent = tie; break;
                case "--frame-ms": ok = Number(value, out var frame); if (ok) Thresholds.FrameMs = frame; break;
                case "--tab-switch-seconds": ok = Number(value, out var tabSwitch); if (ok) TabSwitchSeconds = tabSwitch; break;
                case "--echo-count": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var echoCount); if (ok) EchoCount = echoCount; break;
                case "--echo-seconds": ok = Number(value, out var echoSeconds); if (ok) EchoSeconds = echoSeconds; break;
                case "--drive-timeout-seconds": ok = Number(value, out var drive); if (ok) DriveTimeoutSeconds = drive; break;
                case "--startup-timeout-seconds": ok = Number(value, out var startup); if (ok) StartupTimeoutSeconds = startup; break;
                case "--results-root": ResultsRoot = value; break;
                case "--uihost-file": UiHostFile = value; break;
                case "--chats": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var chats); if (ok) Chats = chats; break;
                case "--chat-turns-per-minute": ok = Number(value, out var turns); if (ok) ChatTurnsPerMinute = turns; break;
                case "--chat-host-exe": ChatHostExe = value; break;
                case "--chat-host-file": ChatHostFile = value; break;
                case "--fake-chat-delta-ms": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var deltaMs); if (ok) FakeChatDeltaMs = deltaMs; break;
                case "--fake-chat-chunk-chars": ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var chunk); if (ok) FakeChatChunkChars = chunk; break;
                default:
                    var frontend = name.EndsWith("-exe", StringComparison.Ordinal)
                        ? Frontends.FirstOrDefault(f => string.Equals(f.Name, name[2..^4], StringComparison.OrdinalIgnoreCase))
                        : null;
                    if (frontend is null) { error = $"unknown option {name}"; return false; }
                    frontend.Exe = value;
                    break;
            }
            if (!ok) { error = $"{name}: {value} is not a value it takes"; return false; }
        }
        return true;
    }

    bool Validate(out string error)
    {
        error = "";
        if (Frontends.Count == 0) error = "no frontends";
        else if (Frontends.Any(f => f.Name.Length == 0 || f.Exe.Length == 0)) error = "every frontend needs a name and an exe";
        else if (Frontends.Any(f => !Drive.Frontends.IsEngine(f.Engine))) error = $"a frontend's engine is {Drive.Frontends.Electron} or {Drive.Frontends.WebView2}";
        else if (UiHostFile.Length == 0) error = "uiHostFile is empty";
        else if (Chats < 0) error = "chats is below 0";
        else if (ChatTurnsPerMinute <= 0) error = "chatTurnsPerMinute must be above 0";
        else if (ChatHostExe.Length == 0) error = "chatHostExe is empty";
        else if (ChatHostFile.Length == 0) error = "chatHostFile is empty";
        else if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(ChatHostFilePath())), "stress", StringComparison.OrdinalIgnoreCase))
            error = @"chatHostFile must be in a stress\ folder, never the real ChatHost's";
        else if (FakeChatDeltaMs < 1 || FakeChatChunkChars < 1) error = "fakeChatDeltaMs and fakeChatChunkChars must be at least 1";
        else if (DriveTimeoutSeconds <= 0) error = "driveTimeoutSeconds must be above 0";
        else if (StartupTimeoutSeconds <= 0) error = "startupTimeoutSeconds must be above 0";
        else if (Hosts.Any(h => h.Name.Length == 0 || h.Image.Length == 0)) error = "every host needs a name and an image";
        else if (Scenarios.Count == 0) error = "no scenarios";
        else if (Scenarios.Any(s => s.Name.Length == 0)) error = "every scenario needs a name";
        else if (Scenarios.Any(s => CountsOf(s).Count == 0)) error = "cliCounts is empty";
        else if (Scenarios.Any(s => CountsOf(s).Any(n => n < 0))) error = "a CLI count is below 0";
        else if (Scenarios.Any(s => BytesOf(s) < 0)) error = "bytesPerSecondPerCli is below 0";
        else if (FakeCliWritesPerSecond <= 0) error = "fakeCliWritesPerSecond must be above 0";
        else if (FakeCliLineBytes < 64) error = "fakeCliLineBytes must be at least 64, the room a line's sequence number and time take";
        else if (SettleSeconds < 0) error = "settleSeconds is below 0";
        else if (MeasureSeconds <= 0) error = "measureSeconds must be above 0";
        else if (SampleSeconds <= 0) error = "sampleSeconds must be above 0";
        else if (SampleSeconds > MeasureSeconds) error = "sampleSeconds is longer than measureSeconds";
        else if (Repeats < 1) error = "repeats must be at least 1";
        else if (SoakHours <= 0) error = "soakHours must be above 0";
        else if (TabSwitchSeconds <= 0) error = "tabSwitchSeconds must be above 0";
        else if (EchoCount < 1) error = "echoCount must be at least 1";
        else if (EchoSeconds <= 0) error = "echoSeconds must be above 0";
        else if (Thresholds.LeakMbPerHour <= 0 || Thresholds.EchoMs <= 0 || Thresholds.StallMs <= 0 || Thresholds.FrameMs <= 0) error = "every threshold must be above 0";
        return error.Length == 0;
    }

    public IReadOnlyList<int> CountsOf(ScenarioOptions scenario) => scenario.CliCounts ?? CliCounts;

    public long BytesOf(ScenarioOptions scenario) => scenario.BytesPerSecondPerCli ?? BytesPerSecondPerCli;

    public string UiHostFilePath() => Path.GetFullPath(Environment.ExpandEnvironmentVariables(UiHostFile));

    public string ChatHostFilePath() => Path.GetFullPath(Environment.ExpandEnvironmentVariables(ChatHostFile));

    public string ChatHostExePath() => Environment.ExpandEnvironmentVariables(ChatHostExe);

    public static string ExePath(FrontendOptions frontend) => Environment.ExpandEnvironmentVariables(frontend.Exe);

    /// <summary>The folder one invocation's results go in, results\&lt;utc&gt;\ under the results root: the workspace temp
    /// root unless a setting names another, never the repo.</summary>
    public string ResultsFolder(DateTime utc)
    {
        return Path.Combine(Root(), "results", utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>Where each started frontend's throwaway profile folder goes, beside the results.</summary>
    public string ProfilesFolder() => Path.Combine(Root(), "profiles");

    string Root() => Path.GetFullPath(
        ResultsRoot.Length > 0 ? Environment.ExpandEnvironmentVariables(ResultsRoot) : Path.Combine(TempRoot(), "frontend-stress"));

    static string TempRoot()
    {
        var temp = Environment.GetEnvironmentVariable("MINDATTIC_TEMP");
        return string.IsNullOrWhiteSpace(temp) ? Path.GetTempPath() : Path.Combine(temp, "Temp");
    }

    static string[] Names(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static bool Add(List<int> list, int value) { list.Add(value); return true; }

    static bool Number(string value, out double number) =>
        double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);

    static bool Keep<T>(List<T> items, string[] names, Func<T, string> nameOf, out string missing)
    {
        missing = names.FirstOrDefault(n => !items.Any(i => string.Equals(nameOf(i), n, StringComparison.OrdinalIgnoreCase))) ?? "";
        if (missing.Length > 0 || names.Length == 0) return false;
        items.RemoveAll(i => !names.Contains(nameOf(i), StringComparer.OrdinalIgnoreCase));
        return true;
    }
}
