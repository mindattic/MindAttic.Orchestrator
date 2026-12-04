using System.Windows.Media;
using System.Windows.Media.Imaging;
using MindAttic.Orchestrator.Mesh;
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
/// <c>orchestrator mesh compare [node] [--out dir]</c> (M.ORCH-T2792): this machine's dashboard and a mesh peer's (through its
/// gateway's <c>GET /mesh/capture</c>, on this machine's peer key), each rendered by the dashboard itself, written as
/// <c>&lt;node&gt;.png</c>, <c>&lt;here&gt;.png</c> and a side-by-side <c>compare.png</c>, with the mean pixel difference of the two
/// sidebars (0 identical, 100 black against white). With no node named, the one paired peer. Exit 2 naming a node that couldn't
/// be captured, and why.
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
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var s = store.LoadSettings();
        var here = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        var peers = s.Gateway.Remotes.Where(r => r.SealedPeerKey is not null && !string.Equals(r.Name, here, StringComparison.OrdinalIgnoreCase)).ToList();
        GatewayRemote? remote;
        if (settings.Node is { Length: > 0 } named)
        {
            remote = GatewayRemotes.Find(s.Gateway, named.Trim());
            if (remote is null) { AnsiConsole.MarkupLine($"[red]No mesh machine named {Markup.Escape(named)} is known here: orchestrator mesh join pairs this machine with the mesh's members.[/]"); return 1; }
            if (remote.SealedPeerKey is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)} is a gateway remote here but not a paired mesh peer: run orchestrator mesh join (--again to pair anew).[/]"); return 1; }
        }
        else if (peers.Count == 1) remote = peers[0];
        else
        {
            AnsiConsole.MarkupLine(peers.Count == 0
                ? "[red]This machine has no paired mesh peer to compare with (orchestrator mesh join).[/]"
                : $"[red]Name the node to compare with: {Markup.Escape(string.Join(", ", peers.Select(p => p.Name)))}.[/]");
            return 1;
        }

        var timeout = TimeSpan.FromSeconds(s.MeshCaptureTimeoutSeconds);
        var local = DashboardCapture.RequestAsync(timeout, CancellationToken.None);
        (byte[]? Png, PixelRect? Sidebar, string? Error) peer;
        // The peer's gateway runs mesh capture there, which waits up to that machine's own timeout; allow for the trip as well.
        using (var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name)))
            peer = await client.CaptureAsync(timeout + TimeSpan.FromSeconds(30), CancellationToken.None);
        var mine = await local;
        if (mine.Png is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(here)} couldn't be captured:[/] {Markup.Escape(mine.Error ?? "")}."); return 2; }
        if (peer.Png is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)} couldn't be captured:[/] {Markup.Escape(peer.Error ?? "")}."); return 2; }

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
        Bgra32 a, b;
        try { (a, b) = (Decode(mine.Png), Decode(peer.Png)); }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]A capture isn't a PNG this machine can read:[/] {Markup.Escape(ex.Message)}");
            return 2;
        }
        var herePath = Path.Combine(dir, FileName(here) + ".png");
        var peerPath = Path.Combine(dir, FileName(remote.Name) + ".png");
        if (string.Equals(herePath, peerPath, StringComparison.OrdinalIgnoreCase)) peerPath = Path.Combine(dir, FileName(remote.Name) + "-peer.png");
        var comparePath = Path.Combine(dir, "compare.png");
        await File.WriteAllBytesAsync(herePath, mine.Png);
        await File.WriteAllBytesAsync(peerPath, peer.Png);
        await File.WriteAllBytesAsync(comparePath, Encode(MeshCompare.SideBySide(a, b, Gap, GapColour)));

        Console.Out.WriteLine(herePath);
        Console.Out.WriteLine(peerPath);
        Console.Out.WriteLine(comparePath);
        var score = MeshCompare.MeanDifference(a, mine.Sidebar ?? MeshCompare.Whole(a), b, peer.Sidebar ?? MeshCompare.Whole(b));
        var region = mine.Sidebar is not null && peer.Sidebar is not null ? "sidebar" : "whole window (a sidebar wasn't reported)";
        Console.Out.WriteLine(score is { } d ? $"Mean pixel difference, {region}: {d:0.00} (0 identical, 100 opposite)." : $"Mean pixel difference, {region}: none (the regions share no pixels).");
        return 0;
    }

    private static string FileName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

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
}
