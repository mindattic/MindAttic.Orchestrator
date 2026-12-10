using System.Diagnostics;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// The ChatHost a page's chat relay connects to (M.ORCH-T4718), found and started as Electron's <c>main/chatHost.ts</c> does:
/// per connect, a live one from <c>chathost.json</c> and <c>chathost.token</c> in <see cref="ChatHostLaunches.DiscoveryFolder"/>, else one started
/// detached and waited for. ChatHost makes its own token and its lock makes a second start exit, so it outlives the window
/// and is never stopped here. The token is read only by the relays in this assembly; it is not logged and never handed to
/// the page.
/// </summary>
public sealed class ChatHostFinder
{
    public const string DiscoveryFileName = ChatHostLaunches.DiscoveryFileName;
    public const string TokenFileName = ChatHostLaunches.TokenFileName;
    public const string ExeEnvVar = ChatHostLaunches.ExeEnvVar;

    public const string NotStarted = "ChatHost could not be started.";
    public const string NotFound = "ChatHost was not found.";

    // As in chatHost.ts: how long a started ChatHost has to write a live chathost.json, and how often it is read meanwhile.
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private readonly object _gate = new();
    private Task<RelayHost.Live>? _starting;

    /// <summary>The ways to start ChatHost: <see cref="ChatHostLaunches.Of"/>, the one copy UiHost shares (M.ORCH-T4720).</summary>
    public static IReadOnlyList<ChatHostLaunches.Launch> Launches(string appFolder, string? fromEnvironment) =>
        ChatHostLaunches.Of(appFolder, fromEnvironment);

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
        var found = HostDiscovery.Read(ChatHostLaunches.DiscoveryFolder, DiscoveryFileName, TokenFileName);
        return found.Ok ? new RelayHost.Live(found.Endpoint!, found.Token!) : null;
    }

    private async Task<RelayHost.Live> StartAsync()
    {
        var (found, launches) = ChatHostLaunches.ForThisProcess();
        var launch = found ?? throw new RelayException($"{NotFound} Searched: {string.Join("; ", launches.Select(l => l.File))}");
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
