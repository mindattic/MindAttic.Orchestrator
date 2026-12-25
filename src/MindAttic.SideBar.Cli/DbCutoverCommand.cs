using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Platform.Paths;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db cutover --yes</c> (M.ORCH-T3299): moves this node's store to <c>MindAttic.Orchestrator.&lt;machine&gt;</c>
/// on the mesh server, the runbook's steps 2-7 (<see cref="StoreCutover"/>), and prints a report with no password in it. A mesh
/// peer runs it here through the gateway's <c>POST /mesh/store-cutover</c>. Exit 0 done, 1 failed or rolled back, 2 refused.</summary>
internal sealed class DbCutoverCommand : Command<DbCutoverCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--yes")]
        [Description("Do it: stops the daemon and the dashboard, moves the data and starts them again.")]
        public bool Yes { get; init; }
    }

    /// <summary>Where the local backup goes: the convention other local databases use when they move off a machine.</summary>
    internal const string PreferredBackupFolder = @"R:\Backups\Databases";

    /// <summary><see cref="PreferredBackupFolder"/> where this Windows machine has an R: drive, else <c>Backups\Databases</c> under the
    /// platform's data folder (M.ORCH-T3305: Omni has no R:, and the backup step failed there).</summary>
    internal static string BackupFolder => OperatingSystem.IsWindows() && Directory.Exists(Path.GetPathRoot(PreferredBackupFolder))
        ? PreferredBackupFolder
        : Path.Combine(Directory.GetParent(PlatformPaths.Current.DataFolder)!.FullName, "Backups", "Databases");

    public override int Execute(CommandContext context, Settings settings)
    {
        if (!settings.Yes)
        {
            Console.WriteLine("Refused: db cutover stops the daemon and the dashboard and moves this node's data to the mesh server; run it again with --yes.");
            return 2;
        }
        if (MeshConfig.Load() is not { } mesh)
        {
            Console.WriteLine($"Refused: this machine isn't in a mesh (no {MeshConfig.FilePath}).");
            return 2;
        }
        var steps = new Steps(mesh);
        var report = StoreCutover.Run(steps);
        Console.Write(report.Format(steps.Secrets));
        return report.Ok ? 0 : 1;
    }

    /// <summary>Whether <paramref name="connection"/>'s server is this machine's own SQL Server.</summary>
    internal static bool IsLocal(string connection)
    {
        var host = new SqlConnectionStringBuilder(connection).DataSource.Trim();
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        var end = host.IndexOfAny([',', '\\']);
        if (end >= 0) host = host[..end];
        return host.Trim() is var h && (h is "." or "(local)" or "127.0.0.1" or "::1" || h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || h.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Steps(MeshConfig mesh) : IStoreCutoverSteps
    {
        private readonly OrchestratorDb db = new(OrchestratorDb.LivePath);
        private (string Connection, string Saved)? target;
        private IDisposable? hold;

        public string Database => OrchestratorServer.DefaultDatabase + "." + mesh.Machine;

        /// <summary>The passwords the report must never show: the mesh login's, and the local store's own if it has one.</summary>
        public List<string> Secrets { get; } = [];

        public string? CheckTarget()
        {
            try { target = OrchestratorServer.ForMesh(mesh); }
            catch (ArgumentException ex) { return "the mesh's connection string can't be read: " + ex.Message; }
            if (target is not { } t) return $"the mesh login's password isn't sealed in {MeshSqlLogin.FilePath} for this user; run orchestrator mesh seal-password first.";
            Secrets.Add(new SqlConnectionStringBuilder(t.Connection).Password);
            if (OrchestratorServer.Configured() is { } now && SameStore(now, t.Connection))
                return $"this node already keeps its data in {new OrchestratorServer(now).Describe()}; nothing to move.";
            try { using var _ = new OrchestratorServer(t.Connection).Open(); }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
            {
                return $"{Database} doesn't open on the mesh server with this node's mesh login ({ex.Message}); have the provisioner run orchestrator db host-store --machine {mesh.Machine} first.";
            }
            return null;
        }

        public StoreSnapshot Snapshot()
        {
            var connection = OrchestratorServer.Configured();
            if (connection is not null && new SqlConnectionStringBuilder(connection).Password is { Length: > 0 } p && !Secrets.Contains(p)) Secrets.Add(p);
            var config = File.Exists(OrchestratorServer.ConfigFile) ? File.ReadAllText(OrchestratorServer.ConfigFile) : null;
            var where = connection is null ? "SQLite: " + db.Path : "SQL Server: " + new OrchestratorServer(connection).Describe();
            return new(where, connection, config, StoreCutover.Authoritative(OrchestratorMigration.Counts(db, connection)));
        }

        public string Backup(StoreSnapshot before)
        {
            Directory.CreateDirectory(BackupFolder);
            var stamp = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (before.Connection is null)
            {
                var copy = Path.Combine(BackupFolder, $"orchestrator_{mesh.Machine}_{stamp}.db");
                File.Copy(db.Path, copy, overwrite: true);
                return copy;
            }
            if (!IsLocal(before.Connection))
                throw new InvalidOperationException($"{new OrchestratorServer(before.Connection).Describe()} isn't this machine's own SQL Server; db cutover only moves a local store or the file.");
            var name = new SqlConnectionStringBuilder(before.Connection).InitialCatalog;
            var file = Path.Combine(BackupFolder, $"MindAttic.Orchestrator_Local_{mesh.Machine}_{stamp}.bak");
            using var c = new SqlConnection(new SqlConnectionStringBuilder(before.Connection) { InitialCatalog = "master" }.ConnectionString);
            c.Open();
            using var backup = c.CreateCommand();
            backup.CommandText = $"BACKUP DATABASE [{name.Replace("]", "]]", StringComparison.Ordinal)}] TO DISK = @file WITH COPY_ONLY, CHECKSUM, INIT;";
            backup.Parameters.AddWithValue("@file", file);
            backup.CommandTimeout = 0;
            backup.ExecuteNonQuery();
            return file;
        }

        public bool Stop()
        {
            var dashboard = Installer.DashboardProcessNames.SelectMany(Process.GetProcessesByName).Any();
            // UiHost and the gateway ask for a daemon that is gone (M.ORCH-T4999); not while the data moves.
            hold = Installer.HoldDaemon();
            new Installer().StopInstalledCopies();
            for (var i = 0; i < 20 && Installer.DaemonRunning(); i++) Thread.Sleep(500);
            if (Installer.DaemonRunning()) throw new InvalidOperationException("the daemon is still running after being asked to stop");
            return dashboard;
        }

        public void Back()
        {
            if (OrchestratorServer.Configured() is { } connection) OrchestratorMigration.ToSqlite(db, connection);
        }

        public void Migrate()
        {
            var (connection, saved) = target ?? throw new InvalidOperationException("the target wasn't checked");
            DbMigrateCommand.Move(db, connection, saved, replace: true);
        }

        public void RollBack(StoreSnapshot before)
        {
            if (before.Config is not null)
            {
                // The local SQL Server database was never touched (db back only stops pointing at it): point at it again.
                File.WriteAllText(OrchestratorServer.ConfigFile, before.Config);
                OrchestratorServer.Reload();
                db.SyncMirror();
                return;
            }
            // From the file alone: the migrate cleared the file's copy of what the server keeps, so take it back from there.
            if (OrchestratorServer.Configured() is { } moved) OrchestratorMigration.ToSqlite(db, moved);
            else OrchestratorServer.Configure(null);
        }

        public string Restart(bool dashboard)
        {
            hold?.Dispose();
            hold = null;
            var installer = new Installer();
            var did = new List<string>();
            if (Installer.DaemonRunning()) did.Add("the daemon was already running");
            else if (Installer.OrchestratorDaemonRunning()) did.Add(Installer.OrchestratorDaemonDefers);
            else if (File.Exists(installer.InstalledDaemonExe))
                did.Add(installer.EnsureDaemon(installer.InstalledDaemonExe) ?? "the daemon was already running");
            else throw new InvalidOperationException($"no installed daemon at {installer.InstalledDaemonExe} to start");
            if (dashboard)
            {
                // From the gateway in session 0 there is no desktop to show it on.
                if (Process.GetCurrentProcess().SessionId == 0) did.Add("the dashboard was running: start it again from the desktop");
                else
                {
                    var electron = InstallRun.ElectronExe(installer);
                    Breakaway.Start(Breakaway.CommandLine(electron, []), Path.GetDirectoryName(electron), BreakawayConsole.Inherit);
                    did.Add("started the dashboard");
                }
            }
            return string.Join("; ", did);
        }

        public IReadOnlyList<string> ReadBack()
        {
            var problems = new List<string>();
            foreach (var verb in new[] { "status", "budget" })
                if (RunSelf(verb) is { } why) problems.Add($"orchestrator {verb} {why}");
            if (!File.Exists(OrchestratorServer.ConfigFile)) problems.Add("no database.json");
            else
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(OrchestratorServer.ConfigFile));
                var saved = doc.RootElement.TryGetProperty("SqlServer", out var s) ? s.GetString() ?? "" : "";
                var b = new SqlConnectionStringBuilder(saved);
                var meshServer = new SqlConnectionStringBuilder(mesh.ConnectionString).DataSource;
                if (!string.Equals(b.DataSource, meshServer, StringComparison.OrdinalIgnoreCase)) problems.Add($"database.json names {b.DataSource}, not {meshServer}");
                if (!string.Equals(b.InitialCatalog, Database, StringComparison.OrdinalIgnoreCase)) problems.Add($"database.json names {b.InitialCatalog}, not {Database}");
                if (b.Password.Length > 0) problems.Add("database.json holds a password");
            }
            return problems;
        }

        private static string? RunSelf(string verb)
        {
            if (Environment.ProcessPath is not { } exe) return "couldn't be run (no path to this exe)";
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add(verb);
            psi.Environment["NO_COLOR"] = "1";
            using var p = Process.Start(psi);
            if (p is null) return "didn't start";
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromMinutes(2))) { p.Kill(entireProcessTree: true); return "didn't finish within 2 minutes"; }
            return p.ExitCode == 0 ? null : $"exited {p.ExitCode}";
        }

        private static bool SameStore(string a, string b)
        {
            var (x, y) = (new SqlConnectionStringBuilder(a), new SqlConnectionStringBuilder(b));
            return string.Equals(x.DataSource, y.DataSource, StringComparison.OrdinalIgnoreCase) && string.Equals(x.InitialCatalog, y.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        }
    }
}
