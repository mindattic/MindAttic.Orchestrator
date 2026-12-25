using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

public sealed partial class MachineCare
{
    // What the jobs last read, each written by its own job alone and published together.
    private volatile Taken<RamReading>? ram;
    private volatile Taken<IReadOnlyList<DiskVolumes.Volume>>? volumes;
    private volatile Taken<MemoryState?>? memory;
    private volatile Taken<DiskHold?>? diskHold;
    private volatile Taken<HealthReading>? health;

    private readonly SqlServerMemory sqlServerMemory = new();
    private readonly SqlServerKeeper sqlServerKeeper = new();

    /// <summary>Reads free space on the drives to watch; a test's stands in for the real drives.</summary>
    internal Func<OrchestratorSettings, IReadOnlyList<DriveFree>> ReadDrives { get; init; } =
        s => DiskWatch.Read(DiskWatch.Roots(s.WorktreeRoot));

    /// <summary>The %TEMP% whose biggest folders, and whose claude folder's biggest files, a disk alert names, and which the
    /// cleanups prune.</summary>
    internal string TempDir { get; init; } = Path.GetTempPath();

    /// <summary>Every job, in the order a look starts them.</summary>
    private IReadOnlyList<Job> Jobs()
    {
        List<Job> all =
        [
            new("machine care's settings and lease", _ => ReadSettings()) { WithoutSettings = true },
            // Every daemon's own, lease or not: they guard the machine, and the lease is in the database they keep alive.
            new("SQL Server keeper", _ => KeepSqlServer()) { WithoutSettings = true },
            new("memory guard", s => Judge(ref memoryJudged, () => WatchMemory(s))),
            new("disk floor", s => Judge(ref diskJudged, () => WatchDiskHold(s))),
            new("machine health", WatchHealth, s => s.HealthSampleSeconds),
            new("drives", _ => { if (DiskVolumes.Here() is { Count: > 0 } read) volumes = new(read, DateTime.UtcNow); }),
            new("disk space watch", WatchDisk),
            new("disk self-cleanup", s => CleanDiskIfLow(s, DateTime.UtcNow)),
            new("agent cost", LearnAgentCost, s => s.HealthSampleSeconds),
            // One daemon's for the machine.
            new("SQL Server memory cap", CapSqlServerMemory) { Leased = true },
            new("pagefile check", _ => WatchPagefile(), s => s.PagefileCheckHours * 3600) { Leased = true },
            new("ended sessions' temp folders", PruneSessionTemp, s => s.SessionTempPruneMinutes * 60) { Leased = true, Drained = true },
            new("ledger sweep", SweepLedger, s => s.SessionTempPruneMinutes * 60) { Leased = true },
            new("health probes", s => RunHealthProbes(s, DateTime.UtcNow)) { Leased = true },
        ];
        if (Hub is { } hub)
        {
            all.Add(new("health lines", s => LearnHealthLines(hub, s), s => s.HealthSampleSeconds));
            all.Add(new("links probe", _ => ProbeLinks(hub), s => s.HealthSampleSeconds));
        }
        if (Hosted)
        {
            // A compact health row, for health --week's peaks and lows (M.ORCH-T2826).
            all.Add(new("health rows", _ => HealthRecord.Keep(), s => Math.Clamp(s.HealthSampleSeconds, 5, 86_400)));
            all.Add(new("old builds' unpacked files", _ => PruneExtractions(), _ => double.MaxValue) { WithoutSettings = true });
            all.Add(new("mesh backup watch", WatchMeshBackups, s => s.MeshBackupCheckMinutes * 60) { Leased = true });
        }
        all.Add(new("machine readings", Publish));
        return all;
    }

    /// <summary>Texts the owner: the settings, a key for the repeat rule and the text. Null when nothing was sent; false once
    /// sent means it failed.</summary>
    internal Func<OrchestratorSettings, string, string, Task<bool>?>? TextOwner { get; init; }

    // When each backup problem was last said; forgotten once it is gone, so its return is said at once.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> backupSaid = new(StringComparer.OrdinalIgnoreCase);

    // Backup problems that were said but whose text failed: the next look texts them again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> backupUntexted = new(StringComparer.OrdinalIgnoreCase);

    private void WatchMeshBackups(OrchestratorSettings s)
    {
        if (!Mesh.MeshBackupWatch.HostedHere()) return;
        var now = DateTime.UtcNow;
        ReportMeshBackups(s, Mesh.MeshBackupWatch.Problems(Mesh.MeshBackupWatch.Folder(s), s, now), now);
    }

