using System.Diagnostics;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// The ChatHost a page's chat relay connects to (M.ORCH-T4718), found and started as Electron's <c>main/chatHost.ts</c> does:
/// per connect, a live one from <c>chathost.json</c> and <c>chathost.token</c> in UiHost's discovery folder, else one started
/// detached and waited for. ChatHost makes its own token and its lock makes a second start exit, so it outlives the window
/// and is never stopped here. The token is read only by the relays in this assembly; it is not logged and never handed to
/// the page.
/// </summary>
public sealed class ChatHostFinder(RelayHost host)
{
    public const string DiscoveryFileName = "chathost.json";
    public const string TokenFileName = "chathost.token";
    public const string ExeEnvVar = "MINDATTIC_CHATHOST_EXE";
    public const string ExeName = "MindAttic.Orchestrator.ChatHost.exe";
    public const string InstallFolder = "ChatHost";
    public const string DevProject = "MindAttic.Orchestrator.ChatHost";
    public const string DevScript = "chathost.cjs";

    public const string NotStarted = "ChatHost could not be started.";
    public const string NotFound = "ChatHost was not found.";

    // As in chatHost.ts: how long a started ChatHost has to write a live chathost.json, and how often it is read meanwhile.
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private readonly object _gate = new();
    private Task<RelayHost.Live>? _starting;

    /// <summary>One way to start ChatHost: <paramref name="File"/> must exist; <paramref name="Command"/> runs with <paramref name="Arguments"/>.</summary>
    public sealed record Launch(string File, string Command, string Arguments);

    /// <summary>
    /// The ways to start ChatHost, in chatHost.ts's order: <c>MINDATTIC_CHATHOST_EXE</c> alone when set; else the installed
    /// <c>..\ChatHost</c> beside the app's folder; then the ChatHost project's dev build above it, its exe and then
    /// <c>node dist\chathost.cjs</c>.
    /// </summary>
    public static IReadOnlyList<Launch> Launches(string appFolder, string? fromEnvironment)
    {
        static Launch Exe(string file) => new(file, file, "");
        if (!string.IsNullOrWhiteSpace(fromEnvironment)) return [Exe(Path.GetFullPath(fromEnvironment, appFolder))];

        var launches = new List<Launch> { Exe(Path.GetFullPath(Path.Combine(appFolder, "..", InstallFolder, ExeName))) };
        for (var folder = Directory.GetParent(appFolder); folder is not null; folder = folder.Parent)
        {
            var dist = Path.Combine(folder.FullName, DevProject, "dist");
            if (!Directory.Exists(dist)) continue;
            launches.Add(Exe(Path.Combine(dist, ExeName)));
            var script = Path.Combine(dist, DevScript);
            launches.Add(new Launch(script, "node", $"\"{script}\""));
            break;
        }
        return launches;
    }

    /// <summary>The live ChatHost, else one started and waited for; concurrent calls share one start. Throws <see cref="RelayException"/>.</summary>
    internal async Task<RelayHost.Live> FindOrStartAsync(CancellationToken cancel)
    {
        if (Find() is { } live) return live;
        Task<RelayHost.Live> starting;
        lock (_gate)
        {
            if (_starting is null || _starting.IsCompleted) _starting = Task.Run(StartAsync, CancellationToken.None);
            starting = _starting;
        }
        return await starting.WaitAsync(cancel).ConfigureAwait(false);
    }

    private RelayHost.Live? Find()
    {
        var found = HostDiscovery.Read(host.DiscoveryFolder, DiscoveryFileName, TokenFileName);
        return found.Ok ? new RelayHost.Live(found.Endpoint!, found.Token!) : null;
    }

    private async Task<RelayHost.Live> StartAsync()
    {
        var launches = Launches(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(ExeEnvVar));
        var launch = launches.FirstOrDefault(l => File.Exists(l.File))
            ?? throw new RelayException($"{NotFound} Searched: {string.Join("; ", launches.Select(l => l.File))}");
        var start = new ProcessStartInfo(launch.Command, launch.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(launch.File)!,
        };
        try
        {
            using var child = Process.Start(start) ?? throw new RelayException(NotStarted);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new RelayException(NotStarted);
        }

        var deadline = Environment.TickCount64 + (long)StartTimeout.TotalMilliseconds;
        for (;;)
        {
            if (Find() is { } live) return live;
            if (Environment.TickCount64 >= deadline)
                throw new RelayException($"ChatHost did not write a live {DiscoveryFileName} within {StartTimeout.TotalSeconds:0} s.");
            await Task.Delay(PollInterval).ConfigureAwait(false);
        }
    }
}
