using Microsoft.Extensions.Logging;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.Client.WebRelay;

namespace MindAttic.Orchestrator.WpfShell.Hosting;

/// <summary>
/// The shell's services (M.ORCH-T4368), built once at start from the Client library as the MAUI app builds them: the
/// <see cref="BackendOptions"/> of the frontend named <see cref="Name"/>, its log file, the <see cref="HostConnection"/> that
/// reuses the UiHost in uihost.json or starts one, and the pages' <see cref="OrchestratorClient"/>. Everything here runs off
/// the UI thread; <see cref="Changed"/> is raised on whichever thread changed the connection and the window marshals it.
/// Disposing closes the socket and stops no host.
/// </summary>
public sealed class ShellHost : IAsyncDisposable
{
    /// <summary>The frontend's name: its hello role, its log (<c>wpfshell.log</c>) and its <c>MINDATTIC_WPFSHELL_*</c> settings.</summary>
    public const string Name = "wpfshell";

    private readonly FileLogProvider _log;
    private readonly SliceStore _slices;
    private string? _version;

    public ShellHost()
    {
        Options = BackendOptions.FromEnvironment(Name);
        _log = new FileLogProvider(Options.LogPath, Options.LogMaxBytes);
        var loggers = new LoggerFactory(_log);
        var clientOptions = new OrchestratorClientOptions { UiPatchBatchMs = Options.UiPatchBatchMs, RequestTimeoutMs = Options.RequestTimeoutMs };
        Connection = new HostConnection(Options, new Logger<HostConnection>(loggers));
        _slices = new SliceStore(clientOptions);
        Client = new OrchestratorClient(Connection, _slices, clientOptions, new Logger<OrchestratorClient>(loggers));
        Relay = new RelayHost(Options, new Logger<RelayHost>(loggers));
        Connection.StateChanged += _ => Changed?.Invoke();
    }

    public BackendOptions Options { get; }

    public HostConnection Connection { get; }

    public OrchestratorClient Client { get; }

    /// <summary>The UiHost the shared renderer's relays reach (M.ORCH-T4588); it follows the discovery files and starts no host.</summary>
    public RelayHost Relay { get; }

    /// <summary>The connection's state changed; raised on the thread that changed it, never the UI thread.</summary>
    public event Action? Changed;

    /// <summary>Starts finding or starting UiHost in the background.</summary>
    public void Start() => Connection.Start();

    /// <summary>"MindAttic Orchestrator v1052 (WPF)": N is the connected UiHost's version, kept once seen and left out before.</summary>
    public string WindowTitle()
    {
        _version = Connection.Endpoint?.HostVersion.Split('.')[0] ?? _version;
        return _version is null ? "MindAttic Orchestrator (WPF)" : $"MindAttic Orchestrator v{_version} (WPF)";
    }

    /// <summary>The status bar's connection text: Connecting, Reconnecting or Down with the last error; empty while connected.</summary>
    public string StatusText()
    {
        var state = Connection.State switch
        {
            HostState.Running => null,
            HostState.Restarting => "Reconnecting",
            HostState.Down => "Down",
            _ => "Connecting",
        };
        if (state is null) return "";
        return Connection.LastError is { Length: > 0 } error ? $"{state}: {error}" : state;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync().ConfigureAwait(false);
        await Connection.DisposeAsync().ConfigureAwait(false);
        _slices.Dispose();
        _log.Dispose();
    }

    /// <summary>The one log provider as a factory; the shell references no logging package beyond the Client library's abstractions.</summary>
    private sealed class LoggerFactory(ILoggerProvider provider) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => provider.CreateLogger(categoryName);

        public void AddProvider(ILoggerProvider added) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