    /// <summary>Tells the owner, by push and text, of the backup problems not said in the last
    /// <see cref="OrchestratorSettings.MeshBackupAlertRepeatHours"/> (M.ORCH-T5019).</summary>
    internal void ReportMeshBackups(OrchestratorSettings s, IReadOnlyList<Mesh.MeshBackupProblem> found, DateTime nowUtc)
    {
        foreach (var gone in backupSaid.Keys.Where(k => found.All(p => p.Key != k)).ToList())
        {
            backupSaid.TryRemove(gone, out _);
            backupUntexted.TryRemove(gone, out _);
        }
        var due = found.Where(p => !backupSaid.TryGetValue(p.Key, out var said)
            || nowUtc - said >= TimeSpan.FromHours(s.MeshBackupAlertRepeatHours)).ToList();
        if (due.Count > 0)
        {
            foreach (var p in due) backupSaid[p.Key] = nowUtc;
            var said = string.Join(" ", due.Select(p => p.Text));
            say(LogEventLevel.Warning, $"mesh backups: {said}");
            alert("Mesh backup problem", said, false);
        }
        // A text that failed is sent again at the next look, without repeating the push.
        var texted = found.Where(p => due.Contains(p) || backupUntexted.ContainsKey(p.Key)).ToList();
        if (texted.Count == 0) return;
        foreach (var p in texted) backupUntexted.TryRemove(p.Key, out _);
        TextOwner?.Invoke(s, string.Join(",", texted.Select(p => p.Key)), string.Join(" ", texted.Select(p => p.Text)))?.ContinueWith(sent =>
        {
            if (sent is { IsCompletedSuccessfully: true, Result: false })
                foreach (var p in texted) backupUntexted[p.Key] = true;
        }, TaskScheduler.Default);
    }

    private bool memoryJudged, diskJudged;

    /// <summary>Runs <paramref name="look"/> and counts its first good run for <see cref="Judged"/>; one that throws judged nothing.</summary>
    private void Judge(ref bool which, Action look)
    {
        look();
        Interlocked.Exchange(ref which, true);
        if (Volatile.Read(ref memoryJudged) && Volatile.Read(ref diskJudged)) judged.Set();
    }

    /// <summary>Starts localhost's SQL Server again when it is found stopped (<see cref="SqlServerKeeper"/>).</summary>
    private void KeepSqlServer()
    {
        if (sqlServerKeeper.Observe() is { } kept)
            say(kept.StartsWith("couldn't", StringComparison.Ordinal) ? LogEventLevel.Error : LogEventLevel.Warning, kept);
    }

    private MemoryLevel memoryLevel;
    private DateTime reclaimLogged;

    /// <summary>The memory guard's level (M.ORCH-T1494; the guard decides how often the machine is read): a change is
    /// logged, and a fall to a new level alerted. The holding itself is done where work starts (the pace's allowance, the
    /// gates' live check, allocate, new CLIs, main-line tests).</summary>
    private void WatchMemory(OrchestratorSettings s)
    {
        if (MachineCareReadings.Measure() is { } measured) ram = new(measured, DateTime.UtcNow);
        var observed = NodeAdmission.Observe(s, DateTime.UtcNow);
        // Null with the guard on: the machine couldn't be read, so the last judgment is left to go stale.
        if (observed is not null || !s.MemoryGuard) memory = new(observed, DateTime.UtcNow);
        if (MemoryGuard.Shared.LastReclaim is { Note: { } note } r && r.StartedUtc != reclaimLogged)
        {
            reclaimLogged = r.StartedUtc;
            say(LogEventLevel.Information, $"memory guard reclaim at {s.MemoryGuardStartPercent:0.#}% RAM used: {note}");
        }
        if (observed is not { } m || m.Level == memoryLevel) return;
        var worse = m.Level > memoryLevel;
        memoryLevel = m.Level;
        var what = m.Level switch
        {
            MemoryLevel.Tight => "no new subagents, CLIs or test runs start; running work finishes",
            MemoryLevel.Critical => "nothing new starts, and the newest /allocate subagent is stopped each minute",
            MemoryLevel.Emergency => "every agent's tool calls are refused until memory recovers",
            _ => "new work may start again",
        };
        var text = $"memory guard {m.Key}: {m.Why}; {what}";
        say(m.Level >= MemoryLevel.Critical ? LogEventLevel.Error : m.Level == MemoryLevel.Tight ? LogEventLevel.Warning : LogEventLevel.Information, text);
        if (worse) alert(m.Level == MemoryLevel.Tight ? "RAM low: holding new work" : "RAM critical", text, m.Level >= MemoryLevel.Critical);
    }

