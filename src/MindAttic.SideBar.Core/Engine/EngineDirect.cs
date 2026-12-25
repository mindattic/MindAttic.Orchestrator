using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Chats;
using MindAttic.SideBar.Engine.Contract;

namespace MindAttic.SideBar.Engine;

/// <summary>
/// The Engine API (M.ORCH-T5042, docs/SERVICES.md): JSON-RPC 2.0 on the kit's loopback host, served by the daemon only. Its
/// discovery file and user-only token are the kit's <c>uihost.json</c> and <c>uihost.token</c> under <see cref="Folder"/>, so a
/// caller authenticates as it does to UiHost's /ui: <c>session.hello</c> with the token, then its calls.
/// </summary>
public static class EngineEndpoint
{
    /// <summary>The kit's app name for the engine host: the folder under <c>%LOCALAPPDATA%\MindAttic</c> holding its discovery files.</summary>
    public const string AppName = "Orchestrator.Engine";

    /// <summary>The socket path.</summary>
    public const string SocketPath = "/engine";

    /// <summary>The Engine API version the daemon serves (engine.ping's apiVersion); bumped when a method's shape changes.</summary>
    public const int ApiVersion = 1;

    /// <summary>Where the daemon writes its discovery files.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", AppName);
}

/// <summary>
/// One call to the daemon's Engine API from a process with no standing link (UiHost, the CLI): its socket found through
/// <see cref="EngineEndpoint.Folder"/>, <c>session.hello</c> as <paramref name="role"/>, the call, then closed. Throws when the
/// daemon isn't running, can't be reached or refuses.
/// </summary>
public static class EngineDirect
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The daemon's Engine API socket on this machine.</summary>
    public static IChatHostConnector Connector() => new ChatHostSocket(EngineEndpoint.Folder, "uihost", EngineEndpoint.SocketPath);

    /// <summary>Calls <paramref name="method"/> with <paramref name="parameters"/> and answers its raw result.</summary>
    public static Task<JsonNode?> CallAsync(string method, JsonObject parameters, string role = "cli", CancellationToken cancel = default,
        TimeSpan? timeout = null) =>
        ChatHostDirect.RunAsync(call => call(method, parameters), Connector(), "the daemon's Engine API", role, cancel, timeout);

    /// <summary>Calls <paramref name="method"/> with <paramref name="parameters"/> (a contract record) and answers its result as <typeparamref name="T"/>.</summary>
    public static async Task<T> CallAsync<T>(string method, object parameters, string role = "cli", CancellationToken cancel = default,
        TimeSpan? timeout = null)
    {
        var node = JsonSerializer.SerializeToNode(parameters, parameters.GetType(), Json) as JsonObject ?? [];
        var result = await CallAsync(method, node, role, cancel, timeout).ConfigureAwait(false);
        return result.Deserialize<T>(Json) ?? throw new InvalidOperationException($"The daemon's Engine API answered {method} with nothing.");
    }

    /// <summary>Opens the message of a start whose wait ended with no answer (the daemon may still start the CLI), M.ORCH-T5346.</summary>
    public const string StartWaitEnded = "the daemon (MindAttic.Orchestrator.Daemon.exe) was asked and the wait ended after";

    /// <summary>Asks the daemon to start <paramref name="p"/>'s CLI (engine.cli.start, M.ORCH-T5045), waiting up to
    /// <paramref name="wait"/>; a daemon that isn't running or doesn't answer is a failed start saying so, never a throw.</summary>
    public static EngineCliStarted StartCli(EngineCliStartParams p, TimeSpan wait, string role = "uihost")
    {
        try { return Task.Run(() => CallAsync<EngineCliStarted>(EngineMethodNames.CliStart, p, role, timeout: wait)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException)
        {
            return new(false, null, $"{StartWaitEnded} {wait.TotalSeconds:0} seconds without an answer; the daemon's start may still finish, so check its sessions before starting again");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or JsonException)
        {
            return new(false, null, $"the daemon (MindAttic.Orchestrator.Daemon.exe) didn't start it: start the daemon and try again ({ex.Message})");
        }
    }

    /// <summary>Asks the daemon to end CLI <paramref name="id"/> and its CliHost (engine.cli.stop, M.ORCH-T5105), waiting up to
    /// <paramref name="wait"/> (the socket's own timeout when null); a daemon that isn't running or doesn't answer is a failed stop
    /// saying so, never a throw.</summary>
    public static EngineCliStopped StopCli(string id, TimeSpan? wait = null, string role = "cli")
    {
        try { return Task.Run(() => CallAsync<EngineCliStopped>(EngineMethodNames.CliStop, new EngineCliStopParams(id), role, timeout: wait)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or JsonException)
        {
            return new(false, $"the daemon (MindAttic.Orchestrator.Daemon.exe) didn't stop it: start the daemon and try again ({ex.Message})");
        }
    }

    /// <summary>Asks the daemon to open <paramref name="email"/>'s sign-in (engine.logins.signIn, M.ORCH-T5057); a daemon that isn't
    /// running or doesn't answer within <paramref name="wait"/> is a sign-in not opened, saying so, never a throw.</summary>
    public static EngineSignInStarted SignIn(string email, TimeSpan wait, string role = "uihost")
    {
        try { return Task.Run(() => CallAsync<EngineSignInStarted>(EngineMethodNames.LoginsSignIn, new EngineLoginsSignInParams(email), role, timeout: wait)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or JsonException)
        {
            return new(false, null, $"the daemon (MindAttic.Orchestrator.Daemon.exe) didn't open it: start the daemon and try again ({ex.Message})");
        }
    }

    /// <summary>How sign-in <paramref name="id"/> stands (engine.logins.signInState, M.ORCH-T5057); null when the daemon isn't
    /// running or doesn't answer within <paramref name="wait"/>.</summary>
    public static EngineSignInState? SignInState(string id, TimeSpan wait, string role = "uihost")
    {
        try { return Task.Run(() => CallAsync<EngineSignInState>(EngineMethodNames.LoginsSignInState, new EngineLoginsSignInStateParams(id), role, timeout: wait)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The daemon's list of running CLIs (engine.cli.list, M.ORCH-T5049), waiting up to <paramref name="wait"/>; null
    /// when the daemon isn't running or doesn't answer.</summary>
    public static EngineClis? ListClis(TimeSpan wait, string role = "uihost")
    {
        try { return Task.Run(() => CallAsync<EngineClis>(EngineMethodNames.CliList, new EngineCliListParams(), role, timeout: wait)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
