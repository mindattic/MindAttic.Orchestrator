using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// The running dashboard's own shared UI replica (M.ORCH-T3042): <see cref="RequestAsync"/> hands it <c>--ui-replica &lt;nonce&gt;</c>
/// down its single-instance pipe, as <see cref="DashboardCapture"/> asks for a capture, and waits for it to write
/// <c>replica-&lt;nonce&gt;.json</c> (<see cref="Report"/>) in <see cref="Directory"/>, which is read and deleted. What it holds, not a
/// fresh catch-up, so <c>orchestrator mesh compare</c> sees a dashboard that missed a row. Nothing here throws but on cancellation.
/// </summary>
public static class DashboardReplica
{
    /// <summary>Where reports land until the asker reads them.</summary>
    public static string Directory { get; } = Path.Combine(Settings.JsonStore.LiveDirectory, "replicas");

    /// <summary>What the dashboard answers: its replica's <see cref="MeshUiReplica.Dump"/>, or why there's none.</summary>
    public sealed record Report(string Nonce, UiDump? Dump, string? Error);

    /// <summary>The report for <paramref name="nonce"/>.</summary>
    public static string ReportPath(string nonce, string? directory = null) => Path.Combine(directory ?? Directory, $"replica-{nonce}.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The dashboard's side: writes the report atomically. False when it couldn't be written.</summary>
    public static bool Write(Report report, string? directory = null)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory ?? Directory);
            var path = ReportPath(report.Nonce, directory);
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(report, Json));
            File.Move(path + ".tmp", path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { OrchestratorLog.For("Replica").Warning(ex, "Couldn't write the dashboard's UI replica {Nonce:l}", report.Nonce); } catch (Exception) { }
            return false;
        }
    }

    /// <summary>Asks the running dashboard for its replica and waits up to <paramref name="timeout"/>: the dump, or null and why not.</summary>
    public static async Task<(UiDump? Dump, string? Error)> RequestAsync(TimeSpan timeout, CancellationToken ct, string? directory = null)
    {
        var nonce = QuickLoadAllReport.NewNonce();
        string[] args = [DashboardRequest.ReplicaArg, nonce];
        if (!DashboardCapture.DashboardSessions().Any(session => SingleInstance.TryHandOff(SingleInstance.DashboardName, args, session)))
            return (null, "no MindAttic.Orchestrator dashboard is running here (or it didn't answer)");
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (Read(nonce, directory) is { } report)
            {
                Delete(nonce, directory);
                return report.Dump is { } dump ? (dump, null) : (null, report.Error ?? "it wrote no replica");
            }
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        Delete(nonce, directory);
        return (null, $"the dashboard took the request but wrote no replica within {timeout.TotalSeconds:0}s");
    }

    /// <summary>The report for <paramref name="nonce"/> once it is written, else null.</summary>
    public static Report? Read(string nonce, string? directory = null)
    {
        try
        {
            var path = ReportPath(nonce, directory);
            return File.Exists(path) ? JsonSerializer.Deserialize<Report>(File.ReadAllBytes(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private static void Delete(string nonce, string? directory)
    {
        try { File.Delete(ReportPath(nonce, directory)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
