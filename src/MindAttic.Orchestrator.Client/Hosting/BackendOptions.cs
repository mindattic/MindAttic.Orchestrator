using System.Globalization;

namespace MindAttic.Orchestrator.Client.Hosting;

/// <summary>
/// How a .NET frontend finds, starts and watches UiHost (M.ORCH-T4203, docs/electron/maui.md): the names it shares with the
/// Electron kit's backend supervisor and every wait it makes, each with the kit's default. The frontend gives its name
/// (M.ORCH-T4359; the MAUI app's is <c>maui</c>): its log is <c>{name}.log</c> and a wait is overridden by the environment
/// variable <c>MINDATTIC_{NAME}_&lt;SETTING&gt;</c> (for example <c>MINDATTIC_MAUI_HELLOTIMEOUTMS</c>), kept within its range.
/// </summary>
public sealed record BackendOptions
{
    public BackendOptions(string name)
    {
        Name = name;
        Role = name;
        Client = $"{name}-host";
        LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", AppName, $"{name}.log");
    }

    /// <summary>The frontend's name, lower case: <c>maui</c>.</summary>
    public string Name { get; }

    /// <summary>UiHost's app name: its discovery folder is <c>%LOCALAPPDATA%\MindAttic\Orchestrator</c>.</summary>
    public const string AppName = "Orchestrator";

    /// <summary>The discovery file UiHost writes when it listens.</summary>
    public const string DiscoveryFileName = "uihost.json";

    /// <summary>The file holding the token whose hash the discovery file names.</summary>
    public const string TokenFileName = "uihost.token";

    /// <summary>The variable a started UiHost reads its token from; the token is never an argument.</summary>
    public const string TokenEnvVar = "MINDATTIC_UIHOST_TOKEN";

    /// <summary>The variable that fixes UiHost's port; cleared for a UiHost this app starts.</summary>
    public const string PortEnvVar = "MINDATTIC_UIHOST_PORT";

    /// <summary>When set, the only path searched for UiHost's exe.</summary>
    public const string ExeEnvVar = "MINDATTIC_UIHOST_EXE";

    /// <summary>UiHost's exe; no <c>.exe</c> off Windows (M.ORCH-T4001).</summary>
    public static readonly string ExeName = OperatingSystem.IsWindows() ? "MindAttic.Orchestrator.UiHost.exe" : "MindAttic.Orchestrator.UiHost";

    /// <summary>The folder beside the app's own that an install puts UiHost in.</summary>
    public const string InstallFolder = "UiHost";

    /// <summary>UiHost's project folder and its build output, searched from the app's folder upwards in a dev tree.</summary>
    public const string DevProject = "MindAttic.Orchestrator.UiHost";
    public static readonly string DevFramework = OperatingSystem.IsWindows() ? "net10.0-windows" : "net10.0";

    /// <summary>The protocol version this client speaks.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>The role and the client name given in <c>session.hello</c>: the frontend's name and <c>{name}-host</c>.</summary>
    public string Role { get; init; }
    public string Client { get; init; }

    /// <summary>The socket path of a host whose discovery file names none.</summary>
    public const string DefaultSocketPath = "/bridge";

    /// <summary>How long <c>session.hello</c> may take before the host counts as stale.</summary>
    public int HelloTimeoutMs { get; init; } = 5_000;

    /// <summary>How long a started UiHost has to write its discovery file. 90 s (M.ORCH-T4635): the first start after an install
    /// took 19 s on SnowCrash, past the old 20 s with no margin, and a frontend started alone then never connected.</summary>
    public int DiscoveryTimeoutMs { get; init; } = 90_000;

    /// <summary>How often the discovery file is read while a started UiHost comes up.</summary>
    public int DiscoveryPollMs { get; init; } = 200;

    /// <summary>How often the connected UiHost's process is checked.</summary>
    public int WatchIntervalMs { get; init; } = 2_000;

    /// <summary>The first wait before a restart, the longest one, how it grows and how much it varies (0 to 1).</summary>
    public int BackoffInitialMs { get; init; } = 250;
    public int BackoffMaxMs { get; init; } = 10_000;
    public double BackoffMultiplier { get; init; } = 2;
    public double BackoffJitter { get; init; } = 0.3;

