using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>
/// The daemon's database and git chores (M.ORCH-T4997), on one thread and the git-chores lease, so none of them is a step of the
/// pacing tick: the Vault settings overlay, the SQL Server mirror, the role catalog, the peers' repo pushes, the Tickets.db and
/// orchestrator.db commits, the daily SQL Server check and the GitHub intake. The one writer of each store is named in
/// docs/SERVICES.md, section 3a.
/// <para>A pass runs every <paramref name="interval"/> (the daemon's own refresh interval), one chore after another, so no two of them (nor two
/// passes) ever overlap; each keeps its own interval. A chore that throws is said and the next one still runs. The settings and
/// workspace are the daemon's last tick's (<see cref="Offer"/>).</para>
/// </summary>
public sealed partial class DataSync(JsonStore store, Action<LogEventLevel, string, Exception?> say, TimeSpan interval) : IDisposable
{
    /// <summary>The lease of the git chores: only the daemon holding it audits, syncs the databases, mirrors and files GitHub intake.
    /// Two in the same checkout collide on index.lock (M.ORCH-T722).</summary>
    public const string GitChoresLeaseName = "git-chores.lock";

    /// <summary>What a pass works from: the settings and workspace of the daemon's last tick, and since when the mesh is down.</summary>
    public sealed record Input(OrchestratorSettings Settings, string Root, DateTime? MeshDownSinceUtc);

    private readonly Serilog.ILogger log = OrchestratorLog.For("DataSync");
    private readonly DispatchLease lease = new(store.Directory, GitChoresLeaseName, store.Db);
    private readonly object leaseGate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly AutoResetEvent offered = new(false);
    private readonly Dictionary<string, string> failures = new(StringComparer.Ordinal);
    private volatile Input? input;
    private Thread? thread;
    private bool released, abandoned;

    /// <summary>Runs <c>tickets</c>, <c>git</c> and <c>gh</c>; a test's stands in for the real one.</summary>
    internal IProcessRunner Runner { get; init; } = ProcessRunner.Default;

    /// <summary>A test's <see cref="SyncTimeout"/>; null reads the setting.</summary>
    internal TimeSpan? SyncTimeoutOverride { get; init; }

    /// <summary>Called when a Vault change landed in the settings row, so the daemon's next tick comes at once.</summary>
    internal Action? SettingsApplied { get; init; }

    /// <summary>Tells the owner the host stack changed: the alert's key, its text, and who is texted.</summary>
    internal Action<string, string, string?>? HostStackChanged { get; init; }

    /// <summary>Whether a <c>tickets db reconcile</c> runs on this machine now; a test's stands in for the process scan.</summary>
    internal Func<bool> ReconcileRunning { get; init; } = FindReconcile;

    /// <summary>How long one <c>tickets</c>, <c>git</c> or <c>gh</c> run may take before it's killed: the live <see cref="OrchestratorSettings.SyncTimeoutSeconds"/>.</summary>
    private TimeSpan SyncTimeout => SyncTimeoutOverride ?? OrchestratorSettings.SecondsSpan(Tunables.SyncTimeoutSeconds, 1);

    private OrchestratorSettings Tunables => input?.Settings ?? Defaults;

    private static readonly OrchestratorSettings Defaults = new();

    private void Say(LogEventLevel level, string line, Exception? ex = null) => say(level, line, ex);

    /// <summary>Whether this daemon holds the git-chores lease, taking it if it's free. From any thread.</summary>
    public bool Owns()
    {
        lock (leaseGate) return !released && lease.TryAcquire();
    }

    /// <summary>Hands over the tick's settings; the first one starts the first pass.</summary>
    public void Offer(Input latest)
    {
        var first = input is null;
        input = latest;
        if (first) offered.Set();
    }

    /// <summary>Starts the service's thread.</summary>
    public void Start()
    {
        if (thread is not null) return;
        var t = new Thread(Loop) { IsBackground = true, Name = "DataSync", Priority = ThreadPriority.BelowNormal };
        t.Start();
        thread = t;
    }

    private void Loop()
    {
        while (true)
        {
            WaitHandle.WaitAny([stop.Token.WaitHandle, offered], interval);
            if (stop.IsCancellationRequested) return;
            if (input is not { } now) continue; // the daemon's first tick hasn't read the settings yet
            try { Pass(now); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Say(LogEventLevel.Warning, $"data sync: a pass failed (trying again): {ex.Message}", ex); }
        }
    }

