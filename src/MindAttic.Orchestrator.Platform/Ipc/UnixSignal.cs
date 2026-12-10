using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MindAttic.Orchestrator.Platform.Files;
using MindAttic.Orchestrator.Platform.Paths;

namespace MindAttic.Orchestrator.Platform.Ipc;

/// <summary>
/// <see cref="ILocalSignal"/> on macOS and Linux (M.ORCH-T4259): a Unix domain socket per name in this account's runtime folder,
/// <c>$XDG_RUNTIME_DIR/mindattic/orchestrator/signals</c>, or <c>&lt;data folder&gt;/signals</c> when there is none; the folder is
/// 0700 and each socket 0600, so no other account can reach one. A listener binds the socket and wakes when a connection sends
/// its one byte; a signaller connects and sends it. A connection that closes without one only asked whether anyone listens. A
/// socket file nobody listens on (its owner died) is removed by the first signaller to find it. Nothing polls.
/// </summary>
public sealed class UnixSignal(string folder) : ILocalSignal
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    public UnixSignal() : this(DefaultFolder(Environment.GetEnvironmentVariable, PlatformPaths.Current)) { }

    /// <summary>The folder the sockets go in: under <c>$XDG_RUNTIME_DIR</c> when it is an absolute path, else the data folder.</summary>
    public static string DefaultFolder(Func<string, string?> variable, IPlatformPaths paths) =>
        variable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && runtime.StartsWith('/')
            ? UnixPaths.Join(runtime, "mindattic", "orchestrator", "signals")
            : UnixPaths.Join(paths.DataFolder, "signals");

    /// <summary>The socket for <paramref name="name"/>: the part after its last backslash (a Windows namespace prefix has no
    /// meaning here), or a hash of it when the path would pass <see cref="IpcPipes.MaxSocketPath"/>.</summary>
    public string SocketPath(string name)
    {
        var bare = name[(name.LastIndexOf('\\') + 1)..].Replace('/', '_');
        var path = UnixPaths.Join(folder, bare);
        if (Encoding.UTF8.GetByteCount(path) <= IpcPipes.MaxSocketPath) return path;
        return UnixPaths.Join(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bare)))[..16]);
    }

    public bool Exists(string name) => Connect(name, send: false);

    public bool Signal(string name) => Connect(name, send: true);

    private bool Connect(string name, bool send)
    {
        var path = SocketPath(name);
        if (!File.Exists(path)) return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            if (send) socket.Send([1]);
            return true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused)
        {
            TryDelete(path); // its listener is gone
            return false;
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException) { return false; }
    }

    public IDisposable Listen(string name, Action onSignal)
    {
        IpcPipes.EnsureFolder(folder);
        var path = SocketPath(name);
        TryDelete(path); // a dead listener's socket, or one this listener takes over
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(path));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UserOnlyFile.FileMode);
            socket.Listen(16);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        var stop = new CancellationTokenSource();
        _ = AcceptAsync(socket, onSignal, stop.Token);
        return new Listener(socket, stop, path);
    }

    public IDisposable ListenLatched(string name, Action onSignal)
    {
        var fired = 0;
        return Listen(name, () => { if (Interlocked.Exchange(ref fired, 1) == 0) onSignal(); });
    }

    private static async Task AcceptAsync(Socket socket, Action onSignal, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try { client = await socket.AcceptAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            _ = ReceiveAsync(client, onSignal, ct);
        }
    }

    private static async Task ReceiveAsync(Socket client, Action onSignal, CancellationToken ct)
    {
        int read;
        using (client)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReadTimeout); // a connection that sends nothing doesn't linger
            try { read = await client.ReceiveAsync(new byte[1], SocketFlags.None, timeout.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
        }
        if (read > 0) onSignal();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class Listener(Socket socket, CancellationTokenSource stop, string path) : IDisposable
    {
        public void Dispose()
        {
            stop.Cancel();
            socket.Dispose();
            TryDelete(path);
        }
    }
}