    private bool diskHeld;
    private string? diskReclaimLogged;

    /// <summary>The disk floor's judgment (M.ORCH-T1679; a drive read is cheap, and under the floor the self-cleanup
    /// runs first): a hold starting or lifting is logged, and a new hold alerted with how much space lifts it. The holding
    /// itself is done where work starts (allocate, new CLIs, main-line tests, branch builds); nothing running is stopped.</summary>
    internal void WatchDiskHold(OrchestratorSettings s, DiskGuard? watched = null)
    {
        var guard = watched ?? DiskGuard.Shared;
        var hold = guard.Observe(s, DateTime.UtcNow);
        // With no drive readable the guard gives its last answer, so the reading is left to go stale.
        if (watched is not null || ReadDrives(s).Count > 0) diskHold = new(hold, DateTime.UtcNow);
        if (guard.LastReclaim is { } note && note != diskReclaimLogged)
        {
            diskReclaimLogged = note;
            say(LogEventLevel.Information, $"disk floor: under {s.DiskHoldGb:0.#} GB free, so the self-cleanup ran first: {note}");
        }
        if ((hold is not null) == diskHeld) return;
        diskHeld = hold is not null;
        if (hold is null)
        {
            say(LogEventLevel.Information, "disk floor: space is back; new work may start again");
            return;
        }
        var text = $"{hold.Why}.";
        say(LogEventLevel.Error, $"disk floor: holding new work. {text}");
        alert("Disk full: holding new work", text, true);
    }

    private HealthLevel healthLevel;
    private HealthLevel alertedHealth;
    private volatile string? healthHold;

    /// <summary>Why the machine isn't ok by its last health sample, for <see cref="Scheduling.Allocate.HealthHold"/>; null while it is.</summary>
    public string? HealthHold => healthHold;

    /// <summary>
    /// Every <see cref="OrchestratorSettings.HealthSampleSeconds"/>, samples handles, commit charge and free RAM. A change of level is
    /// logged and alerted with the worst offenders. Nothing is held for it (see <see cref="MachineHealth"/>); it only names the hold in
    /// <see cref="Scheduling.Allocate.Paused"/>, for the daemon's own starting that nothing in production uses.
    /// </summary>
    private void WatchHealth(OrchestratorSettings s)
    {
        var sample = MachineHealth.Sample();
        // Judged against the last level, so it only comes down once clearly clear of the line, a step at a time.
        var (level, why) = MachineHealth.Judge(sample, healthLevel);
        healthHold = level == HealthLevel.Ok ? null : why;
        // Memory that couldn't be read samples as unlimited: judged as before, but not published as a reading.
        if (sample.FreeRamGb < double.MaxValue) health = new(new(level, healthHold), DateTime.UtcNow);
        if (level == healthLevel) return;
        var offenders = sample.Offenders(why);
        if (level == HealthLevel.Ok)
            say(LogEventLevel.Information, "machine health is back to normal");
        else
        {
            say(level == HealthLevel.Danger ? LogEventLevel.Error : LogEventLevel.Warning,
                // Said, not held: /allocate CLIs hand out tickets through orchestrator next, which a busy machine doesn't
                // stop (heavy load is the point), so the alert mustn't claim allocate is holding (M.ORCH-T357).
                $"machine health {level.ToString().ToLowerInvariant()}: {why} ({offenders})");
            // One alert per episode and per escalation: warn, then danger; not again for every step back down and up.
            if (level > alertedHealth)
                alert(level == HealthLevel.Danger ? "Machine in danger" : "Machine running low",
                    $"{why}. {char.ToUpperInvariant(offenders[0])}{offenders[1..]}.", level == HealthLevel.Danger);
        }
        alertedHealth = level == HealthLevel.Ok ? level : (HealthLevel)Math.Max((int)alertedHealth, (int)level);
        healthLevel = level;
    }

