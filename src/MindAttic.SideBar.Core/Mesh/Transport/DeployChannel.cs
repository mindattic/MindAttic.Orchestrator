using System.Text.Json;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>One file of a build: its path under the build folder, its size and its SHA-256.</summary>
public sealed record DeployFile(string Path, long Size, string Sha256);

/// <summary>A build's manifest (docs/electron/mesh-transport.md section 9): the core app, the commit it was built from, its vN and
/// every file, and the runtime identifier it was built for (M.ORCH-T3937; absent from older senders, whose builds are
/// <see cref="DeployChannel.LegacyRid"/>).</summary>
public sealed record DeployManifest(string App, string Commit, int Version, IReadOnlyList<DeployFile> Files, string? Rid = null);

/// <summary>A deploy channel's control message: the sender's <c>manifest</c>, the receiver's <c>ready</c> or <c>refused</c>, and its
/// <c>applied</c> with the update path's exit code once the verified build was handed to it. The receiver's <c>ready</c> and
/// <c>refused</c> carry its own runtime identifier (M.ORCH-T3937; absent from older nodes).</summary>
public sealed record DeployMessage(string Type, DeployManifest? Manifest = null, bool Ok = false, int Exit = 0, string? Reason = null, string? Rid = null);

/// <summary>What a deploy came to: whether the node applied it, the update path's exit code, why not, and whether it went over
/// the mesh link or today's path (<see cref="DeployChannel.ShipOrFallbackAsync"/>), and the runtime identifier the node's
/// <c>ready</c> or <c>refused</c> named (null from an older node, or when it never answered; M.ORCH-T4752).</summary>
public sealed record DeployResult(bool Ok, int Exit, string? Reason, bool OverLink = true, string? Rid = null);

/// <summary>The deploy channel's numbers, each a bounded setting: the largest build a node takes, and how long its update path may
/// run before the sender stops waiting for the answer.</summary>
public sealed record DeployOptions(long MaxBuildBytes, TimeSpan ApplyTimeout, FileTransferOptions Files)
{
    public static DeployOptions From(OrchestratorSettings s) => new(
        s.MeshDeployMaxMb * 1024L * 1024,
        TimeSpan.FromMinutes(s.MeshDeployTimeoutMinutes),
        FileTransferOptions.From(s));

    public static DeployOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>
/// Builds between nodes on the <see cref="ChannelKinds.Deploy"/> channel (M.ORCH-T3703, docs/electron/mesh-transport.md section 9).
/// The sender sends the build's <see cref="DeployManifest"/>; the receiver checks it (a core app, a commit hash, within
/// <see cref="DeployOptions.MaxBuildBytes"/>, paths under its staging folder) and answers <c>ready</c>; each file then follows as
/// a <see cref="FileTransfer"/> on the same channel, chunked, SHA-256 checked against the manifest and resumable, into the staging
/// folder for that app and commit. Once every file is verified the build is handed to the node's existing update path (the
/// <c>apply</c> the node registered: update-node-app.ps1, whose run.ps1 -Redeploy keeps the busy gate and CliHost survival), and
/// its exit code goes back as <c>applied</c>. Only nodes the roster names as issuers may open the channel (<see cref="FromIssuers"/>).
/// </summary>
public static class DeployChannel
{
    private static readonly Regex Sha = new("^[0-9A-Fa-f]{7,40}$");

    private const string FromElsewhere = "deploys from another machine";

    /// <summary>The runtime identifier of a build whose manifest names none: senders before M.ORCH-T3937 only ever built for Windows.</summary>
    public const string LegacyRid = "win-x64";

    /// <summary>The runtime identifier <paramref name="manifest"/>'s build is for.</summary>
    public static string RidOf(DeployManifest manifest) => string.IsNullOrWhiteSpace(manifest.Rid) ? LegacyRid : manifest.Rid.Trim();

    private static readonly Regex RidShape = new("^[a-z0-9]+(-[a-z0-9]+)+$");

    /// <summary>Whether <paramref name="rid"/> is shaped like a runtime identifier (win-x64, linux-arm64), so it can name a folder.</summary>
    public static bool IsRid(string? rid) => rid is { Length: <= 32 } && RidShape.IsMatch(rid);

    /// <summary>Serves the deploy channel on <paramref name="channels"/> for peers <paramref name="allowed"/> lets in: builds are
    /// staged under <paramref name="staging"/> and handed to <paramref name="apply"/>, which returns the update path's exit code. Whose
    /// machine this is (<paramref name="here"/>, <see cref="NodeOwnership.Here"/> when null) is asked by <see cref="ReceiveAsync"/>,
    /// whoever was let in.</summary>
    public static void Register(ChannelRegistry channels, Func<string, bool> allowed, string staging, DeployOptions options,
        Func<DeployManifest, string, CancellationToken, Task<int>> apply, Action<string>? log = null, Func<NodeOwnership>? here = null) =>
        channels.Register(ChannelKinds.Deploy, async (channel, cancel) =>
        {
            var result = await ReceiveAsync(channel, staging, options, apply, cancel, here);
            log?.Invoke(result.Ok
                ? $"deploy from {FileTransfer.Short(channel.PeerNodeId)} applied"
                : $"deploy from {FileTransfer.Short(channel.PeerNodeId)} not applied: {result.Reason}");
        }, allowed);

