using System.Text.Json;
#if WINDOWS
using System.Windows.Media;
using System.Windows.Media.Imaging;
#endif
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh capture [--out file]</c> (M.ORCH-T2792): the running dashboard renders its own window to a PNG (it is asked
/// down its pipe, so this works from the gateway in session 0 too) within <c>MeshCaptureTimeoutSeconds</c>; prints the file and a
/// <c>sidebar x,y,w,h</c> line. The gateway's <c>GET /mesh/capture</c> runs it. Exit 2 naming why there's no capture.
/// </summary>
internal sealed class MeshCaptureCommand : AsyncCommand<MeshCaptureCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--out <FILE>")]
        [System.ComponentModel.Description("Where to write the PNG (default here.png in the current folder).")]
        public string? Out { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var (png, sidebar, error) = await DashboardCapture.RequestAsync(TimeSpan.FromSeconds(Ctx.Settings.MeshCaptureTimeoutSeconds), CancellationToken.None);
        if (png is null) { Console.Out.WriteLine($"No capture: {error}."); return 2; }
        var path = Path.GetFullPath(settings.Out ?? "here.png");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Out.WriteLine($"No capture: couldn't write {path}: {ex.Message}.");
            return 2;
        }
        Console.Out.WriteLine(path);
        if (sidebar is { } s) Console.Out.WriteLine(MeshCompareCommand.SidebarPrefix + s);
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh replica [--json]</c> (M.ORCH-T3042): the shared UI replica the running dashboard holds, as it holds it (asked
/// down its pipe, so this works from the gateway in session 0 too): scope, restore epoch, watermark, the rows the store answered and
/// the edits still waiting for its answer. The gateway's <c>GET /mesh/ui-live</c> runs it. Exit 2 naming why there's none.
/// </summary>
internal sealed class MeshReplicaCommand : AsyncCommand<MeshReplicaCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the scope, epoch, watermark, every row and the outbox as JSON.")]
        public bool Json { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var (dump, error) = await DashboardReplica.RequestAsync(TimeSpan.FromSeconds(Ctx.Settings.MeshCaptureTimeoutSeconds), CancellationToken.None);
        if (dump is null) { Console.Out.WriteLine($"No replica: {error}."); return 2; }
        if (settings.Json) { Console.Out.WriteLine(JsonSerializer.Serialize(dump, UiCli.Indented)); return 0; }
        var pending = dump.Outbox ?? [];
        Console.Out.WriteLine($"Scope {dump.Scope}, restore epoch {dump.Epoch}, watermark {dump.Watermark}, {dump.Rows.Count} rows, {pending.Count} pending.");
        foreach (var row in dump.Rows.OrderBy(r => r.Key, StringComparer.Ordinal))
            Console.Out.WriteLine($"  {row.Key} = {(row.Deleted ? "(deleted)" : UiCli.Plain(row.Value ?? "null"))} rev {row.Rev}");
        foreach (var op in pending)
            Console.Out.WriteLine($"  pending {op.Key} = {(op.Deleted ? "(deleted)" : UiCli.Plain(op.Value ?? "null"))} on rev {op.BaseRev}, {op.Attempts} attempt{(op.Attempts == 1 ? "" : "s")}");
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh compare [node] [--out dir]</c> (M.ORCH-T2792): this machine's dashboard and a mesh peer's (through its
/// gateway's <c>GET /mesh/capture</c>, on this machine's peer key), each rendered by the dashboard itself, written as
/// <c>&lt;node&gt;.png</c>, <c>&lt;here&gt;.png</c> and a side-by-side <c>compare.png</c>, with the mean pixel difference of the two
/// sidebars (0 identical, 100 black against white). Beside them it compares the two nodes' shared UI state (M.ORCH-T2997): this
/// machine's <c>orchestrator ui dump --json</c> and the peer's through its gateway's <c>GET /mesh/ui-dump</c>, naming every key whose
/// value, revision or deleted flag differs (<c>--json</c> prints it all as JSON). Unless <c>--no-live</c>, it also reads each node's
/// running dashboard's own replica (M.ORCH-T3042: <c>orchestrator mesh replica</c> here, the peer's <c>GET /mesh/ui-live</c>) and
/// diffs each against its node's catch-up (another epoch, a missed or stale row, an edit still pending) and the two against each
/// other, so a dashboard that missed a row shows. The peer's three reads go over its mesh link when <c>mesh.transport</c> selects the
/// MindAttic transport, asked of this machine's own gateway, and over Tailscale when it selects that too and the link didn't answer
/// (M.ORCH-T4242); a line names which carried them. With no node named, the one paired peer. Exit 1 when the states differ; 2 naming a node that couldn't be captured or whose state couldn't be read, and why.
/// </summary>
internal sealed class MeshCompareCommand : AsyncCommand<MeshCompareCommand.Settings>
{
    /// <summary>The line <c>mesh capture</c> names the sidebar's rectangle on.</summary>
    internal const string SidebarPrefix = "sidebar ";

    private const int Gap = 16;
    private const uint GapColour = 0xFF202020;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NODE]")]
        [System.ComponentModel.Description("The mesh peer to compare with, by machine name; the one paired peer when left out.")]
        public string? Node { get; init; }

        [CommandOption("--out <DIR>")]
        [System.ComponentModel.Description("The folder for the PNGs (default: compare\\<time> under the Orchestrator's data folder).")]
        public string? Out { get; init; }

        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the files, the pixel difference and every differing shared UI key as JSON.")]
        public bool Json { get; init; }

        [CommandOption("--no-live")]
        [System.ComponentModel.Description("Skip the running dashboards' own replicas; compare only each node's fresh catch-up.")]
        public bool NoLive { get; init; }
    }

    /// <summary>The paired mesh peer <paramref name="node"/> names, or the one paired peer when it's left out; null (and why, said to the
    /// console, <paramref name="verb"/> as in "the node to compare with") when there's no such peer, or more than one to pick from.</summary>
    internal static GatewayRemote? ResolvePeer(OrchestratorSettings s, string? node, string verb)
    {
        var here = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        var peers = s.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && !string.Equals(r.Name, here, StringComparison.OrdinalIgnoreCase)).ToList();
        if (node is { Length: > 0 } named)
        {
            var remote = GatewayRemotes.Find(s.Gateway, named.Trim());
            if (remote is null) { AnsiConsole.MarkupLine($"[red]No mesh machine named {Markup.Escape(named)} is known here: orchestrator mesh join pairs this machine with the mesh's members.[/]"); return null; }
            if (!GatewayRemotes.IsMeshPeer(remote)) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)} is a gateway remote here but not a paired mesh peer: run orchestrator mesh join (--again to pair anew).[/]"); return null; }
            return remote;
        }
        if (peers.Count == 1) return peers[0];
        AnsiConsole.MarkupLine(peers.Count == 0
            ? $"[red]This machine has no paired mesh peer to {Markup.Escape(verb)} (orchestrator mesh join).[/]"
            : $"[red]Name the node to {Markup.Escape(verb)}: {Markup.Escape(string.Join(", ", peers.Select(p => p.Name)))}.[/]");
        return null;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var s = store.LoadSettings();
        var here = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        if (ResolvePeer(s, settings.Node, "compare with") is not { } remote) return 1;

        var timeout = TimeSpan.FromSeconds(s.MeshCaptureTimeoutSeconds);
        var local = DashboardCapture.RequestAsync(timeout, CancellationToken.None);
        var localDump = Task.Run(() => UiCli.CaughtUp(out _, out _) is { } replica ? MeshCompare.ParseDump(UiCli.DumpJson(replica)) : null);
        var localLive = settings.NoLive ? null : DashboardReplica.RequestAsync(timeout, CancellationToken.None);
        (byte[]? Png, PixelRect? Sidebar, string? Error) peer;
        (string? Json, string? Error) peerDumpText;
        (string? Json, string? Error) peerLiveText = default;
        var via = new List<string>();
        // The peer's gateway runs mesh capture there, which waits up to that machine's own timeout; allow for the trip as well.
        // Each read goes over the peer's mesh link when mesh.transport selects it (M.ORCH-T4242), one after another: a link
        // carries one rpc channel at a time.
        var wait = timeout + TimeSpan.FromSeconds(30);
        var transport = s.Gateway.MeshTransport;
        var gateway = MeshPaths.UsesTransport(transport) ? GatewayClient.LocalRemote() : null;
        using (var own = gateway is null ? null : new GatewayClient(gateway))
        using (var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name)))
        {
            const string down = "this machine's gateway isn't running, so no mesh link carries it";
            var none = Task.FromResult<(string? Json, string? Error)>((null, down));
            var shot = await PeerRpc.OverAsync(transport,
                async () => own is null ? (null, down) : Shot(await own.PeerCaptureAsync(remote.Name, wait, CancellationToken.None)),
                async () => Shot(await client.CaptureAsync(wait, CancellationToken.None)));
            peer = (shot.Answer?.Item1, shot.Answer?.Item2, shot.Error);
            via.Add(shot.Via);
            var state = await PeerRpc.OverAsync(transport,
                () => own is null ? none : own.PeerUiDumpAsync(remote.Name, wait, CancellationToken.None),
                () => client.UiDumpAsync(wait, CancellationToken.None));
            peerDumpText = (state.Answer, state.Error);
            via.Add(state.Via);
            if (localLive is not null)
            {
                var live = await PeerRpc.OverAsync(transport,
                    () => own is null ? none : own.PeerUiDumpAsync(remote.Name, wait, CancellationToken.None, live: true),
                    () => client.UiDumpAsync(wait, CancellationToken.None, live: true));
                peerLiveText = (live.Answer, live.Error);
                via.Add(live.Via);
            }
        }
        var path = MeshPaths.Reader(s)(remote.Name);
        var mine = await local;
        var mineDump = await localDump;
        // M.ORCH-T4831: the window capture and the dashboard replica come from the OLD WPF dashboard; with the new frontends on
        // UiHost it often isn't running, so each is skipped, saying why, and the shared UI state is still compared.
        var captured = mine.Png is not null && peer.Png is not null;
        if (mine.Png is null) AnsiConsole.MarkupLine($"[yellow]No window comparison: {Markup.Escape(here)} couldn't be captured:[/] {Markup.Escape(mine.Error ?? "")}.");
        else if (peer.Png is null) AnsiConsole.MarkupLine($"[yellow]No window comparison: {Markup.Escape(remote.Name)} couldn't be captured:[/] {Markup.Escape(peer.Error ?? "")}.");
        if (mineDump is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(here)}'s shared UI state couldn't be read.[/]"); return 2; }
        var peerDump = MeshCompare.ParseDump(peerDumpText.Json);
        if (peerDump is null)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)}'s shared UI state couldn't be read:[/] {Markup.Escape(peerDumpText.Error ?? "its answer wasn't a ui dump")}.");
            return 2;
        }
        UiDump? mineLive = null, peerLive = null;
        if (localLive is not null)
        {
            var (dump, error) = await localLive;
            var peerReplica = MeshCompare.ParseDump(peerLiveText.Json);
            if (dump is null) AnsiConsole.MarkupLine($"[yellow]No replica comparison: {Markup.Escape(here)}'s dashboard replica couldn't be read:[/] {Markup.Escape(error ?? "")}.");
            else if (peerReplica is null) AnsiConsole.MarkupLine($"[yellow]No replica comparison: {Markup.Escape(remote.Name)}'s dashboard replica couldn't be read:[/] {Markup.Escape(peerLiveText.Error ?? "its answer wasn't a replica")}.");
            else (mineLive, peerLive) = (dump, peerReplica);
        }

        string? herePath = null, peerPath = null, comparePath = null;
        double? score = null;
        var region = "whole window (a sidebar wasn't reported)";
        if (captured)
        {
            string dir;
            try
            {
                dir = Path.GetFullPath(settings.Out ?? Path.Combine(JsonStore.LiveDirectory, "compare", DateTime.Now.ToString("yyyyMMdd-HHmmss")));
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                AnsiConsole.MarkupLine($"[red]Couldn't make the output folder:[/] {Markup.Escape(ex.Message)}");
                return 1;
            }
#if WINDOWS
            Bgra32 a, b;
            try { (a, b) = (Decode(mine.Png!), Decode(peer.Png!)); }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
            {
                AnsiConsole.MarkupLine($"[red]A capture isn't a PNG this machine can read:[/] {Markup.Escape(ex.Message)}");
                return 2;
            }
#endif
            herePath = Path.Combine(dir, FileName(here) + ".png");
            peerPath = Path.Combine(dir, FileName(remote.Name) + ".png");
            if (string.Equals(herePath, peerPath, StringComparison.OrdinalIgnoreCase)) peerPath = Path.Combine(dir, FileName(remote.Name) + "-peer.png");
            await File.WriteAllBytesAsync(herePath, mine.Png!);
            await File.WriteAllBytesAsync(peerPath, peer.Png!);
#if WINDOWS
            comparePath = Path.Combine(dir, "compare.png");
            await File.WriteAllBytesAsync(comparePath, Encode(MeshCompare.SideBySide(a, b, Gap, GapColour)));

            score = MeshCompare.MeanDifference(a, mine.Sidebar ?? MeshCompare.Whole(a), b, peer.Sidebar ?? MeshCompare.Whole(b));
#else
            // Composing and scoring the captures needs WPF imaging, which only the Windows build carries (M.ORCH-T4664).
#endif
            if (mine.Sidebar is not null && peer.Sidebar is not null) region = "sidebar";
        }
        var differences = MeshCompare.DiffState(mineDump.Rows, peerDump.Rows);
        IReadOnlyList<StateDifference> liveHere = mineLive is null ? [] : MeshCompare.DiffLive(mineDump, mineLive);
        IReadOnlyList<StateDifference> livePeer = peerLive is null ? [] : MeshCompare.DiffLive(peerDump, peerLive);
        IReadOnlyList<StateDifference> liveBetween = mineLive is null || peerLive is null ? [] : MeshCompare.DiffState(mineLive.Rows, peerLive.Rows);
        var identical = differences.Count == 0 && liveHere.Count == 0 && livePeer.Count == 0 && liveBetween.Count == 0;
        if (settings.Json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new
            {
                Here = new { Machine = here, Png = herePath, mineDump.Scope, mineDump.Epoch, mineDump.Watermark, Keys = mineDump.Rows.Count },
                Peer = new { Machine = remote.Name, Png = peerPath, peerDump.Scope, peerDump.Epoch, peerDump.Watermark, Keys = peerDump.Rows.Count, path.Path, path.LatencyMs, Via = via },
                Compare = comparePath,
                Region = mine.Sidebar is not null && peer.Sidebar is not null ? "sidebar" : "window",
                MeanPixelDifference = score,
                Identical = identical,
                Differences = Sides(differences),
                Live = mineLive is null || peerLive is null ? null : new
                {
                    Here = new { mineLive.Epoch, mineLive.Watermark, Keys = mineLive.Rows.Count, Pending = mineLive.Outbox?.Count ?? 0, Differences = Sides(liveHere) },
                    Peer = new { peerLive.Epoch, peerLive.Watermark, Keys = peerLive.Rows.Count, Pending = peerLive.Outbox?.Count ?? 0, Differences = Sides(livePeer) },
                    Between = Sides(liveBetween),
                },
            }, UiCli.Indented));
            return identical ? 0 : 1;
        }
        if (herePath is not null) Console.Out.WriteLine(herePath);
        if (peerPath is not null) Console.Out.WriteLine(peerPath);
        if (comparePath is not null) Console.Out.WriteLine(comparePath);
        Console.Out.WriteLine(PathLine(path));
        Console.Out.WriteLine(ViaLine(remote.Name, via));
        if (!captured) { }
        else if (comparePath is null) Console.Out.WriteLine("No side-by-side PNG or pixel difference: composing the captures needs Windows, so only the two captures were saved.");
        else Console.Out.WriteLine(score is { } d ? $"Mean pixel difference, {region}: {d:0.00} (0 identical, 100 opposite)." : $"Mean pixel difference, {region}: none (the regions share no pixels).");
        if (differences.Count == 0) Console.Out.WriteLine($"Shared UI state: identical ({mineDump.Rows.Count} keys, watermark {mineDump.Watermark}).");
        else Print("Shared UI state", differences, here, remote.Name);
        if (mineLive is not null && peerLive is not null)
        {
            Print($"{here}'s dashboard replica (epoch {mineLive.Epoch}, watermark {mineLive.Watermark})", liveHere, "store", "dashboard");
            Print($"{remote.Name}'s dashboard replica (epoch {peerLive.Epoch}, watermark {peerLive.Watermark})", livePeer, "store", "dashboard");
            Print("Dashboard replicas", liveBetween, here, remote.Name);
        }
        return identical ? 0 : 1;
    }

    /// <summary>The peer's line naming the path it is reached over and its latency (M.ORCH-T3892).</summary>
    internal static string PathLine(MeshPaths.PeerPath path) => $"Path to {path.Machine}: {path.Label}.";

    /// <summary>The peer's line naming what carried its capture, shared UI state and (unless <c>--no-live</c>) replica, in that order
    /// (M.ORCH-T4242): its mesh link or Tailscale.</summary>
    internal static string ViaLine(string machine, IReadOnlyList<string> via)
    {
        string[] what = ["capture", "shared UI state", "dashboard replica"];
        static string Name(string v) => v == MeshDoctor.ViaLink ? "its mesh link" : "Tailscale";
        return via.Distinct().Count() == 1
            ? $"Read from {machine} over {Name(via[0])}."
            : $"Read from {machine}: {string.Join(", ", via.Select((v, i) => $"{what[i]} over {Name(v)}"))}.";
    }

    private static (Tuple<byte[], PixelRect?>? Answer, string? Error) Shot((byte[]? Png, PixelRect? Sidebar, string? Error) capture) =>
        (capture.Png is null ? null : Tuple.Create(capture.Png, capture.Sidebar), capture.Error);

    private static void Print(string what, IReadOnlyList<StateDifference> differences, string left, string right)
    {
        if (differences.Count == 0) { Console.Out.WriteLine($"{what}: matches."); return; }
        Console.Out.WriteLine($"{what}: {differences.Count} key{(differences.Count == 1 ? "" : "s")} differ ({left} | {right}):");
        foreach (var diff in differences)
            Console.Out.WriteLine($"  {diff.Key} [{string.Join(", ", diff.Fields)}]: {Describe(diff.Here)} | {Describe(diff.Peer)}");
    }

    private static IEnumerable<object> Sides(IEnumerable<StateDifference> differences) =>
        differences.Select(d => new { d.Key, d.Fields, Here = Side(d.Here), Peer = Side(d.Peer) });

    private static object? Side(MeshUiState.Row? row) => row is null ? null : new { row.Value, row.Rev, row.Deleted, row.SetBy, row.SetAt };

    private static string Describe(MeshUiState.Row? row) => row is null ? "(none)"
        : $"{(row.Deleted ? "(deleted)" : UiCli.Plain(row.Value ?? "null"))} rev {row.Rev}";

    private static string FileName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

#if WINDOWS
    private static Bgra32 Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = frame.Format == PixelFormats.Bgra32 ? (BitmapSource)frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        return new Bgra32(bgra.PixelWidth, bgra.PixelHeight, pixels);
    }

    private static byte[] Encode(Bgra32 image)
    {
        var source = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Pixels, image.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
#endif
}