    /// <summary>More than this many exits within <see cref="CrashLoopWindowMs"/> stops the restarts.</summary>
    public int CrashLoopMaxRestarts { get; init; } = 5;
    public int CrashLoopWindowMs { get; init; } = 60_000;

    /// <summary>A page watching a slice is told of its changes at most once in this long (M.ORCH-T4204).</summary>
    public int UiPatchBatchMs { get; init; } = 16;

    /// <summary>How long a call to UiHost may take before it is cancelled.</summary>
    public int RequestTimeoutMs { get; init; } = 30_000;

    /// <summary>The folder holding the discovery and token files.</summary>
    public string DiscoveryFolder { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", AppName);

    /// <summary>The app's log file (M.ORCH-T4329), <c>{name}.log</c> beside the discovery file; <c>MINDATTIC_{NAME}_LOGPATH</c> names another.</summary>
    public string LogPath { get; init; }

    /// <summary>A log file larger than this when the app starts is set aside as <c>.1</c> and a new one begun.</summary>
    public int LogMaxBytes { get; init; } = 5_000_000;

    /// <summary>The defaults of the frontend named <paramref name="name"/> with each wait the environment overrides.</summary>
    public static BackendOptions FromEnvironment(string name, Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var defaults = new BackendOptions(name);
        var prefix = $"MINDATTIC_{name.ToUpperInvariant()}_";
        int Int(string name, int fallback, int min, int max) =>
            int.TryParse(read(prefix + name.ToUpperInvariant()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, min, max) : fallback;
        double Number(string name, double fallback, double min, double max) =>
            double.TryParse(read(prefix + name.ToUpperInvariant()), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, min, max) : fallback;
        return defaults with
        {
            HelloTimeoutMs = Int(nameof(HelloTimeoutMs), defaults.HelloTimeoutMs, 100, 120_000),
            DiscoveryTimeoutMs = Int(nameof(DiscoveryTimeoutMs), defaults.DiscoveryTimeoutMs, 1_000, 300_000),
            DiscoveryPollMs = Int(nameof(DiscoveryPollMs), defaults.DiscoveryPollMs, 20, 10_000),
            WatchIntervalMs = Int(nameof(WatchIntervalMs), defaults.WatchIntervalMs, 100, 60_000),
            BackoffInitialMs = Int(nameof(BackoffInitialMs), defaults.BackoffInitialMs, 0, 60_000),
            BackoffMaxMs = Int(nameof(BackoffMaxMs), defaults.BackoffMaxMs, 0, 600_000),
            BackoffMultiplier = Number(nameof(BackoffMultiplier), defaults.BackoffMultiplier, 1, 10),
            BackoffJitter = Number(nameof(BackoffJitter), defaults.BackoffJitter, 0, 1),
            CrashLoopMaxRestarts = Int(nameof(CrashLoopMaxRestarts), defaults.CrashLoopMaxRestarts, 0, 1_000),
            CrashLoopWindowMs = Int(nameof(CrashLoopWindowMs), defaults.CrashLoopWindowMs, 1_000, 3_600_000),
            UiPatchBatchMs = Int(nameof(UiPatchBatchMs), defaults.UiPatchBatchMs, 0, 1_000),
            RequestTimeoutMs = Int(nameof(RequestTimeoutMs), defaults.RequestTimeoutMs, 100, 600_000),
            LogPath = read(prefix + "LOGPATH") is { Length: > 0 } path ? path : defaults.LogPath,
            LogMaxBytes = Int(nameof(LogMaxBytes), defaults.LogMaxBytes, 10_000, 1_000_000_000),
        };
    }

    /// <summary>The wait before restart <paramref name="attempt"/> (1-based): capped growth with jitter either way.</summary>
    public int BackoffDelayMs(int attempt, double random)
    {
        var grown = Math.Min(BackoffMaxMs, BackoffInitialMs * Math.Pow(BackoffMultiplier, Math.Max(0, attempt - 1)));
        var jitter = Math.Clamp(BackoffJitter, 0, 1);
        return (int)Math.Round(Math.Clamp(grown * (1 - jitter + 2 * jitter * random), 0, BackoffMaxMs));
    }
}