    /// <summary>When <see cref="OrchestratorSettings.SqlServerMaxMemoryMb"/> changes (and once at start), keeps localhost's SQL
    /// Server at it (M.ORCH-T1621), never under the 4096 MB floor; 0 leaves it alone. A failure is logged, never thrown.</summary>
    private void CapSqlServerMemory(OrchestratorSettings s)
    {
        if (sqlServerMemory.Observe(s) is { } said)
            say(said.StartsWith("couldn't", StringComparison.Ordinal) ? LogEventLevel.Warning : LogEventLevel.Information, said);
    }

    /// <summary>Every <see cref="OrchestratorSettings.PagefileCheckHours"/>, alerts while the pagefile is system-managed: out of RAM it
    /// grows until the disk is full and only a hard restart recovers (M.ORCH-T1493). set-pagefile.ps1 at the repo root fixes its size.</summary>
    private void WatchPagefile()
    {
        if (!MachineHealth.PagefileUnbounded()) return;
        const string text = "The pagefile is system-managed, so when RAM runs out it grows until the disk is full. "
            + "Run set-pagefile.ps1 from MindAttic.Orchestrator (fixes it at 16 GB) and restart Windows.";
        say(LogEventLevel.Warning, text);
        alert("Pagefile can fill the disk", text, false);
    }

    private readonly DiskWatch disk = new();

    /// <summary>
    /// Reads free space on every drive the work writes to (<see cref="DiskWatch.Roots"/>; a drive read is cheap). Below
    /// <see cref="OrchestratorSettings.DiskWarnGb"/> it alerts, naming what fills %TEMP%, so a runaway writer is caught while
    /// it's still writing (M.ORCH-T471); %TEMP% is only walked when there's an alert to send.
    /// </summary>
    internal void WatchDisk(OrchestratorSettings s)
    {
        if (s.DiskWarnGb <= 0) return;
        if (disk.Observe(ReadDrives(s), s.DiskWarnGb, Math.Min(s.DiskCriticalGb, s.DiskWarnGb)) is not { } e) return;
        if (e.Alert)
        {
            var text = DiskWatch.Describe(e, s.DiskWarnGb, s.DiskCriticalGb,
                DiskWatch.LargestFolders(TempDir), DiskWatch.LargestFiles(Path.Combine(TempDir, "claude")));
            say(e.Level == HealthLevel.Danger ? LogEventLevel.Error : LogEventLevel.Warning, $"disk space low: {text}");
            alert(e.Level == HealthLevel.Danger ? "Disk almost full" : "Disk space low", text, e.Level == HealthLevel.Danger);
        }
        else if (e.Changed)
            say(LogEventLevel.Information, e.Level == HealthLevel.Ok
                ? $"disk space is back to normal ({e.Drive.Root} has {e.Drive.FreeGb:0.0} GB free)"
                : $"disk space is still low but recovering ({e.Drive.Root} has {e.Drive.FreeGb:0.0} GB free)");
    }

    private DateTime cleanedUtc;

    /// <summary>
    /// Disk self-cleanup (M.ORCH-T1449): under <see cref="OrchestratorSettings.DiskCleanupGb"/> free on %TEMP%'s drive, deletes
    /// agent-made temp oldest first (<see cref="DiskCleanup"/>), at most every <see cref="OrchestratorSettings.DiskCleanupEveryMinutes"/>,
    /// and alerts with what it freed and what big things it left alone. A drive at or over the line costs one free-space read.
    /// </summary>
    private void CleanDiskIfLow(OrchestratorSettings s, DateTime nowUtc)
    {
        if (s.DiskCleanupGb <= 0 || nowUtc - cleanedUtc < OrchestratorSettings.SecondsSpan(s.DiskCleanupEveryMinutes * 60)) return;
        if (DiskCleanup.FreeGb(TempDir) >= s.DiskCleanupGb) return;
        cleanedUtc = nowUtc;
        var r = DiskCleanup.Run(SessionLiveness.Shared(WorkspaceRoot, s.LivenessScanCacheSeconds), dryRun: false, DiskCleanup.LogPath, TempDir, out _, s.TempRetentionHours);
        var text = DiskCleanup.Describe(r);
        say(r.FreedBytes > 0 ? LogEventLevel.Warning : LogEventLevel.Information, $"disk self-cleanup: {text}");
        if (r.FreedBytes > 0 || r.NotOurs.Count > 0) alert("Disk self-cleanup", text, false);
    }

    private string sessionTempHeld = "";