    /// <summary>One pass over the chores, in order; the lease is asked again before each, and stopping ends it between two.</summary>
    private void Pass(Input now)
    {
        // Not the lease holder's alone: the settings of this process come from the row too.
        SyncVaultSettings();
        (string Name, Action Work)[] chores =
        [
            ("SQL Server mirror", () => MirrorIfDue(DateTime.UtcNow)),
            ("roles", () => SyncRolesIfChanged(now.Root, DateTime.UtcNow)),
            ("peers' repo pushes", () => KeepRepoPushes(now.Settings, now.MeshDownSinceUtc)),
            ("tickets db sync", () => SyncTicketsDbIfDue(MindAttic.Tickets.Data.TicketsDb.DefaultPath(now.Root), DateTime.UtcNow, now.Root)),
            // The database everything writes (M.ORCH-T535), committed in the checkout that holds it.
            ("orchestrator db sync", () => SyncLiveOrchestratorDb(final: false)),
            ("sql check", () => RunSqlFreshnessIfDue(now.Settings)),
            ("GitHub intake", () => RunGitHubIntakeIfDue(now.Settings, now.Root)),
        ];
        foreach (var (name, work) in chores)
        {
            if (stop.IsCancellationRequested || !Owns()) return;
            RunChore(name, work);
        }
    }

