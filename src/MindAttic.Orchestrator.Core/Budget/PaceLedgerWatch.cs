using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets.Log;
using Serilog.Events;

namespace MindAttic.Orchestrator.Budget;

/// <summary>
/// The daemon's side of the pace ledger (M.ORCH-T166). Once a minute it closes every 5-hour window that has ended into
/// orchestrator.db's <c>pace_ledger</c> (M.ORCH-T494); a new 5-hour limit hit is raised the moment it's read (Error in the log, an urgent alert and
/// a fix ticket in this repo with what the pace gate did around it), and a window that closes over or blind is too.
/// Windows backfilled from before the ledger existed are only recorded: their tickets would be history, not news.
/// </summary>
public sealed class PaceLedgerWatch(JsonStore store, string workspaceRoot, Action<LogEventLevel, string> say, Action<string, string, bool> alert)
{
    /// <summary>The repo the fix tickets for limit hits and over or blind windows are filed in.</summary>
    public const string Repo = "MindAttic.Orchestrator";

    /// <summary>The lease one daemon holds to keep the ledger: each daemon loads the raised walls once, so a second one beside
    /// the logon daemon would raise every hit again (a second urgent alert). (A window can't be recorded twice: the table keys it.)</summary>
    public const string LeaseName = "pace-ledger.lock";

    /// <summary>A window that closes later than this after its reset was closed by a backfill, not live.</summary>
    internal static readonly TimeSpan Live = TimeSpan.FromHours(6);

    /// <summary>How long the pace gate's raw events are kept once counted (the ledger keeps the counts for good).</summary>
    public static readonly TimeSpan KeepEvents = TimeSpan.FromDays(8);

    private OrchestratorDb? db;

    /// <summary>Where the ledger and the meter readings it's graded from are kept: the workspace's orchestrator.db.</summary>
    public OrchestratorDb Db
    {
        get => db ??= new OrchestratorDb(OrchestratorDb.LivePath);
        init => db = value;
    }
    /// <summary>The pace gate's old event log, read into the database's <c>gate_events</c> each tick (M.ORCH-T526): a hook that
    /// can't write the database right now still appends its event there.</summary>
    public static string DefaultEventsPath { get; } = Path.Combine(Setup.AgentGate.ClaudeDir, "session-context", Setup.AgentGate.GateLogName);
    /// <summary>The pace gate's event log read each tick; <see cref="DefaultEventsPath"/> unless a test gives another.</summary>
    public string EventsPath { get; init; } = DefaultEventsPath;