    /// <summary>Who may deploy to this node: members the roster names as issuers, and doesn't refuse.</summary>
    public static Func<string, bool> FromIssuers(Func<RosterBody?> roster) => nodeId =>
        roster() is { } body && body.Member(nodeId) is { } member && member.Has(RosterMember.Issuer) && !body.Refuses(nodeId, DateTimeOffset.UtcNow);

    /// <summary>The manifest of the build in <paramref name="folder"/>: every file under it that <see cref="Travels"/>, hashed, for
    /// <paramref name="rid"/> (this machine's runtime identifier when null: the folder is the build deployed here).</summary>
    public static DeployManifest Manifest(string folder, string app, string commit, int version, string? rid = null)
    {
        var newest = SideBySideRoots.ToDictionary(root => root, root => CliHostInstalls.Sort(
            (Directory.Exists(Path.Combine(folder, root)) ? Directory.EnumerateDirectories(Path.Combine(folder, root)) : [])
                .Select(dir => CliHostInstalls.Parse(Path.GetFileName(dir), dir)).OfType<CliHostInstalls.Installed>()).LastOrDefault()?.Name,
            StringComparer.OrdinalIgnoreCase);
        return new(app, commit, version,
            [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(file => (file, path: Path.GetRelativePath(folder, file).Replace('\\', '/')))
                .Where(f => Travels(f.path, newest))
                .Select(f => new DeployFile(f.path, new FileInfo(f.file).Length, FileTransfer.Hash(f.file)))],
            rid ?? Platform.Os.CurrentRuntimeId);
    }

    /// <summary>The install folder's parts that keep a version folder per build, <c>&lt;part&gt;\&lt;version&gt;-&lt;stamp&gt;\</c>.</summary>
    private static readonly string[] SideBySideRoots = [CliHostInstalls.FolderName, GatewayInstalls.FolderName, TermViewerInstalls.FolderName];