    /// <summary>Runs one chore: what it throws is said, once until it changes or the chore works again, and a long run is said with
    /// its length. Whether it ended without throwing.</summary>
    internal bool RunChore(string name, Action work)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            work();
            failures.Remove(name);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (failures.GetValueOrDefault(name) != ex.Message)
                Say(LogEventLevel.Warning, $"{name} failed (trying again when it's next due): {ex.GetType().Name}: {ex.Message}", ex);
            failures[name] = ex.Message;
            return false;
        }
        finally
        {
            if (clock.Elapsed >= Daemon.TickTimer.SlowTick)
                Say(LogEventLevel.Information, $"data sync: {name} took {clock.Elapsed.TotalSeconds:0}s, off the pacing tick");
        }
    }

    /// <summary>Ends the thread, waiting at most <see cref="SyncTimeout"/> for the chore it's in. <paramref name="final"/> then commits
    /// orchestrator.db once more, whatever its interval (M.ORCH-T2200); a chore still running leaves that to the next start.</summary>
    public void Stop(bool final = false)
    {
        stop.Cancel();
        if (abandoned) return; // said, and waited for, once
        if (thread is { } running && !running.Join(SyncTimeout))
        {
            abandoned = true;
            Say(LogEventLevel.Warning, $"data sync: a chore still ran {SyncTimeout.TotalSeconds:0}s after the daemon was told to stop; left it");
            return;
        }
        if (final && Owns()) RunChore("orchestrator db sync at shutdown", () => SyncLiveOrchestratorDb(final: true));
    }

    public void Dispose()
    {
        Stop();
        lock (leaseGate)
        {
            released = true;
            lease.Dispose();
        }
    }

    /// <summary>Brings the settings row and the MindAttic Vault file into agreement (<see cref="JsonStore.SyncVaultSettings"/>);
    /// a failure is said and tried again next pass, never thrown.</summary>
    internal bool SyncVaultSettings()
    {
        try
        {
            if (!store.SyncVaultSettings()) return false;
            Say(LogEventLevel.Information, "settings: a MindAttic Vault change is now in the settings row and on every dashboard");
            SettingsApplied?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Say(LogEventLevel.Warning, $"settings: couldn't sync the MindAttic Vault settings (retrying next pass): {ex.Message}");
            return false;
        }
    }

    private DateTime mirroredUtc;

    /// <summary>With SQL Server the store of record (M.ORCH-T658), copies the settings, assignments and saved state into
    /// data/orchestrator.db once a minute, where the hooks read them: every write copies what it changed, and this makes good
    /// a copy that couldn't be made then (the file held past its timeout).</summary>
    private void MirrorIfDue(DateTime nowUtc)
    {
        if (nowUtc - mirroredUtc < OrchestratorSettings.SecondsSpan(Tunables.MirrorSeconds)) return;
        mirroredUtc = nowUtc;
        try { new Settings.OrchestratorDb(Settings.OrchestratorDb.LivePath).SyncMirror(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"mirroring SQL Server into orchestrator.db: {ex.Message}");
        }
    }

    private DateTime syncedDbWriteUtc;
    private DateTime syncTriedUtc;
    private bool reconcileSaid;

    /// <summary>Every <see cref="OrchestratorSettings.TicketsDbSyncMinutes"/>, when the ticket database has changed, commits it (and its
    /// readable dump) in the MindAttic.Tickets repo and pushes: the sync for the database at <paramref name="path"/>. One that runs past <see cref="SyncTimeout"/> is killed and
    /// logged, and the database isn't counted as synced, so the next try runs it again. The sync is told
    /// <paramref name="root"/>, the workspace the database was checked in: the tickets CLI's own default is D:\Projects\MindAttic (M.ORCH-T402).</summary>
    internal void SyncTicketsDbIfDue(string path, DateTime nowUtc, string? root = null)
    {
        if (!File.Exists(path) || nowUtc - syncTriedUtc < OrchestratorSettings.SecondsSpan(Tunables.TicketsDbSyncMinutes * 60)) return;
        var written = File.GetLastWriteTimeUtc(path);
        if (written == syncedDbWriteUtc) return;
        // The nightly `tickets db reconcile` (Scheduler's) copies the whole database: the two at once slowed every ticket command past a
        // minute (MAT-T682). It isn't counted as a try, so the sync runs at the first pass after the reconcile ends.
        if (ReconcileRunning())
        {
            if (!reconcileSaid) Say(LogEventLevel.Information, "tickets db sync: waiting for the running 'tickets db reconcile' to end");
            reconcileSaid = true;
            return;
        }
        reconcileSaid = false;
        syncTriedUtc = nowUtc;
        string[] args = root is { Length: > 0 } ? ["db", "sync", "--root", root] : ["db", "sync"];
        try
        {
            var r = Runner.Run(Daemon.TicketsCli, args, SyncTimeout);
            if (r.TimedOut) { Say(LogEventLevel.Warning, $"tickets db sync took over {SyncTimeout.TotalSeconds:0}s; stopped it (retrying in {Tunables.TicketsDbSyncMinutes:0.#} minutes)"); return; }
            if (r.ExitCode == 0) syncedDbWriteUtc = written;
            Say(r.ExitCode == 0 ? LogEventLevel.Information : LogEventLevel.Warning, $"tickets db sync: {(r.Output + r.Error).Trim()}");
        }
        catch (System.ComponentModel.Win32Exception ex) { Say(LogEventLevel.Warning, $"couldn't run 'tickets db sync': {ex.Message}"); }
    }

    /// <summary>Whether a <c>tickets db reconcile</c> process runs here. One whose command line can't be read isn't taken for one.</summary>
    private static bool FindReconcile()
    {
        var found = false;
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(Daemon.TicketsCli))
            using (process)
                found = found || Sessions.ProcessReaper.CommandLineOf(process.Id)?.Contains("db reconcile", StringComparison.OrdinalIgnoreCase) == true;
        return found;
    }

    private string? orchestratorDbSynced;
    private bool orchestratorDbPushWarned;
    private DateTime orchestratorDbTriedUtc;

    private void SyncLiveOrchestratorDb(bool final)
    {
        var live = Settings.OrchestratorDb.LivePath;
        if (Settings.OrchestratorDb.RepoOf(live) is { } repo) SyncOrchestratorDbIfDue(repo, live, DateTime.UtcNow, final);
    }

    /// <summary>The commit subject of <see cref="SyncOrchestratorDbIfDue"/>: the ticket that put the database in the repo.</summary>
    internal const string OrchestratorDbSyncSubject = "Sync data/orchestrator.db: the orchestrator's settings, state and history (M.ORCH-T524)";

    /// <summary>
    /// Every 10 minutes, when <c>data/orchestrator.sql</c> (rewritten with each change to the database) differs from the commit's,
    /// commits <c>data/orchestrator.db</c> and the dump from the main checkout at <paramref name="repo"/> onto origin/main and pushes, as
    /// <c>tickets db sync</c> does for Tickets.db (M.ORCH-T490). Only those two paths go in the commit, built by
    /// <see cref="GitPlumbingCommit"/> without touching the checkout's HEAD, index or working tree (M.ORCH-T2856). A database <see cref="Settings.OrchestratorDb.EnvVar"/> (<paramref name="dbPath"/>)
    /// moves elsewhere isn't committed. <paramref name="final"/> (the daemon stopping) doesn't wait out the interval.
    /// </summary>
    internal void SyncOrchestratorDbIfDue(string repo, string dbPath, DateTime nowUtc, bool final = false)
    {
        var db = Path.Combine(repo, Settings.OrchestratorDb.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var sql = Path.Combine(repo, Settings.OrchestratorDb.DumpRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!final && nowUtc - orchestratorDbTriedUtc < OrchestratorSettings.SecondsSpan(Tunables.OrchestratorDbSyncMinutes * 60) || !File.Exists(db) || !File.Exists(sql)) return;
        if (!string.Equals(Path.GetFullPath(dbPath), Path.GetFullPath(db), StringComparison.OrdinalIgnoreCase)) return;
        // M.ORCH-T2586: in a mesh only the shared tables are committed, the dump read afresh from the shared database; never the .db.
        bool shared;
        try { shared = new Settings.OrchestratorDb(dbPath).WriteSharedDump(); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException)
        {
            orchestratorDbTriedUtc = nowUtc;
            Say(LogEventLevel.Warning, $"orchestrator db sync: couldn't read the shared tables: {ex.Message}");
            return;
        }
        if (shared) orchestratorDbTriedUtc = nowUtc;
        string dump;
        try { dump = File.ReadAllText(sql); }
        catch (IOException) { return; }
        if (dump == orchestratorDbSynced) return;
        orchestratorDbTriedUtc = nowUtc;
        string[] files = shared ? [Settings.OrchestratorDb.DumpRelativePath] : [Settings.OrchestratorDb.RelativePath, Settings.OrchestratorDb.DumpRelativePath];
        // M.ORCH-T2569: in a mesh one machine at a time commits the file, holding the dump_commit lease; without it, nothing is staged.
        var mesh = Mesh.MeshLeases.For(Tunables);
        var dumpKey = Mesh.MeshLeases.DumpCommitKey(Path.GetFileName(Path.TrimEndingDirectorySeparator(repo)));
        long? lease = null;
        string? refused = null;
        if (mesh is not null && (lease = Mesh.MeshLeases.TakeDumpCommit(mesh, dumpKey, out refused)) is null)
        {
            Say(LogEventLevel.Information, $"orchestrator db sync skipped: {refused}");
            return;
        }
        try
        {
            // M.ORCH-T2856: the commit is built on origin/main in a private index and pushed by hash, never merged, reset or
            // checked out here: agents keep uncommitted edits in this checkout, and the old merge --abort (reset --merge)
            // wiped them. The local main just falls behind until an agent's own merge takes the sync commit in.
            // The blobs are written under the database's write lock, so they never take a write's half-applied pages (M.ORCH-T536).
            (string Path, string Blob)[]? entries;
            string error;
            try { (entries, error) = new Settings.OrchestratorDb(dbPath).HoldingWrites(() => (GitPlumbingCommit.HashFiles(Runner, repo, files, SyncTimeout, out var e), e)); }
            catch (System.Data.Common.DbException ex) { Say(LogEventLevel.Warning, $"orchestrator db sync: couldn't lock the database: {ex.Message}"); return; }
            if (entries is null) { Say(LogEventLevel.Warning, $"orchestrator db sync: {error}"); return; }
            // Only a push that lands counts the dump as synced (M.ORCH-T538): a failed one is tried again on the next try.
            var outcome = GitPlumbingCommit.CommitBlobsTo(Runner, repo, "main", entries, OrchestratorDbSyncSubject, SyncTimeout, out var message);
            if (outcome == GitPlumbingOutcome.Failed)
            {
                if (!orchestratorDbPushWarned)
                    Say(LogEventLevel.Warning, $"orchestrator db sync: data/orchestrator.db isn't pushed (retrying every {Tunables.OrchestratorDbSyncMinutes} minutes, not warning again): {message}");
                orchestratorDbPushWarned = true;
                return;
            }
            orchestratorDbPushWarned = false;
            orchestratorDbSynced = dump;
            // M.ORCH-T3109: the checkout's copy now equals origin/main's new sync commit; say so in its index, or an agent's
            // 'git merge origin/main' aborts on the dirty file. Not mid-merge, and only files still byte-identical to the blobs.
            if (!GitOperationInProgress(repo)) GitPlumbingCommit.MarkMatchingFilesStaged(Runner, repo, entries, SyncTimeout);
            if (outcome == GitPlumbingOutcome.Pushed) Say(LogEventLevel.Information, "orchestrator db sync: committed and pushed data/orchestrator.db");
        }
        catch (System.ComponentModel.Win32Exception ex) { Say(LogEventLevel.Warning, $"couldn't run git for the orchestrator db sync: {ex.Message}"); }
        finally { if (mesh is not null && lease is { } held) Mesh.MeshLeases.ReleaseDumpCommit(mesh, dumpKey, held); }
    }

    private Task? sqlFreshnessRun;

    /// <summary>
    /// Once a day at <see cref="OrchestratorSettings.SqlFreshnessCheckAt"/>, while <see cref="OrchestratorSettings.SqlFreshnessCheck"/>
    /// is on (M.ORCH-T1488): <see cref="Setup.SqlServerFreshness"/> on the main checkout's setup-host.ps1, on its own task (winget
    /// can take minutes, which the other chores don't wait for). What changed goes to the owner through <see cref="HostStackChanged"/>.
    /// </summary>
    private void RunSqlFreshnessIfDue(OrchestratorSettings s)
    {
        if (!s.SqlFreshnessCheck || sqlFreshnessRun is { IsCompleted: false }) return;
        if (Settings.OrchestratorDb.RepoOf(Settings.OrchestratorDb.LivePath) is not { } repo) return;
        var check = new Setup.SqlServerFreshness(Runner, store);
        if (!check.Due(s.SqlFreshnessCheckAt, DateTime.Now)) return;
        sqlFreshnessRun = Task.Run(() =>
        {
            try
            {
                foreach (var (warn, text) in check.Run(repo, DateTime.Now, (key, message) => HostStackChanged?.Invoke(key, message, s.PsstAlertTo)))
                    Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, text);
            }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"sql check: {ex.Message}", ex); }
        });
    }

    private DateTime intakeUtc;

    /// <summary>Every <see cref="OrchestratorSettings.GitHubIntakeMinutes"/> while <see cref="OrchestratorSettings.GitHubIntake"/> is on:
    /// the engine's intake (M.TIX-T134), whose one scheduled runner this is (M.ORCH-T762).</summary>
    private void RunGitHubIntakeIfDue(OrchestratorSettings s, string root)
    {
        if (!s.GitHubIntake || DateTime.UtcNow - intakeUtc < OrchestratorSettings.SecondsSpan(s.GitHubIntakeMinutes * 60)) return;
        intakeUtc = DateTime.UtcNow;
        foreach (var (repo, ticket) in Tickets.GitHubIntake.Run(root, gh: args => Tickets.GitHubIntake.Gh(Runner, SyncTimeout, args)))
            Say(LogEventLevel.Information, $"filed {ticket.Id} in {repo} from GitHub: {ticket.Summary}");
    }

    private string? rolesFingerprint;

    /// <summary>
    /// Syncs the <c>roles</c> table from the role files under <paramref name="workspaceRoot"/> (<see cref="RoleCatalog.Sync"/>) the
    /// first pass and whenever their <see cref="RoleCatalog.Fingerprint"/> changes (a file added, edited or removed, or another
    /// workspace); cheap otherwise: a listing of a dozen files. A sync that throws is retried next pass.
    /// </summary>
    internal void SyncRolesIfChanged(string workspaceRoot, DateTime nowUtc)
    {
        var fingerprint = RoleCatalog.Fingerprint(workspaceRoot);
        if (fingerprint is null || fingerprint == rolesFingerprint) return;
        var result = RoleCatalog.Sync(store.Db, workspaceRoot, nowUtc);
        rolesFingerprint = fingerprint;
        if (result is null) return;
        if (result.Any || result.Skipped.Count > 0)
            Say(result.Skipped.Count > 0 ? LogEventLevel.Warning : LogEventLevel.Information, $"roles: {result}");
    }

    /// <summary>True while the checkout is mid-merge, rebase, cherry-pick or revert, which a daemon merge or abort must not touch.</summary>
    internal static bool GitOperationInProgress(string repo)
    {
        var gitDir = Path.Combine(repo, ".git");
        if (File.Exists(gitDir)) // a linked worktree: ".git" is a "gitdir: <path>" file
        {
            var line = File.ReadLines(gitDir).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null) return false;
            gitDir = Path.GetFullPath(line["gitdir:".Length..].Trim(), repo);
        }
        if (!Directory.Exists(gitDir)) return false;
        return new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(f => File.Exists(Path.Combine(gitDir, f)))
            || new[] { "rebase-merge", "rebase-apply" }.Any(d => Directory.Exists(Path.Combine(gitDir, d)));
    }
}
