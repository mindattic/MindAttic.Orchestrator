using System.Diagnostics;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// The running dashboard's capture of its own window (M.ORCH-T2792): <see cref="RequestAsync"/> hands it <c>--capture &lt;nonce&gt;</c>
/// down its single-instance pipe, in whichever Windows session it runs (the gateway may run in session 0, where there is no screen
/// to scrape), and waits for it to write <c>capture-&lt;nonce&gt;.png</c> and then <c>capture-&lt;nonce&gt;.json</c> (<see cref="Report"/>)
/// in <see cref="Directory"/>; both are read and deleted. Nothing here throws but on cancellation.
/// </summary>
public static class DashboardCapture
{
    /// <summary>Where captures land until the asker reads them.</summary>
    public static string Directory { get; } = Path.Combine(Settings.JsonStore.LiveDirectory, "captures");

    /// <summary>What the dashboard says about a capture: the sidebar's pixel rectangle in it (null when it isn't shown), or why
    /// there's no capture.</summary>
    public sealed record Report(string Nonce, PixelRect? Sidebar, string? Error);

    /// <summary>The capture's PNG for <paramref name="nonce"/>.</summary>
    public static string PngPath(string nonce, string? directory = null) => Path.Combine(directory ?? Directory, $"capture-{nonce}.png");

    /// <summary>The capture's report for <paramref name="nonce"/>, written after the PNG.</summary>
    public static string ReportPath(string nonce, string? directory = null) => Path.Combine(directory ?? Directory, $"capture-{nonce}.json");

    /// <summary>The dashboard's side: writes <paramref name="png"/> (when there is one), then the report, each atomically. False
    /// when they couldn't be written.</summary>
    public static bool Write(Report report, byte[]? png, string? directory = null)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory ?? Directory);
            if (png is not null) WriteAtomically(PngPath(report.Nonce, directory), png);
            WriteAtomically(ReportPath(report.Nonce, directory), JsonSerializer.SerializeToUtf8Bytes(report));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { OrchestratorLog.For("Capture").Warning(ex, "Couldn't write the dashboard capture {Nonce:l}", report.Nonce); } catch (Exception) { }
            return false;
        }
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Asks the running dashboard for its capture and waits up to <paramref name="timeout"/>: the PNG and the sidebar's
    /// rectangle in it, or null and why not.</summary>
    public static async Task<(byte[]? Png, PixelRect? Sidebar, string? Error)> RequestAsync(TimeSpan timeout, CancellationToken ct, string? directory = null)
    {
        var nonce = QuickLoadAllReport.NewNonce();
        string[] args = [DashboardRequest.CaptureArg, nonce];
        if (!DashboardSessions().Any(session => SingleInstance.TryHandOff(SingleInstance.DashboardName, args, session)))
            return (null, null, "no MindAttic.Orchestrator dashboard is running here (or it didn't answer)");
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (Read(nonce, directory) is { } report)
            {
                byte[]? png = null;
                try { if (report.Error is null) png = await File.ReadAllBytesAsync(PngPath(nonce, directory), ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { report = report with { Error = "its capture couldn't be read: " + ex.Message }; }
                Delete(nonce, directory);
                return png is null ? (null, null, report.Error ?? "it wrote no capture") : (png, report.Sidebar, null);
            }
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        Delete(nonce, directory);
        return (null, null, $"the dashboard took the request but wrote no capture within {timeout.TotalSeconds:0}s");
    }

    private static Report? Read(string nonce, string? directory)
    {
        try
        {
            var path = ReportPath(nonce, directory);
            return File.Exists(path) ? JsonSerializer.Deserialize<Report>(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private static void Delete(string nonce, string? directory)
    {
        foreach (var path in new[] { PngPath(nonce, directory), ReportPath(nonce, directory) })
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The Windows sessions a dashboard may run in: this process's own first, then each one a dashboard process runs in.</summary>
    internal static IEnumerable<int> DashboardSessions()
    {
        var sessions = new List<int> { Process.GetCurrentProcess().SessionId };
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Installer.ExeName)))
            using (p)
                try { if (!sessions.Contains(p.SessionId)) sessions.Add(p.SessionId); }
                catch (InvalidOperationException) { }
        return sessions;
    }
}
