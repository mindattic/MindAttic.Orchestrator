using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// This machine's side of <see cref="MeshBuilds"/> (M.ORCH-T2737): reads each core app's <c>&lt;Release folder&gt;\&lt;repo&gt;\.publish.json</c>
/// (written by deploy-lib.ps1's <c>Write-PublishSidecar</c>) and reports the commit it was built from. The label beside it is display
/// only: the Orchestrator's <c>vN</c>, the other apps' own product version.
/// </summary>
public static class MeshBuildReport
{
    /// <summary>The apps every mesh node runs the same build of (M.ORCH-T2735).</summary>
    public static readonly string[] CoreApps = ["MindAttic.Vault", "MindAttic.Tickets", "MindAttic.Orchestrator", "MindAttic.Launcher", "MindAttic.Scheduler"];

    public const string SidecarName = ".publish.json";

    /// <summary>What an app's <c>.publish.json</c> says about its build. <see cref="PublishedUtc"/> is null when the file has none.</summary>
    public sealed record Sidecar(string Commit, bool Dirty, DateTime? PublishedUtc);

    /// <summary>The sidecar in <paramref name="appDir"/>; null when it's missing, unreadable, not JSON or has no commit.</summary>
    public static Sidecar? ReadSidecar(string appDir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(appDir, SidecarName)));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("commit", out var commit) || commit.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(commit.GetString()))
                return null;
            var dirty = root.TryGetProperty("dirty", out var d) && d.ValueKind == JsonValueKind.True;
            DateTime? published = root.TryGetProperty("publishedAt", out var p) && p.ValueKind == JsonValueKind.String
                && DateTime.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var at)
                ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;
            return new(commit.GetString()!.Trim(), dirty, published);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary><paramref name="app"/>'s display label from its deployed exe in <paramref name="appDir"/> (<c>&lt;app&gt;.exe</c> first, else
    /// the first by name): the Orchestrator's <c>v{major}</c>, any other's product version without its <c>+commit</c>. Null when none.</summary>
    public static string? Label(string app, string appDir)
    {
        try
        {
            var exe = Directory.EnumerateFiles(appDir, "*.exe")
                .OrderBy(f => string.Equals(Path.GetFileNameWithoutExtension(f), app, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (exe is null) return null;
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (app == "MindAttic.Orchestrator") return info.FileMajorPart > 0 ? $"v{info.FileMajorPart}" : null;
            var version = (info.ProductVersion ?? info.FileVersion)?.Split('+')[0].Trim();
            return string.IsNullOrEmpty(version) ? null : version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Writes one app's build to <c>mesh_builds</c>; false while the shared schema is older than <see cref="MeshBuilds.SchemaVersion"/>.</summary>
    public delegate bool Reporter(string app, string commit, string? label, bool dirty, DateTime? publishedUtc);

    /// <summary>The daemon's side: every <c>MeshBuildReportSeconds</c> (Vault) a background task reads the core apps' sidecars and reports
    /// each one whose commit, dirty flag or publish time changed since it was last written, so the tick never waits on the shared
    /// database. A missing or unreadable sidecar is skipped; a schema older than v6 or an unreachable database writes nothing, quietly,
    /// and the next pass tries again.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, Reporter?>? reporterFor = null, Func<string>? releaseFolder = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private readonly Dictionary<string, Sidecar> reported = new(StringComparer.OrdinalIgnoreCase);
        private Task? pass;
        private DateTime last = DateTime.MinValue;

        /// <summary>Starts a pass when one is due and none is running, and hands back the lines finished ones left.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((pass is null || pass.IsCompleted) && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshBuildReportSeconds))
                && (reporterFor ?? Default)(settings) is { } reporter)
            {
                last = nowUtc;
                var folder = (releaseFolder ?? (() => Term.SetupConfig.Current.ReleaseFolder))();
                pass = Task.Run(() => Pass(reporter, folder));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass, run synchronously.</summary>
        public void Pass(Reporter reporter, string folder)
        {
            foreach (var app in CoreApps)
            {
                var dir = Path.Combine(folder, app);
                if (ReadSidecar(dir) is not { } sidecar || reported.TryGetValue(app, out var was) && was == sidecar) continue;
                var label = Label(app, dir);
                try
                {
                    if (!reporter(app, sidecar.Commit, label, sidecar.Dirty, sidecar.PublishedUtc)) return;
                }
                catch (Exception ex) when (ex is SqlException or InvalidOperationException) { return; }
                reported[app] = sidecar;
                lock (gate)
                    pending.Add((false, $"mesh: {app} build {sidecar.Commit[..Math.Min(7, sidecar.Commit.Length)]}{(label is null ? "" : $" ({label})")}{(sidecar.Dirty ? " dirty" : "")} reported"));
            }
        }

        private static Reporter? Default(OrchestratorSettings settings) => MeshBuilds.For(settings) is { } builds ? builds.Report : null;
    }
}