    private static readonly Regex Aside = new(@"\.old-[0-9a-f]{8}$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether the file at <paramref name="path"/> (relative, '/'-separated) is part of the build (M.ORCH-T4568). Left behind:
    /// run.ps1's <c>Previous\</c> builds, its <c>*.staging</c> folders, the <c>*.old-xxxxxxxx</c> copies Copy-Published renames
    /// aside, and every version folder of a side-by-side part but the newest (<paramref name="newest"/>, by part); only the
    /// receiver's run.ps1 -Staged installs, and it takes none of them.
    /// </summary>
    public static bool Travels(string path, IReadOnlyDictionary<string, string?> newest)
    {
        var parts = path.Split('/');
        if (parts.Length > 1 && string.Equals(parts[0], "Previous", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts[..^1].Any(dir => dir.EndsWith(".staging", StringComparison.OrdinalIgnoreCase))) return false;
        if (Aside.IsMatch(parts[^1])) return false;
        return parts.Length < 3 || !newest.TryGetValue(parts[0], out var keep) || keep is null
            || CliHostInstalls.Parse(parts[1], "") is null || string.Equals(parts[1], keep, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ships the build in <paramref name="folder"/> over <paramref name="link"/> when there is one and its peer serves
    /// deploy; otherwise runs <paramref name="fallback"/>, today's path (<c>node update</c> over SSH).</summary>
    public static async Task<DeployResult> ShipOrFallbackAsync(ChannelRegistry channels, IPeerLink? link, string folder, DeployManifest manifest,
        DeployOptions options, Func<CancellationToken, Task<DeployResult>> fallback, CancellationToken cancel = default)
    {
        if (link is null) return await fallback(cancel);
        PeerChannel channel;
        try { channel = await channels.OpenAsync(link, ChannelKinds.Deploy, cancel: cancel); }
        catch (Exception e) when (e is ChannelRefusedException or IOException && !cancel.IsCancellationRequested) { return await fallback(cancel); }
        await using (channel) return await SendAsync(channel, folder, manifest, options, cancel);
    }

    /// <summary>Sends <paramref name="manifest"/> and its files from <paramref name="folder"/> on an open deploy channel, then waits
    /// for the node's answer.</summary>
    public static async Task<DeployResult> SendAsync(PeerChannel channel, string folder, DeployManifest manifest, DeployOptions options, CancellationToken cancel = default)
    {
        await WriteAsync(channel, new DeployMessage("manifest", manifest), cancel);
        var answer = await ReadAsync(channel, options.Files.Stall, cancel);
        if (answer is not { Type: "ready" }) return new(false, 0, answer?.Reason ?? "the node didn't answer the manifest", Rid: answer?.Rid);
        foreach (var file in manifest.Files)
        {
            var sent = await FileTransfer.SendAsync(channel, Path.Combine(folder, file.Path), file.Path, file.Sha256, options.Files, cancel: cancel);
            if (!sent.Ok) return new(false, 0, $"{file.Path}: {sent.Reason}", Rid: answer.Rid);
        }
        var applied = await ReadAsync(channel, options.ApplyTimeout, cancel);
        return applied is { Type: "applied" } ? new(applied.Ok, applied.Exit, applied.Reason, Rid: answer.Rid)
            : new(false, 0, applied?.Reason ?? "the node ended the channel before applying", Rid: answer.Rid);
    }

    /// <summary>Receives a build on <paramref name="channel"/> into <paramref name="staging"/> and hands it to
    /// <paramref name="apply"/> once every file is verified. A kept node, or one that can't say whose it is, takes no build from
    /// anyone (M.ORCH-T5007): <paramref name="ownership"/> is asked before anything is staged and again before the build is applied.</summary>
    public static async Task<DeployResult> ReceiveAsync(PeerChannel channel, string staging, DeployOptions options,
        Func<DeployManifest, string, CancellationToken, Task<int>> apply, CancellationToken cancel = default, Func<NodeOwnership>? ownership = null)
    {
        ownership ??= NodeOwnership.Here;
        var message = await ReadAsync(channel, options.Files.Stall, cancel);
        if (message is not { Type: "manifest", Manifest: { } manifest }) return new(false, 0, "no manifest");
        var folder = Path.Combine(staging, $"{manifest.App}-{manifest.Commit}");
        var here = Platform.Os.CurrentRuntimeId;
        if ((ownership().Refusal(FromElsewhere) ?? Refusal(manifest, folder, options, here)) is { } refused)
        {
            await WriteAsync(channel, new DeployMessage("refused", Reason: refused, Rid: here), cancel);
            return new(false, 0, refused);
        }
        await WriteAsync(channel, new DeployMessage("ready", Rid: here), cancel);
        foreach (var file in manifest.Files)
        {
            var got = await FileTransfer.ReceiveAsync(channel, folder, options.Files, offer =>
                offer.Path == file.Path && offer.Size == file.Size && offer.Sha256 == file.Sha256 ? null : $"the offer isn't {file.Path} as the manifest names it", cancel);
            if (!got.Ok) return new(false, 0, $"{file.Path}: {got.Reason}");
        }
        if (ownership().Refusal(FromElsewhere) is { } kept)
        {
            await WriteAsync(channel, new DeployMessage("applied", Reason: kept), cancel);
            return new(false, 0, kept);
        }
        int exit;
        try { exit = await apply(manifest, folder, cancel); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await WriteAsync(channel, new DeployMessage("applied", Reason: $"the update path failed: {e.Message}"), cancel);
            return new(false, -1, e.Message);
        }
        var reason = exit == 0 ? null : $"the update path stopped with exit {exit}";
        await WriteAsync(channel, new DeployMessage("applied", Ok: exit == 0, Exit: exit, Reason: reason), cancel);
        return new(exit == 0, exit, reason);
    }

    /// <summary>Why <paramref name="manifest"/> can't be staged in <paramref name="folder"/>, or null. A build for another runtime
    /// identifier than <paramref name="here"/> (this node's) is refused before anything else.</summary>
    public static string? Refusal(DeployManifest manifest, string folder, DeployOptions options, string? here = null)
    {
        here ??= Platform.Os.CurrentRuntimeId;
        if (!string.Equals(RidOf(manifest), here, StringComparison.OrdinalIgnoreCase)) return $"the build is for {RidOf(manifest)} and this node runs {here}";
        if (!MeshBuildReport.IsCoreApp(manifest.App)) return $"'{manifest.App}' isn't a core app";
        if (!Sha.IsMatch(manifest.Commit)) return $"'{manifest.Commit}' isn't a commit hash";
        if (manifest.Files is not { Count: > 0 }) return "the manifest names no files";
        if (manifest.Files.Any(f => f.Size < 0) || manifest.Files.Sum(f => f.Size) > options.MaxBuildBytes) return $"the build is over this node's {options.MaxBuildBytes}-byte limit";
        if (manifest.Files.FirstOrDefault(f => FileTransfer.Inside(folder, f.Path) is null) is { } outside) return $"'{outside.Path}' isn't a path under the staging folder";
        if (manifest.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Files.Count) return "the manifest names a file twice";
        return null;
    }

    private static ValueTask WriteAsync(PeerChannel channel, DeployMessage message, CancellationToken cancel) =>
        channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, ChannelFraming.Json), cancel);

    private static async Task<DeployMessage?> ReadAsync(PeerChannel channel, TimeSpan wait, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(wait);
        return await channel.ReceiveAsync(timeout.Token) is { Length: > 0 } message ? JsonSerializer.Deserialize<DeployMessage>(message, ChannelFraming.Json) : null;
    }
}
