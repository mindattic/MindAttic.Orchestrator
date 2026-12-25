using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// This machine's side of <see cref="MeshBuilds"/> (M.ORCH-T2737): reads each core app's <c>&lt;Release folder&gt;\&lt;repo&gt;\.publish.json</c>
/// (written by deploy-lib.ps1's <c>Write-PublishSidecar</c>) and reports the commit it was built from. The label beside it is display
/// only: SideBar's <c>vN</c> (the sidecar's <c>version</c>, M.ORCH-T3035), the other apps' own product version.
/// </summary>
public static class MeshBuildReport
{
    /// <summary>The apps every mesh node runs the same build of (M.ORCH-T2735).</summary>
    public static readonly string[] CoreApps = ["MindAttic.Vault", "MindAttic.Tickets", MindAttic.SideBar.Platform.SideBarNames.Repo, "MindAttic.Launcher", "MindAttic.Scheduler"];

    /// <summary>The core app <paramref name="app"/> means: itself, or this repo's <see cref="MindAttic.SideBar.Platform.SideBarNames.Repo"/>
    /// for one of its earlier names (<see cref="MindAttic.SideBar.Platform.SideBarNames.LegacyRepos"/>), which <c>--app</c> still takes and a
    /// peer on an older build still sends (M.ORCH-T5276).</summary>
    public static string CoreApp(string app) =>
        MindAttic.SideBar.Platform.SideBarNames.LegacyRepos.Contains(app, StringComparer.Ordinal) ? MindAttic.SideBar.Platform.SideBarNames.Repo : app;

    /// <summary>Whether <paramref name="app"/> names a core app, under its name or an earlier one (<see cref="CoreApp"/>).</summary>
    public static bool IsCoreApp(string app) => CoreApps.Contains(CoreApp(app), StringComparer.Ordinal);

    /// <summary>The folder under the Release folder that <paramref name="app"/> is installed in: its own name, which for this repo is
    /// the engine's, <c>MindAttic.Orchestrator</c> (M.ORCH-T4971), under any of the repo's names.</summary>
    public static string InstallFolder(string app) =>
        CoreApp(app) == MindAttic.SideBar.Platform.SideBarNames.Repo ? MindAttic.SideBar.Platform.SideBarNames.Engine : app;

    /// <summary><paramref name="app"/>'s checkout in <paramref name="workspace"/>: its own folder, or for this repo
    /// <see cref="MindAttic.SideBar.Platform.SideBarNames.RepoCheckout"/>, which falls back to the repo's earlier folder names.</summary>
    public static string Checkout(string workspace, string app) =>
        CoreApp(app) == MindAttic.SideBar.Platform.SideBarNames.Repo ? MindAttic.SideBar.Platform.SideBarNames.RepoCheckout(workspace) : Path.Combine(workspace, app);

    public const string SidecarName = ".publish.json";

    /// <summary>What an app's <c>.publish.json</c> says about its build. <see cref="PublishedUtc"/> is null when the file has none;
    /// <see cref="Version"/> is the built commit's <c>vN</c> that run.ps1 writes for SideBar, null when absent or malformed.</summary>
    public sealed record Sidecar(string Commit, bool Dirty, DateTime? PublishedUtc, string? Version = null);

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
            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                && System.Text.RegularExpressions.Regex.IsMatch(v.GetString()!.Trim(), @"^v\d+$") ? v.GetString()!.Trim() : null;
            return new(commit.GetString()!.Trim(), dirty, published, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary><paramref name="app"/>'s display label: the sidecar's <see cref="Sidecar.Version"/> when it has one, the version of the
    /// commit that was built (M.ORCH-T3035); otherwise from its deployed exe in <paramref name="appDir"/> (SideBar's daemon exe,
    /// <see cref="MindAttic.SideBar.Platform.SideBarNames.Daemon"/>, not the legacy copy a locked file can leave on the previous build; any other's
    /// <c>&lt;app&gt;.exe</c> first, else the first by name): SideBar's <c>v{major}</c>, any other's product version without its
    /// <c>+commit</c>. Null when none.</summary>
    public static string? Label(string app, string appDir, Sidecar? sidecar = null)
    {
        if (sidecar?.Version is { } built) return built;
        try
        {
            var main = CoreApp(app) == MindAttic.SideBar.Platform.SideBarNames.Repo ? MindAttic.SideBar.Platform.SideBarNames.Daemon : app;
            var exe = Directory.EnumerateFiles(appDir, "*.exe")
                .OrderBy(f => string.Equals(Path.GetFileNameWithoutExtension(f), main, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (exe is null) return null;
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (CoreApp(app) == MindAttic.SideBar.Platform.SideBarNames.Repo) return info.FileMajorPart > 0 ? $"v{info.FileMajorPart}" : null;
            var version = (info.ProductVersion ?? info.FileVersion)?.Split('+')[0].Trim();
            return string.IsNullOrEmpty(version) ? null : version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Writes one app's build to <c>mesh_builds</c>; false while the shared schema is older than <see cref="MeshBuilds.SchemaVersion"/>.</summary>
    public delegate bool Reporter(string app, string commit, string? label, bool dirty, DateTime? publishedUtc);

    /// <summary>The daemon's side: every <c>MeshBuildReportSeconds</c> (Vault) a background task reads the core apps' sidecars and reports
    /// each one whose commit, dirty flag or publish time changed since it was last written, so the tick never waits on the shared
    /// database. A missing or unreadable sidecar is skipped; a schema older than v6, an unreachable database or a hub that can't answer writes nothing, quietly,
    /// and the next pass tries again. On a member's own machine whose keeper turned <c>MemberAutoUpdate</c> on, the same pass starts the
    /// update waiting for them (<see cref="MemberUpdates.Auto"/>, M.ORCH-T5007); <paramref name="autoUpdate"/> stands in for that.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, Reporter?>? reporterFor = null, Func<string>? releaseFolder = null, Func<string?>? autoUpdate = null)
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
                // Only the real daemon's keeper, reporting to the real mesh, installs anything unless told how.
                var auto = settings.MemberAutoUpdate ? autoUpdate ?? (reporterFor is null ? AutoUpdate : null) : null;
                pass = Task.Run(() =>
                {
                    Pass(reporter, folder);
                    if (auto?.Invoke() is { } line) lock (gate) pending.Add((false, line));
                });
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
                var dir = Path.Combine(folder, InstallFolder(app));
                if (ReadSidecar(dir) is not { } sidecar || reported.TryGetValue(app, out var was) && was == sidecar) continue;
                var label = Label(app, dir, sidecar);
                try
                {
                    if (!reporter(app, sidecar.Commit, label, sidecar.Dirty, sidecar.PublishedUtc)) return;
                }
                catch (Exception ex) when (ex is SqlException or InvalidOperationException or MeshStoreException) { return; }
                reported[app] = sidecar;
                lock (gate)
                    pending.Add((false, $"mesh: {app} build {sidecar.Commit[..Math.Min(7, sidecar.Commit.Length)]}{(label is null ? "" : $" ({label})")}{(sidecar.Dirty ? " dirty" : "")} reported"));
            }
        }

        private static string? AutoUpdate() =>
            MemberUpdates.Here.Auto(DateTimeOffset.UtcNow, (app, version, commit) => MemberUpdates.Start(app, version, commit, hidden: true));

        private static Reporter? Default(OrchestratorSettings settings) => MeshBuilds.For(settings) is { } builds ? builds.Report : null;
    }
}