    private List<GateEvent> Events(DateTime sinceUtc)
    {
        try { return Db.LoadGateEvents(sinceUtc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { return []; }
    }

    /// <summary>Where its tickets are filed: the daemon moves it when the dashboard's first run picks another workspace (M.ORCH-T359).</summary>
    public string WorkspaceRoot { get; set; } = workspaceRoot;

    /// <summary>The sign-in record, so a window is graded from one account's samples (M.ORCH-T343); null (tests) grades them all.</summary>
    public ClaudeAccount? Account { get; init; }

    /// <summary>Files tickets; tests swap it. Returns the new id, or null when none was filed.</summary>
    internal Func<string, string?> FileTicket { get; set; } = null!;

    private DateTime checkedUtc;
    /// <summary>The walls (5-hour limits, by when each resets) already raised. Keyed by the wall, not the hit's time: the
    /// stored hit time moves to an earlier or better-covered sighting of the same wall, and that's not a second hit.</summary>
    private HashSet<DateTime>? alarmed;

    /// <summary>Where the raised walls are remembered across restarts (M.ORCH-T172's fix replaced <c>pace-alarms</c>, which held hit times).</summary>
    internal const string AlarmsName = "pace-alarm-walls";

    /// <summary>At most once a minute: imports the gate's events, closes every ended 5-hour window into the ledger and raises each new hit or over or blind window.</summary>
    // The settings the pass in progress grades by (M.ORCH-T3233), read once per tick.
    private OrchestratorSettings? tuning;

    public void Tick(DateTime nowUtc)
    {
        if (nowUtc - checkedUtc < TimeSpan.FromMinutes(1)) return;
        // A held database or limits file reads as empty: a window graded from that is written for good (over with no hit, or
        // blind), so the check waits for the next tick instead.
        try { Db.ImportGateLog(EventsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { return; }
        if (!Db.TryLoadUsageSamples(out var samples) || !store.TryLoadLimits(out var hits)) return;
        var first = checkedUtc == default;
        checkedUtc = nowUtc;
        FileTicket ??= File;
        tuning = store.LoadSettings();

        if (first && samples.Count > 0)
        {
            var last = samples.Max(s => s.AtUtc);
            // A daemon that was down left the pace blind; say for how long, so the gap is on the record, not a hole.
            say(nowUtc - last > PaceLedger.MinGap ? LogEventLevel.Warning : LogEventLevel.Information,
                $"pace ledger: the last report from Claude's meter was {Formatting.Ago(last, nowUtc)}");
        }

        RaiseNewHits(hits, nowUtc);

        List<LedgerWindow> recorded;
        try { recorded = Db.LoadLedger(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { return; }
        List<GateEvent> events;
        try { events = Db.LoadGateEvents(nowUtc - KeepEvents); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { return; }
        // A per-CLI login's windows are its own (M.ORCH-T559): one of them ending near a global window isn't that window. But when
        // the per-CLI login is the account signed in globally, its rows include the global windows' own, which stay (M.ORCH-T725).
        var own = AccountDirs?.All().Select(d => d.Account).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        var accountAt = Account is null ? null : PaceLedger.AccountAt(Account, nowUtc);
        var due = PaceLedger.Due([.. recorded.Where(r => r.Account is null || !own.Contains(r.Account) || (accountAt?.Invoke(r.EndUtc.AddMinutes(-1)) is not { } signed || signed == r.Account))],
            samples, hits, events, nowUtc, accountAt, tuning);
        // The per-CLI pass sees this pass's own rows too: it graded the same stretch from its own samples and mustn't add a second
        // window a couple of hours off the one just taken (M.ORCH-T2008). An unknown global account can't prove a row is another's.
        TickAccounts([.. recorded, .. due], events, nowUtc, accountAt);
        if (due.Count == 0) return;
        try { Db.AppendLedger(due); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { return; }
        foreach (var w in due) Report(w, nowUtc);
        try { Db.TrimGateEvents(nowUtc - KeepEvents); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
    }

    /// <summary>The per-CLI Claude logins whose windows are graded on their own (M.ORCH-T559); null (tests) grades none.</summary>
    public Sessions.AccountDirs? AccountDirs { get; init; }

    /// <summary>
    /// Closes each per-CLI login's ended windows into the ledger under its own account (M.ORCH-T559), graded from its own week
    /// of Claude's readings (<see cref="Sessions.AccountDir.SamplesPath"/>), its own limit hits (<see cref="Sessions.AccountDir.LimitsPath"/>,
    /// M.ORCH-T774: <see cref="AccountPacer"/> reads these from its own sessions' transcripts, so a wall it actually hit grades
    /// its window "hit the 5-hour limit", not "Claude reported 100%") and its own tagged share of the pace gate's events
    /// (M.ORCH-T774). Pre-filtered to an exact match on <paramref name="events"/>, never an untagged one: the gate log is
    /// shared by every CLI, and an untagged event (from before this was kept) could be any of them, so a per-CLI row counts
    /// none sooner than risk counting another account's.
    /// </summary>
    private void TickAccounts(List<LedgerWindow> recorded, List<GateEvent> events, DateTime nowUtc, Func<DateTime, string?>? accountAt)
    {
        if (AccountDirs is null) return;
        foreach (var dir in AccountDirs.All())
        {
            if (dir.Account is not { } account || account == ClaudeAccount.ApiKey) continue;
            // This account's own samples only, as LoadLimits below: a folder re-signed to another account still holds the old
            // one's file until it's rewritten, and its windows were graded (and alerted on) again as this account's.
            var samples = AccountPacer.LoadSamples(dir, account);
            if (samples.Count == 0) continue;
            var hits = AccountPacer.LoadLimits(dir, account);
            var mine = events.Where(e => e.Account == account).ToList();
            // An account-less row nobody can name is this login's stretch only when it read the same peak as this login's own
            // window over it (M.ORCH-T2008); another account's window ending minutes away reads its own (M.ORCH-T559).
            var unnamed = recorded.Where(r => r.Account is null && accountAt?.Invoke(r.EndUtc.AddMinutes(-1)) is null).ToList();
            var due = PaceLedger.Due([.. recorded.Where(r => r.Account == account)], samples, hits, mine, nowUtc, _ => account, tuning)
                .Where(w => !unnamed.Any(r => r.PeakPercent == w.PeakPercent && r.StartUtc < w.EndUtc && w.StartUtc < r.EndUtc)).ToList();
            if (due.Count == 0) continue;
            try { Db.AppendLedger(due); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { continue; }
            // A per-CLI login's own hit is never raised anywhere else (RaiseNewHits only ever reads the global login's
            // limits.json): unlike the global ledger's rows, a hit here must still alert and file, or a window that blew
            // past the 99% stop into a real wall would go unreported now that it grades as one (M.ORCH-T774 review).
            foreach (var w in due) Report(w with { Why = $"{dir.Email}: {w.Why}" }, nowUtc, hitAlreadyRaised: false);
        }
    }

    /// <summary>A 5-hour limit hit read from the transcripts is the failure the orchestrator exists to prevent: raise it at once.</summary>
    private void RaiseNewHits(List<LimitObservation> hits, DateTime nowUtc)
    {
        var session = hits.Where(h => h.Kind == LimitKind.Session).ToList();
        if (alarmed is null)
        {
            // Held past the store's retries it reads as empty, and every hit in limits.json would be raised again as new:
            // try again next tick.
            if (!store.TryLoad<List<DateTime>>(AlarmsName, out var saved)) return;
            // The first run knows every hit so far as history: only hits after it are news.
            alarmed = store.Has(AlarmsName) ? [.. saved] : [.. session.Select(h => h.ResetUtc)];
            if (saved.Count == 0) Save();
        }
        var fresh = session.Where(h => !alarmed.Contains(h.ResetUtc)).OrderBy(h => h.HitUtc).ToList();
        foreach (var o in fresh)
        {
            alarmed.Add(o.ResetUtc);
            var hit = o.HitUtc;
            var around = Events(hit - TimeSpan.FromMinutes(30)).Where(e => e.AtUtc <= hit + TimeSpan.FromMinutes(1)).ToList();
            var line = $"Agents ran out of tokens: the 5-hour limit was hit at {Formatting.ResetTime(hit, nowUtc)} ({Formatting.Ago(hit, nowUtc)}), " +
                       $"{Formatting.Tokens(o.FreshUsed)} uncached into the window, resetting {Formatting.ResetTime(o.ResetUtc, nowUtc)}. " +
                       $"In the 30 minutes before it the pace gate held {around.Count(e => e.Decision == GateEvent.Held)} calls " +
                       $"and refused {around.Count(e => e.Decision == GateEvent.Refused)}.";
            say(LogEventLevel.Error, "pace ledger: " + line);
            alert("Ran out of tokens", line, true);
            if (nowUtc - hit <= Live)
                Filed(FileTicket(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[pace-ledger hit resetting {o.ResetUtc:yyyy-MM-ddTHH:mmZ}] {line} The orchestrator must never let this happen: find which draw got past the stop and close the hole.")));
        }
        if (fresh.Count > 0) Save();

        void Save()
        {
            try { store.Save(AlarmsName, alarmed!.Where(reset => nowUtc - reset < LimitCalibration.Keep).Order().ToList()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <param name="hitAlreadyRaised">Whether a <see cref="LedgerWindow.LimitHitUtc"/> hit on this window was already
    /// alerted and ticketed elsewhere the moment it was read (true for the global ledger's own windows: <see cref="RaiseNewHits"/>
    /// does that from the same <c>limits.json</c> this window's hit came from). False for a per-CLI login's own window
    /// (M.ORCH-T774 review): its hits come from its own <see cref="Sessions.AccountDir.LimitsPath"/>, which nothing else
    /// raises, so a hit there must still alert and file here, or a window that blew past the 99% stop into a real wall
    /// would go unreported now that it grades as one instead of "Claude reported 100%".</param>
    private void Report(LedgerWindow w, DateTime nowUtc, bool hitAlreadyRaised = true)
    {
        var live = nowUtc - w.EndUtc <= Live;
        // Written the same on any Windows language: a 12-hour clock with no AM/PM can't be read (M.ORCH-T405).
        var line = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"window {w.StartUtc.ToLocalTime():MMM d h:mm tt}–{w.EndUtc.ToLocalTime():h:mm tt} closed {w.Grade.ToString().ToLowerInvariant()}: {w.Why}") +
                   (w.PeakPercent is { } p ? FormattableString.Invariant($", peak {p:0}%") : "") +
                   (w.Held > 0 ? FormattableString.Invariant($", {w.Held} calls held ({w.HeldMinutes:0.#} min)") : "") +
                   (w.Refused > 0 ? $", {w.Refused} refused" : "") +
                   (w.PromptsAnswered > 0 ? $", {w.PromptsAnswered} typed prompts answered at the stop" : "") +
                   (live ? "" : " (backfilled)");
        var bad = w.Grade is WindowGrade.Over or WindowGrade.Blind;
        say(bad && live ? (w.Grade == WindowGrade.Over ? LogEventLevel.Error : LogEventLevel.Warning) : LogEventLevel.Information, "pace ledger: " + line);
        if (!live || !bad) return;

        // A limit hit was raised (and ticketed) when it was read; the window closing over is the same news.
        if (w.Grade == WindowGrade.Over && w.LimitHitUtc is not null && hitAlreadyRaised) return;
        if (w.Grade == WindowGrade.Over)
        {
            // With no limit hit, say what got past the stop (M.ORCH-T2003).
            if (w.LimitHitUtc is null)
                line += FormattableString.Invariant($"; ran {w.OvershootPercent:0.#} points past the {(tuning ?? new OrchestratorSettings()).PaceLedgerTargetPercent:0}% stop, {w.ExemptAtStop} exempt calls logged at or above it") +
                        (w.MinutesRefusalToFull is { } m ? FormattableString.Invariant($", {m:0.#} min from the first refusal to the first 100% report") : w.Refused == 0 ? ", no refusal logged" : ", the first refusal came after the first 100% report");
            alert("Window went over", line, true);
            var summary = w.LimitHitUtc is not null
                ? FormattableString.Invariant($"[pace-ledger over {w.EndUtc:yyyy-MM-ddTHH:mmZ}] Agents ran out of tokens in the 5-hour window ending {w.EndUtc.ToLocalTime():MMM d h:mm tt}: {line}. Find what got past the 99% stop.")
                : FormattableString.Invariant($"[pace-ledger over {w.EndUtc:yyyy-MM-ddTHH:mmZ}] Claude reported 100% in the 5-hour window ending {w.EndUtc.ToLocalTime():MMM d h:mm tt} without a limit hit being read: {line}. Find what got past the 99% stop.");
            Filed(FileTicket(summary));
            return;
        }
        // Blind windows recur until the cause is fixed, so one open ticket (and one alert) stands for all of them.
        var id = FileTicket($"[pace-ledger blind] {line}. The pace ran on its own estimate this long without Claude's meter: make sure it gets a fresh reading whenever tokens are being spent.");
        Filed(id);
        if (id is not null) alert("Pace was blind", line, false);
    }

    private void Filed(string? id)
    {
        if (id is not null) say(LogEventLevel.Information, $"pace ledger: filed {id} in {Repo}");
    }

    /// <summary>Files a fix in this repo unless an open ticket already carries the summary's [pace-ledger ...] marker.</summary>
    private string? File(string summary)
    {
        var marker = summary[..(summary.IndexOf(']') + 1)];
        try
        {
            using var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(WorkspaceRoot);
            if (db is null) return null;
            if (db.Tickets(Repo).Any(t => t.Ticket.Status == TicketRules.Open && t.Ticket.Summary.Contains(marker, StringComparison.Ordinal))) return null;
            return db.Add(Repo, "fix", TicketRules.Open, summary, PaceLedger.Ref).Id;
        }
        catch (Exception ex)
        {
            say(LogEventLevel.Warning, $"pace ledger: couldn't file a ticket: {ex.Message}");
            return null;
        }
    }
}