    /// <summary>On start and every <see cref="OrchestratorSettings.SessionTempPruneMinutes"/> after, deletes the %TEMP%\claude folders of sessions
    /// that have ended (M.ORCH-T473): Claude Code leaves each one's scratchpad and background-command logs there for good. Judged
    /// by liveness (M.ORCH-T1467, see <see cref="SessionLiveness"/>), plus the age rule of <see cref="OrchestratorSettings.TempRetentionHours"/>
    /// for sessions not running (M.ORCH-T1466); each deletion goes in the disk-cleanup log.</summary>
    private void PruneSessionTemp(OrchestratorSettings s)
    {
        if (WorkspaceRoot is not { } root) return;
        var dir = Path.Combine(TempDir, "claude");
        // With the age rule (TempRetentionHours, M.ORCH-T1466): sessions not running and past it go too, whatever the free space.
        var r = SessionTempPruner.Prune(dir, SessionLiveness.Shared(root, s.LivenessScanCacheSeconds), dryRun: false, DiskCleanup.LogPath, s.TempRetentionHours);
        if (r.Deleted > 0 || r.Scratch.Count > 0)
            say(LogEventLevel.Information, $"deleted {r.Deleted} ended or aged sessions' folders and {r.Scratch.Count} aged scratch entries under {dir} ({r.Bytes / 1048576.0:0.#} MB)");
        // An ended session's folder kept because something still uses it: said when that set changes, not every look.
        var held = string.Join("; ", r.Folders.Where(f => !f.Delete && f.Why.StartsWith("kept: ended", StringComparison.Ordinal))
            .Select(f => $"{f.Path} ({DiskWatch.Size(f.Bytes)}): {f.Why}"));
        if (held != sessionTempHeld && held.Length > 0) say(LogEventLevel.Information, $"ended sessions' temp folders kept, still in use: {held}");
        sessionTempHeld = held;
    }

    private string ledgerSweepSaid = "";

    // What a dry run already wrote to the disk-cleanup log, so the same plan isn't written at every look.
    private readonly HashSet<string> ledgerSweepLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The ledger sweep (M.ORCH-T1677, <see cref="LedgerSweeper"/>): on start and at the session-temp prune's cadence
    /// (<see cref="OrchestratorSettings.SessionTempPruneMinutes"/>), reclaims ledger entries whose owner is dead or finished,
    /// crash leftovers in %TEMP% and stale bin/obj in the daemon's worktrees. With
    /// <see cref="OrchestratorSettings.LedgerSweepDryRun"/> (the default) it deletes nothing and writes what it would to the
    /// disk-cleanup log. A sweep that deleted something is said, and a dry run's plan when it changes.
    /// </summary>
    private void SweepLedger(OrchestratorSettings s)
    {
        if (WorkspaceRoot is not { } root) return;
        if (ledgerSweepLogged.Count > 4096) ledgerSweepLogged.Clear();
        var options = LedgerSweepOptions.From(s, TempDir) with { LogPath = DiskCleanup.LogPath, Logged = ledgerSweepLogged };
        var owners = LedgerOwners.Live(store, root, SessionLiveness.Shared(root, s.LivenessScanCacheSeconds));
        var r = LedgerSweeper.Sweep(new ResourceLedger(store.Db), owners, options);
        foreach (var e in r.Errors.Take(5)) say(LogEventLevel.Warning, $"ledger sweep: {e}");
        var going = r.Going;
        if (going.Count == 0) { ledgerSweepSaid = ""; return; }
        var text = LedgerSweeper.Describe(r);
        if (r.DryRun)
        {
            var plan = string.Join("|", going.Select(i => i.Path).Order(StringComparer.OrdinalIgnoreCase));
            if (plan == ledgerSweepSaid) return;
            ledgerSweepSaid = plan;
            text += " Nothing was deleted: orchestrator disk-cleanup --ledger lists it, --ledger-run deletes it, settings --ledger-sweep-dry-run false lets the daemon.";
        }
        say(LogEventLevel.Information, text);
    }

    private static int extractionsPruned;

