using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.Client.Hosting;

/// <summary>What <c>uihost.json</c> says of a listening UiHost, with the socket path filled in.</summary>
public sealed record HostEndpoint(string Host, string HostVersion, int Pid, int Port, string Path, string Epoch, string TokenHash)
{
    /// <summary>The loopback address of the host's socket.</summary>
    public Uri SocketUri => new($"ws://127.0.0.1:{Port}{Path}");
}

/// <summary>A current discovery file and its token, or why the host it names can't be reused. The reason never holds the token.</summary>
public sealed record DiscoveryResult(HostEndpoint? Endpoint, string? Token, string? Reason)
{
    public bool Ok => Endpoint is not null && Token is not null;
}

/// <summary>
/// Reads UiHost's discovery and token files and finds its exe, as the Electron kit's main process does (M.ORCH-T4203).
/// </summary>
public static class HostDiscovery
{
    /// <summary><c>sha256:&lt;lowercase hex&gt;</c> of the token's UTF-8 bytes.</summary>
    public static string TokenHash(string token) =>
        $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)))}";

    /// <summary>Constant-time comparison of two token hashes.</summary>
    public static bool HashesEqual(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>True when a process with this id is running.</summary>
    public static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    /// <summary>
    /// Reads both files. Stale when either is missing or malformed, the host's protocol range excludes this client's, its
    /// process is gone, or the token does not hash to the file's <c>tokenHash</c>.
    /// </summary>
    public static DiscoveryResult Read(string folder, Func<int, bool>? isAlive = null) =>
        Read(folder, BackendOptions.DiscoveryFileName, BackendOptions.TokenFileName, isAlive);

    /// <summary>
    /// <see cref="Read(string, Func{int, bool}?)"/> for another host that writes the same pair of files under its own names,
    /// as ChatHost writes <c>chathost.json</c> and <c>chathost.token</c> (M.ORCH-T4718).
    /// </summary>
    public static DiscoveryResult Read(string folder, string discoveryFile, string tokenFile, Func<int, bool>? isAlive = null)
    {
        static DiscoveryResult Stale(string reason) => new(null, null, reason);

        JsonElement file;
        try
        {
            file = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(folder, discoveryFile))).RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return Stale($"no readable {discoveryFile}");
        }

        if (file.ValueKind != JsonValueKind.Object
            || !Int(file, "protocolVersion", out var max) || !Int(file, "minProtocolVersion", out var min)
            || !Int(file, "pid", out var pid) || !Int(file, "port", out var port) || port is <= 0 or >= 65536
            || !Text(file, "host", out var host) || !Text(file, "hostVersion", out var hostVersion)
            || !Text(file, "epoch", out var epoch) || !Text(file, "tokenHash", out var tokenHash))
            return Stale($"{discoveryFile} is malformed");

        var path = BackendOptions.DefaultSocketPath;
        if (file.TryGetProperty("path", out var pathValue) && pathValue.ValueKind != JsonValueKind.Null)
        {
            if (pathValue.ValueKind != JsonValueKind.String || !pathValue.GetString()!.StartsWith('/'))
                return Stale($"{discoveryFile} is malformed");
            path = pathValue.GetString()!;
        }

        if (BackendOptions.ProtocolVersion < min || BackendOptions.ProtocolVersion > max)
            return Stale($"the host speaks protocol {min}-{max}, not {BackendOptions.ProtocolVersion}");
        if (!(isAlive ?? IsProcessAlive)(pid))
            return Stale($"host pid {pid} is not running");

        string token;
        try
        {
            token = File.ReadAllText(System.IO.Path.Combine(folder, tokenFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Stale($"no readable {tokenFile}");
        }

        return HashesEqual(TokenHash(token), tokenHash)
            ? new(new HostEndpoint(host, hostVersion, pid, port, path, epoch, tokenHash), token, null)
            : Stale($"{tokenFile} does not match tokenHash");
    }

    /// <summary>
    /// The paths searched for UiHost's exe, in Electron's order: the <c>MINDATTIC_UIHOST_EXE</c> variable alone when set;
    /// else beside the app, the installed <c>..\UiHost</c>, then each dev build above the app's folder, this build's
    /// configuration first and within it each folder under <c>bin\{configuration}</c>, the newest first (M.ORCH-T4810).
    /// </summary>
    public static IReadOnlyList<string> ExeCandidates(string appFolder, string? fromEnvironment, bool debugFirst)
    {
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return [System.IO.Path.GetFullPath(fromEnvironment, appFolder)];

        var candidates = new List<string>
        {
            System.IO.Path.Combine(appFolder, BackendOptions.ExeName),
            System.IO.Path.GetFullPath(System.IO.Path.Combine(appFolder, "..", BackendOptions.InstallFolder, BackendOptions.ExeName)),
        };
        string[] configurations = debugFirst ? ["Debug", "Release"] : ["Release", "Debug"];
        for (var folder = Directory.GetParent(appFolder); folder is not null; folder = folder.Parent)
        {
            var bin = System.IO.Path.Combine(folder.FullName, BackendOptions.DevProject, "bin");
            if (!Directory.Exists(bin)) continue;
            candidates.AddRange(configurations.SelectMany(c => NewestFirst(System.IO.Path.Combine(bin, c)))
                .Select(build => System.IO.Path.Combine(build, BackendOptions.ExeName)));
            break;
        }
        return candidates;
    }

    /// <summary>The folders in <paramref name="folder"/>, the most recently written first; none when it is missing.</summary>
    private static IEnumerable<string> NewestFirst(string folder) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Select(d => d.FullName)
            : [];

    /// <summary>The first candidate that exists; throws naming every path searched when none does.</summary>
    public static string LocateExe(IReadOnlyList<string> candidates) =>
        candidates.FirstOrDefault(File.Exists)
        ?? throw new FileNotFoundException($"UiHost was not found. Searched: {string.Join("; ", candidates)}");

    private static bool Int(JsonElement file, string name, out int value)
    {
        value = 0;
        return file.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    private static bool Text(JsonElement file, string name, out string value)
    {
        value = "";
        if (!file.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString()!;
        return true;
    }
}