    /// <summary>Once in this process's life, deletes old builds' unpacked single-file folders of this exe, the dashboard exe and its
    /// old-named copy (M.ORCH-T999), which unpacks under its own name each time it forwards a launch.</summary>
    private void PruneExtractions()
    {
        if (Interlocked.Exchange(ref extractionsPruned, 1) == 1) return;
        var (folders, bytes) = (0, 0L);
        var apps = new[] { Environment.ProcessPath, Setup.Installer.ExeName, Setup.Installer.LegacyExeName }
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => Path.GetFileNameWithoutExtension(n!))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            var (f, b) = Setup.ExtractionPruner.Prune(Setup.ExtractionPruner.BaseDir(), app);
            folders += f;
            bytes += b;
        }
        if (folders > 0)
            say(LogEventLevel.Information, $"deleted {folders} old builds' unpacked files ({bytes / 1048576.0:N0} MB) from {Setup.ExtractionPruner.BaseDir()}");
    }

    /// <summary>
    /// Every health sample period, runs the daemon's own links probe (<see cref="Health.LinkProbe.ForHub"/>) for Flow
    /// (M.ORCH-T4308): its round trip to its status stream lands on its bus edge and one timed read of the ticket database of
    /// <see cref="WorkspaceRoot"/> on its <c>sql</c> edge, in <see cref="Flow.FlowRegistry.Process"/>. Its report isn't
    /// published, as <c>orchestrator probe links</c> reports the links.
    /// </summary>
    private void ProbeLinks(Status.AppBusHub hub) =>
        Health.LinkProbe.ForHub(hub, flow: Flow.FlowRegistry.Process, workspaceRoot: () => WorkspaceRoot).RunAsync(stop.Token).GetAwaiter().GetResult();

    private bool agentCostLoaded;

    /// <summary>
    /// Every health sample period, learns what one running agent costs this machine (M.ORCH-T3159,
    /// <see cref="AgentCostLearning"/>): the Claude processes' working set, private bytes and handles divided by the
    /// agents running (each CLI plus the <see cref="Subagents"/>), smoothed, kept in the store under this
    /// machine's name and handed to <see cref="NodeAdmission"/>, which holds it to the min/max settings. The first pass
    /// loads what an earlier run learned, so a restart doesn't start over from the configured costs. A daemon without
    /// the lease learns nothing and goes by what the holder keeps.
    /// </summary>
    private void LearnAgentCost(OrchestratorSettings s)
    {
        if (!store.TryLoad<LearnedAgentCosts>(AgentCostLearning.StoreName, out var book)) return;
        var machine = Environment.MachineName;
        var had = book.Of(machine);
        if (!agentCostLoaded || !owned) AgentCostLearning.Current = had;
        agentCostLoaded = true;
        if (!s.AgentCostLearn || !owned) return;
        if (AgentCostLearning.ReadMachine(Subagents(), DateTime.UtcNow) is not { } sample) return;
        var learned = AgentCostLearning.Learn(had, sample, s.AgentCostLearnWeight);
        book.Machines[machine] = learned;
        store.Save(AgentCostLearning.StoreName, book);
        AgentCostLearning.Current = learned;
        // Said only when what admission counts with moves by a tenth or more, so a steady machine stays quiet.
        var before = AgentCostLearning.Effective(s, had);
        var after = AgentCostLearning.Effective(s, learned);
        static bool Moved(double a, double b) => Math.Abs(a - b) >= Math.Max(Math.Abs(a), Math.Abs(b)) * 0.1;
        if (had is null || Moved(before.RamGb, after.RamGb) || Moved(before.CommitGb, after.CommitGb) || Moved(before.Handles, after.Handles))
            say(LogEventLevel.Information, $"agent cost: {AgentCostLearning.Describe(s, learned)} ({sample.Agents} agents running)");
    }

    /// <summary>
    /// Every health sample period, relearns the health lines from the probes' history the hub keeps (M.ORCH-T2057,
    /// <see cref="Health.HealthLearning"/>): each line held between its configured value and its bound, kept in the store for
    /// the probes to grade on, and each move logged with its reason.
    /// </summary>
    private void LearnHealthLines(Status.AppBusHub hub, OrchestratorSettings s)
    {
        if (!store.TryLoad<Health.LearnedHealthLines>(Health.HealthLearning.StoreName, out var book)) return;
        var moves = Health.HealthLearning.Pass(book, s, c => hub.HealthReadings(Health.HealthResult.Describe(c).CheckId), DateTimeOffset.UtcNow);
        if (moves.Count == 0) return;
        store.Save(Health.HealthLearning.StoreName, book);
        foreach (var m in moves)
            say(LogEventLevel.Information, $"health line {m.Check}: {m.FromDegraded:0.##}/{m.FromUnhealthy:0.##} -> {m.ToDegraded:0.##}/{m.ToUnhealthy:0.##} ({m.Reason})");
    }
}
