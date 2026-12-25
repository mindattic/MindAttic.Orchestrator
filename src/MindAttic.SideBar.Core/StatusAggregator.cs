using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Tickets;
using MindAttic.Tickets;

namespace MindAttic.SideBar;

/// <summary>
/// Builds a <see cref="Snapshot"/> of the whole workspace from sources that already exist: the
/// repo folders (MindAttic.Tickets's <see cref="Workspace"/>), each repo's ticket log, the
/// Launcher's host pipes, and Claude Code's transcripts. Holds incremental state between calls,
/// so keep one instance and call <see cref="Refresh"/> on a timer. Not thread-safe.
/// </summary>
/// <remarks>With a <paramref name="statusLease"/>, only the process holding it builds snapshots; it publishes each one
/// (<see cref="SnapshotFile"/>) and every other dashboard window or daemon shows that instead of building its own (M.ORCH-T115).</remarks>
/// <param name="statusLease">With <paramref name="rateLimitFile"/>, write it only while held (or free to
/// take): every open dashboard window and the headless daemon would otherwise poll Claude's own report and
/// the session transcripts at their own moment and overwrite the one shared file with a different number
/// every few seconds, flapping the pace gate's hold and the "RATE LIMIT" banner between whichever process
/// wrote last (found live: two dashboard windows open at once, M.ORCH-T112). Null always writes, as a one-off
/// CLI run does.</param>
public sealed class StatusAggregator(OrchestratorOptions options, JsonStore? store = null, RateLimitStatusWriter? rateLimitFile = null, DispatchLease? statusLease = null)
{
    /// <summary>Activity in the workspace root itself (cross-repo sessions).</summary>
    public const string WorkspaceRootName = "(workspace root)";

    /// <summary>Only ever shows the lease holder's (the daemon's) work (M.ORCH-T5046, UiHost's): never takes or takes over the
    /// status lease, so it never writes the pace, publishes a snapshot or asks Claude's meter; it shows the published snapshot,
    /// building one of its own for display only when there's none fresh.</summary>
    public bool Follower { get; init; }

    /// <summary>Claude sessions running outside the workspace still spend the same budget.</summary>
    public const string OutsideName = "(outside workspace)";

    /// <summary>How far back usage is kept: long enough for a rolling week and a peak block.</summary>
    public const int HistoryDays = 7;

    private readonly Workspace workspace = new(options.WorkspaceRoot);
    private readonly OpenTicketSource tickets = new();
    private readonly TranscriptReader transcripts = new(options.ClaudeProjectsDir, options.TranscriptCache) { WatchForChanges = true };
    private Sessions.ContextCycler? cycler;
    private Sessions.ContextCycler contextCycler => cycler ??= new(SessionContextDir) { ProjectsDir = options.ClaudeProjectsDir };

    /// <summary>Where the context gate keeps each session's state; null reads the real one. Replaceable for tests.</summary>
    internal string? SessionContextDir { get; init; }

    private Billing.BillingSwitch? billingSwitch;
    private Billing.ApiSpendLedger? apiLedger;

    /// <summary>When Anthropic's bill (api-cost.json) was last written as seen by the last fold (M.ORCH-T953); MinValue: none.
    /// Starts unset, so the first refresh folds whatever is there.</summary>
    private DateTime? apiBillStamp;

    /// <summary>The billing switch (M.ORCH-T436) whose mode and CLIs each snapshot shows; the dashboard's toggle switches it.
    /// The CLIs the rebalancer failed over to the API key (M.ORCH-T664) are read from <see cref="Store"/>, so they're never asked
    /// back onto the mode.</summary>
    public Billing.BillingSwitch BillingSwitch
    {
        get => billingSwitch ??= new(SessionContextDir) { FailedOver = () => Sessions.AccountRebalancer.LoadFailovers(Store) };
        init => billingSwitch = value;
    }
    private readonly SubagentActivityReader subagents = new(options.ClaudeProjectsDir);

    /// <summary>Each repo's uncommitted/unpushed/stash/local-only-ignored counts (M.ORCH-T2036), read in the background on
    /// a slow cadence; replaceable for tests.</summary>
    internal RepoLocalWorkReader LocalWork { get; init; } = new();

    /// <summary>Each repo's GitHub archived/wip/untagged standing (M.ORCH-T2038), swept rarely in the background;
    /// replaceable for tests.</summary>
    internal RepoGitHubReader GitHubStanding { get; init; } = new();
    private readonly Dictionary<string, Sessions.ContextCycler> loginMarks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The global login's context gate and each per-CLI login's own marks folder, where the gate marks that login's
    /// CLIs' subagents (M.ORCH-T1410).</summary>
    private IEnumerable<Sessions.ContextCycler> SubagentMarkCyclers()
    {
        yield return contextCycler;
        IReadOnlyList<Sessions.AccountDir> logins;
        try { logins = Accounts.Dirs.All(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var login in logins)
        {
            if (!loginMarks.TryGetValue(login.MarksDirectory, out var c))
                loginMarks[login.MarksDirectory] = c = new(login.MarksDirectory) { ProjectsDir = options.ClaudeProjectsDir };
            yield return c;
        }
    }

    /// <summary>The Launcher tabs open now (a live pipe scan); replaceable for tests.</summary>
    internal Func<IReadOnlyList<HostSession>> ScanHosts { get; init; } = new HostSessionScanner(options).Scan;

    /// <summary>Codex's and Gemini's own logs under your profile; replaceable for tests.</summary>
    internal ProviderLogReader OtherProviders { get; init; } = ProviderLogReader.Default();
    private readonly ProviderLimitsState providerLimits = new();

    /// <summary>The chats ChatHost's index lists as open; replaceable for tests.</summary>
    internal Func<IReadOnlyList<Chats.OpenChatEntry>> OpenChats { get; init; } = () => Chats.ChatIndexFile.Open();

    /// <summary>Claude's own usage report (claude-usage.json); null reads the real one. Replaceable for tests.</summary>
    internal string? ReportedUsagePath { get; init; }

    private AccountPacer? accountPacer;

    /// <summary>The per-CLI Claude logins' own pacing (M.ORCH-T559); tests point it at their own folders. By default only the
    /// process writing the real rl-status.json writes theirs, and only for the real account folders.</summary>
    public AccountPacer Accounts
    {
        get => accountPacer ??= new AccountPacer { ProjectsDir = options.ClaudeProjectsDir, Probe = ReportedUsagePath is null, Allowances = Allowances, Cutoffs = Cutoffs, Locks = Locks, Members = () => MemberRoster.Load(Store.Db), CliOnLogin = CliOnOwnLogin, Db = ReportedUsagePath is null ? Db : null,
            UsageCreditStore = ReportedUsagePath is null ? Store : null,
            Mesh = ReportedUsagePath is null ? new Mesh.MeshBurn.Keeper() : null };
        init => accountPacer = value;
    }

    /// <summary>Reads Claude's meter when no statusline has for a while and tokens are being spent. By default only a
    /// process that writes the real rl-status.json under the status lease (the daemon, a dashboard) asks, and only for the
    /// real claude-usage.json; tests set their own.</summary>
    internal ClaudeMeterProbe? MeterProbe { get; init; }
    private ClaudeMeterProbe? defaultProbe;
    private ClaudeMeterProbe? Probe => MeterProbe ??
        (ReportedUsagePath is null && statusLease is not null && rateLimitFile?.Path == new RateLimitStatusWriter().Path
            ? defaultProbe ??= new ClaudeMeterProbe { AccountKey = () => ClaudeAccount.Current(new ClaudeAccount().ConfigPath), MayRefresh = NoCliOnGlobalLogin } : null);

    /// <summary>What the global login's meter probe last did, while it keeps failing (M.ORCH-T4913): null when it reads fine, never asked or isn't this process's.</summary>
    internal string? MeterFailure => (statusLease is null || statusLease.IsHeld) && Probe is { FailuresInRow: > 0, LastResult: { } r, LastAskUtc: { } asked } && DateTime.UtcNow - asked <= ClaudeMeterProbe.IdleEvery * 2 ? r : null;

    /// <summary>Whether no Claude CLI runs on the global login (M.ORCH-T684): then its saved token is refreshed by the probe, since
    /// nothing else would, and no CLI holds a refresh token that refreshing here would spend.</summary>
    private bool NoCliOnGlobalLogin()
    {
        var own = contextCycler.OnOwnLogin();
        return !contextCycler.LiveSessions(DateTime.UtcNow).Keys.Any(id => !own.ContainsKey(id));
    }

    /// <summary>Whether a live Claude CLI runs on the per-CLI login <paramref name="email"/> (M.ORCH-T1119), for its probe's refresh.</summary>
    private bool CliOnOwnLogin(string email)
    {
        var own = contextCycler.OnOwnLogin();
        var dirs = Accounts.Dirs;
        return contextCycler.LiveSessions(DateTime.UtcNow).Keys.Any(id =>
            own.TryGetValue(id, out var folder) && string.Equals(dirs.Of(folder)?.Email, email, StringComparison.OrdinalIgnoreCase));
    }
    private DateTime auditStamp;

    /// <summary>Which Claude account is signed in, so a switch to another leaves the old one's usage behind. Like the
    /// probe, only the process writing the real rl-status.json watches the real sign-in by default; tests set their own.</summary>
    internal ClaudeAccount? Account { get; init; }
    private ClaudeAccount? defaultAccount;
    private ClaudeAccount? SignIn => Account ??
        (ReportedUsagePath is null && statusLease is not null && rateLimitFile?.Path == new RateLimitStatusWriter().Path
            ? defaultAccount ??= new ClaudeAccount() : null);

    // What the transcripts add up to only changes when they do (M.ORCH-T116): kept until the reader's version, the day or the
    // sessions billed elsewhere move.
    private (long Version, DateTime Today, string OffSubscription) claudeKey = (-1, default, "");

    // The last settings read, kept through a refresh that can't read them (M.ORCH-T720).
    private OrchestratorSettings? lastSettings;
    private List<TranscriptSession> claudeSessions = [];
    private List<TranscriptSession> subscriptionSessions = [];
    private List<UsageEvent> claudeEvents = [];
    private string? lastAccount;
    /// <summary>The stored limit hits as last read: limits.json held past the store's retries for a refresh isn't no hits (M.ORCH-T346).</summary>
    private List<LimitObservation>? lastLimits;
    private double? typicalPerSession;

    // Claude's meter readings (orchestrator.db's usage_samples, M.ORCH-T494), reread only when another process has added some
    // since; those recorded here that couldn't be written yet go out with the next.
    private List<UsageSample>? samples;
    private (long Count, string Last) samplesStamp;
    private readonly List<UsageSample> unsavedSamples = [];
    private long? samplesEstimate;
    // The last report with a usable 5-hour window: carried while that window runs, so one tick without one never drops the limit.
    private ReportedUsage? lastReported;
    // Claude's week at the stop line, held until its reset as the hooks latch it (M.ORCH-T438).
    private ReportedWindow? weekStop;
    private BudgetCalculator.StopHold? stopHold;
    private DateTime? probedReset;
    private DateTime historySavedUtc;
    private IReadOnlyDictionary<string, IReadOnlySet<string>> links = new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>The options it was built with.</summary>
    public OrchestratorOptions Options => options;
    /// <summary>The settings and state store it reads and writes; a new <see cref="JsonStore"/> when none was given.</summary>
    public JsonStore Store { get; } = store ?? new JsonStore();

    /// <summary>The logins the user let past their weekly target (M.ORCH-T694), those whose time or weekly reset has come ended
    /// (and logged) first.</summary>
    private IReadOnlyList<WeeklyAllowance> Allowances()
    {
        var now = DateTime.UtcNow;
        WeeklyAllowances.Prune(Store, now);
        return WeeklyAllowances.Active(Store, now);
    }

    /// <summary>The members' own usage cutoffs (M.ORCH-T707).</summary>
    private IReadOnlyList<UsageCutoff> Cutoffs() => UsageCutoffs.Load(Store);

    /// <summary>The logins locked by hand or by their own weekly cutoff (M.ORCH-T2117, M.ORCH-T2122).</summary>
    private IReadOnlyList<LoginLock> Locks() => LoginLocks.Load(Store);

    /// <summary>Keeps the members table's names and roles claude.ai's (M.ORCH-T701).</summary>
    internal MemberProfileSync MemberProfiles { get; } = new();

    private OrchestratorDb? db;

    /// <summary>The repo's data/orchestrator.db in the workspace's main checkout (M.ORCH-T490): the account roster.</summary>
    public OrchestratorDb Db
    {
        get => db ??= new OrchestratorDb(OrchestratorDb.LivePath);
        init => db = value;
    }

    /// <summary>Where the lease holder publishes its snapshots; defaults to beside the transcript cache.</summary>
    internal string? SnapshotPath { get; init; }

    private SnapshotFile? published;
    private SnapshotFile Published => published ??= new SnapshotFile(SnapshotPath ??
        Path.Combine(Path.GetDirectoryName(options.TranscriptCache) is { Length: > 0 } d ? d : Store.Directory, "status-snapshot.json"));

    /// <summary>Whether the last <see cref="Refresh"/> showed the lease holder's published snapshot rather than building one.</summary>
    public bool LastWasShared { get; private set; }

    /// <summary>
    /// The workspace now. Holding the status lease (or taking it while it's free), this builds the snapshot and publishes
    /// it; otherwise it shows the holder's latest, building its own only when there's none younger than
    /// <see cref="SnapshotFile.MaxAge"/>. A refresh for a given time always builds its own.
    /// </summary>
    public Snapshot Refresh(DateTime? nowUtc = null)
    {
        LastWasShared = false;
        if (!Follower && nowUtc is null && statusLease is not null && !statusLease.IsHeld && !statusLease.TryAcquire() && HolderWedged(DateTime.UtcNow))
            statusLease.TakeOver();
        if (nowUtc is null && (Follower || (statusLease is not null && !statusLease.IsHeld && !statusLease.TryAcquire())) &&
            Published.Read(DateTime.UtcNow) is { } shared && !ResetSince(shared, DateTime.UtcNow))
        {
            LastWasShared = true;
            return KnownRepos(WithLiveBilling(WithLiveQueue(shared), DateTime.UtcNow));
        }
        var snapshot = Build(nowUtc ?? DateTime.UtcNow);
        if (nowUtc is null && statusLease is { IsHeld: true } && statusLease.TryAcquire())
        {
            if (lastSettings is { } set) Published.KeepParts = TimeSpan.FromSeconds(set.SnapshotPartKeepSeconds);
            snapshot = snapshot with { RestVersion = Published.Write(snapshot) };
        }
        return KnownRepos(snapshot);
    }

    /// <summary>The lease holder's latest published snapshot, with none of <see cref="Refresh"/>'s reread of the ticket queue: for
    /// a reader of the budget and pace alone (M.ORCH-T5681). Null when there's none fresh, or a window reset since it.</summary>
    public Snapshot? LatestPublished(DateTime nowUtc) =>
        Published.Read(nowUtc) is { } shared && !ResetSince(shared, nowUtc) ? KnownRepos(WithLiveBilling(shared, nowUtc)) : null;

    /// <summary>How long the lease holder's published snapshot may go unwritten before it counts as wedged and another process
    /// takes the lease over (M.ORCH-T2310). Past <see cref="SnapshotFile.MaxAge"/> a reader only built its own snapshot, which
    /// never asks Claude's meter: a hung dashboard holding the lease left every login unread for 19 hours (Nov 23 18:25Z to
    /// Nov 24 13:40Z). Well past the longest refresh seen, so a slow holder isn't robbed mid-build.</summary>
    public static readonly TimeSpan HolderWedgedAfter = TimeSpan.FromMinutes(10);

    private bool HolderWedged(DateTime nowUtc) => Published.Age(nowUtc) is { } age && age > HolderWedgedAfter;

    /// <summary>Refreshes <see cref="Sessions.SessionControl.KnownRepoNames"/> from every snapshot this process shows,
    /// built here or shown from another's: the one roster a repo-name display with no workspace of its own (a tab-matching
    /// helper, a view model) reads to tell a dot-prefix two or more repos share from one unique to a single repo.</summary>
    private static Snapshot KnownRepos(Snapshot snapshot)
    {
        Sessions.SessionControl.KnownRepoNames = [.. snapshot.Repos.Select(r => r.Name)];
        return snapshot;
    }

    // Each workspace root's ticket-database queue as last read, by its database path and the ticket cache's snapshot it was read
    // from (M.ORCH-T396, M.ORCH-T2277, M.ORCH-T2400).
    private readonly Dictionary<string, (MindAttic.Tickets.Data.TicketCacheSnapshot Snapshot, IReadOnlySet<string> Approved, IReadOnlyDictionary<string, long> Priorities, OpenTicketSource.WorkState Work)> liveQueues =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="shared"/> with approvals, priorities, assignees and reservations as the ticket databases hold them now
    /// (M.ORCH-T396, M.ORCH-T762): the holder's snapshot can be up to <see cref="SnapshotFile.MaxAge"/> old, and a ticket just
    /// approved in Tickets (then dispatched) or bumped would read as it was. Every workspace root's database, the extra roots'
    /// too (M.ORCH-T2277): the primary root's alone replaced the other roots' approvals with none, and laid the primary's over
    /// a snapshot whose containers and levels were another root's, so `next` handed out its approved containers as work.
    /// Each reread only when its database changes; any root that can't be read leaves <paramref name="shared"/> as it is.
    /// </summary>
    internal Snapshot WithLiveQueue(Snapshot shared)
    {
        var approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var priorities = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var assignees = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reservations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var any = false;
        try
        {
            foreach (var root in new[] { workspace.Root }.Concat(options.ExtraWorkspaceRoots).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = MindAttic.Tickets.Data.TicketsDb.DefaultPath(root);
                if (!File.Exists(path)) continue;
                using var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(root);
                if (db is null) return shared; // as one that can't be read: its approvals are the holder's
                var cache = MindAttic.Tickets.Data.TicketCache.For(root);
                cache.Refresh(db);
                var rows = cache.Snapshot;
                if (!liveQueues.TryGetValue(path, out var live) || !ReferenceEquals(live.Snapshot, rows))
                {
                    liveQueues[path] = live = (rows,
                        rows.Rows.Values.Where(r => r.Approval == MindAttic.Tickets.Data.TicketsDb.Approved).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
                        rows.Rows.Values.Where(r => r.Priority != 0).ToDictionary(r => r.Id, r => r.Priority, StringComparer.OrdinalIgnoreCase),
                        OpenTicketSource.WorkState.Of(db));
                }
                any = true;
                approved.UnionWith(live.Approved);
                foreach (var p in live.Priorities) priorities.TryAdd(p.Key, p.Value);
                foreach (var a in live.Work.Assignees) assignees.TryAdd(a.Key, a.Value);
                foreach (var r in live.Work.Reservations) reservations.TryAdd(r.Key, r.Value);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            return shared; // the holder's, as read then: tried again next refresh
        }
        return !any ? shared : shared with
        {
            Approved = approved, Priorities = priorities, Assignees = assignees, Reservations = reservations,
        };
    }

    /// <summary>
    /// <paramref name="shared"/> with billing as it is now once the mode was written after the holder built it (M.ORCH-T452): a
    /// switch from this process (the dashboard's toggle, <c>orchestrator billing</c>) read back as the old mode for up to
    /// <see cref="SnapshotFile.MaxAge"/>, snapping the toggle back and naming the old billing in the header.
    /// </summary>
    public Snapshot WithLiveBilling(Snapshot shared, DateTime now)
    {
        try
        {
            var mode = BillingSwitch.ModeFile.Path;
            if (!File.Exists(mode) || File.GetLastWriteTimeUtc(mode) < shared.TakenUtc) return shared;
            var billing = BillingSwitch.Status([.. shared.Repos.SelectMany(r => r.Hosts)], now);
            var bySession = billing.Clis.ToDictionary(c => c.SessionId, Billing.BillingText.Of, StringComparer.Ordinal);
            return shared with
            {
                Billing = billing,
                Agents = [.. shared.Agents.Select(a => bySession.TryGetValue(a.SessionId, out var b) ? a with { Billing = b } : a)],
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return shared; // the holder's, as published: tried again next refresh
        }
    }

    /// <summary>A CLI's login in words (M.ORCH-T606): its own login's name, else the fallback (M.ORCH-T672): the API key while it bills, else the global login's (its member's own seat, never marked a fallback); null
    /// when neither is known. The names are the logins' aliases (M.ORCH-T614), their emails' part before the @ by default.</summary>
    internal static string? LoginText(string? ownName, string? globalName, bool billingIsApiKey = false) =>
        ownName ?? (billingIsApiKey ? "API key (fallback)" : globalName);

    private Snapshot Build(DateTime now)
    {
        var warnings = new List<string>();
        // Settings that can't be read now keep the last ones read, rather than pace and the subagent cap on defaults (M.ORCH-T720).
        if (Store.TryLoadSettings(out var read)) lastSettings = read;
        else warnings.Add($"settings in {Store.Describe(JsonStore.SettingsName)} couldn't be read; " +
            (lastSettings is null ? "showing defaults until they can be" : "using the last ones read until they can be"));
        var settings = lastSettings ?? read;
        // Extra workspace roots (M.ORCH-T1752): their repos become tiles too, same as the primary root's, but only
        // here — the ticket-queue/audit/worktree plumbing above stays scoped to workspace.Root, since a repo from
        // another root has no ticket database or worktrees to bring into it.
        var repos = options.ExtraWorkspaceRoots.Count == 0 ? workspace.Repos()
            : (IReadOnlyList<Repo>)
                [.. workspace.Repos().Concat(options.ExtraWorkspaceRoots.SelectMany(r => new Workspace(r).Repos()))
                    .DistinctBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];

        // Worktrees the scheduler creates live outside the workspace; credit them to their repo.
        var matcher = new RepoMatcher(repos
            .SelectMany(r => new[] { (r.Name, r.Path), (r.Name, Path.Combine(settings.WorktreeRoot, r.Name)) })
            .Append((WorkspaceRootName, workspace.Root)));
        string Bucket(string? dir) => matcher.Match(dir) ?? OutsideName;

        var startOfToday = now.ToLocalTime().Date; // the day of the refresh asked for, not of the wall clock
        var startOfTodayUtc = startOfToday.ToUniversalTime();
        var historyStartUtc = startOfToday.AddDays(-HistoryDays).ToUniversalTime();

        // Claude's sessions drive the budget and pacing (its limits are Claude's); every provider's
        // count toward repo activity and per-repo totals.
        transcripts.WorktreeRoot = settings.WorktreeRoot;
        var polled = transcripts.Poll(historyStartUtc);
        // A CLI on an API key, a gateway or a cloud provider spends none of the subscription's windows (the hooks record each
        // session's auth): its tokens, limit hits and burn stay out of the budget and the pace, though its work still shows.
        var offSubscription = contextCycler.OffSubscription();
        // A CLI on a Claude login of its own (M.ORCH-T559) spends its account's windows, not the global login's: paced apart
        // (AccountPacer), though its work still shows.
        var ownLogin = contextCycler.OnOwnLogin();
        var offKey = string.Join(",", offSubscription.Keys.Concat(ownLogin.Keys).Order(StringComparer.Ordinal));
        if (claudeKey != (transcripts.Version, startOfTodayUtc, offKey))
        {
            claudeKey = (transcripts.Version, startOfTodayUtc, offKey);
            claudeSessions = [.. polled.Select(s => s with { UsageToday = s.UsageSince(startOfTodayUtc) })];
            subscriptionSessions = [.. claudeSessions.Where(s => s.SessionId is not { } id || !offSubscription.ContainsKey(id) && !ownLogin.ContainsKey(id))];
            claudeEvents = [.. subscriptionSessions.SelectMany(s => s.Events).OrderBy(e => e.AtUtc)];
            typicalPerSession = Pacer.TypicalPerSession(subscriptionSessions.Select(s => s.Events), historyStartUtc);
        }
        var allSessions = claudeSessions;
        var providerSessions = OtherProviders.Poll(historyStartUtc)
            .Select(s => s with { UsageToday = s.UsageSince(startOfTodayUtc) })
            .ToList();
        var sessions = allSessions.Concat(providerSessions).ToLookup(s => Bucket(s.Cwd));
        var hostSessions = ScanHosts().ToLookup(h => Bucket(h.WorkingDirectory));

        var result = new List<RepoStatus>(repos.Count + 2);
        foreach (var repo in repos)
            result.Add(Repo(repo.Name, repo.Path, tickets.OpenFor(repo, warnings)) with { LocalWork = LocalWork.Get(repo.Name, repo.Path, now), GitHub = GitHubStanding.Get(repo.Path, now) });

        foreach (var pseudo in new[] { (WorkspaceRootName, workspace.Root), (OutsideName, "") })
        {
            if (sessions[pseudo.Item1].Any() || hostSessions[pseudo.Item1].Any())
                result.Add(Repo(pseudo.Item1, pseudo.Item2, []));
        }

        var events = claudeEvents;
        // Read before the sign-in, so a reading written just after a /login is judged against the new account, never
        // confirmed as the old one's.
        var reported = ReportedUsage.Load(now, ReportedUsagePath);
        // Only the current account's spans count: what another account spent, reported or hit isn't this one's (its weekly
        // stop kept every prompt refused though the new account had room), and going back to an account picks its own up
        // again. Hits stay for learning the limits; their walls go.
        var signIn = SignIn?.Read(now);
        // The probe's last reading, where a statusline wrote over it before this refresh read it (M.ORCH-T479); only the
        // signed-in account's.
        if (Probe?.LastReading is { } probed && (signIn is null || signIn.Owns(probed)))
            reported = ClaudeMeterProbe.Fresher(reported, probed, now);
        var calibration = Calibrate(subscriptionSessions, events, historyStartUtc, now, signIn?.History);
        var switchedNow = false;
        var weekMoved = false;
        if (signIn is not null)
        {
            if (signIn.Account != lastAccount)
            {
                switchedNow = lastAccount is not null;
                lastAccount = signIn.Account;
                lastReported = null;
                weekStop = null;
                stopHold = null; // the old account's held stop isn't this one's (M.ORCH-T2010)
            }
            events = [.. events.Where(e => signIn.Contains(e.AtUtc))];
            if (reported is not null && (!signIn.Owns(reported) || reported.Account is null && signIn.Switched && !signIn.Contains(reported.AtUtc))) reported = null;
            if (reported is not null) SignIn!.Confirm(signIn.Account, reported, now);
            calibration = new LimitCalibration([.. calibration.Observations.Where(o => signIn.Contains(o.HitUtc) || o.ResetUtc <= now)])
                { Mine = t => !signIn.Others(t) };
            // Every account's latest 5h and weekly percent and resets (M.ORCH-T490): a sign-in refreshes its row, and each
            // point the week moves refreshes it again and reads the meter.
            try { weekMoved = AccountRoster.Observe(Db, signIn, SignIn!.Profile, reported, now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        }
        // The global login's own reading, for a per-CLI folder signed in to the same account (M.ORCH-T4804).
        (string Account, ReportedUsage Reading)? globalReading = signIn is { IsApiKey: false } && reported is not null ? (signIn.Account, reported) : null;
        // No statusline reporting while tokens are spent (a CLI waiting on subagents): read Claude's meter directly (M.ORCH-T203).
        // An account just signed in to has no window of its own yet (every other CLI still shows the old one's): read it now.
        if (Probe is { } probe && (statusLease is null || statusLease.IsHeld) && signIn?.IsApiKey != true)
        {
            // A window that reset since the last reading, with tokens spent in the new one: its percent is unknown until read,
            // so read it now rather than after StaleAfter (or the last ask's wait) runs out.
            var lapsed = ResetSinceReading(reported, now) is { } r && events.Count > 0 && events[^1].AtUtc >= r && events[^1].AtUtc <= now ? r : (DateTime?)null;
            if (switchedNow || lapsed is { } l && l != probedReset)
            {
                probe.Reset();
                probedReset = lapsed ?? probedReset;
            }
            // Seen when the running window was last read, not when a statusline last restamped the file (M.ORCH-T479).
            var seen = ClaudeMeterProbe.SeenAt(reported, signIn is null ? samples ?? [] : (samples ?? []).Where(s => signIn.Contains(s.AtUtc)), now);
            // A sign-in that just moved is read at once, even back to an account whose window is confirmed: claude-usage.json
            // holds the old account's last reading until a CLI replies, minutes on, and the budget, dashboard and statusline
            // showed nothing of the new one's meter until then (M.ORCH-T486).
            // The week moved a point since the roster's reading: read the meter again for it (M.ORCH-T490).
            probe.Tick(seen, events, now, force: switchedNow || weekMoved || lapsed is not null || signIn is { Switched: true } && !signIn.HasWindow(now),
                samples: signIn is null ? samples ?? [] : (samples ?? []).Where(s => signIn.Contains(s.AtUtc)));
            // The global login's probe is recorded beside the own logins' (M.ORCH-T687), so the usage report can say what it did.
            if (ReferenceEquals(probe, defaultProbe) && SignIn?.Profile?.Email is { Length: > 0 } globalEmail)
                Accounts.ObserveGlobal(globalEmail, probe, subscriptionSessions.Count, events, now);
        }
        var reportedLimit = ReportedLimitFrom(reported, events, now, signIn, settings);
        // A 5-hour window only where Claude's newest reading shows one (M.ORCH-T4556); an API key has none either.
        var noFiveHour = signIn is { IsApiKey: true } || !AccountPacer.HasFiveHourWindow(SignIn?.Profile?.Plan, reported);
        List<UsageSample> mine = signIn is null ? samples ?? [] : [.. (samples ?? []).Where(s => signIn.Contains(s.AtUtc))];
        reported = ReportedLimit.Highest(mine, reported, now);
        reported = KeepWindow(reported, now);
        // The login's email falls back to the one its profile file names, so its member's own cutoffs apply before the sign-in read lands (M.ORCH-T742).
        var cutoffEmail = SignIn?.Profile?.Email is { Length: > 0 } profileEmail ? profileEmail : LoginLook.GlobalEmail(Accounts.Dirs);
        var paceSettings = UsageCutoffs.Apply(Cutoffs(), cutoffEmail, settings);
        string? allowedWhy = null;
        // The global login's member let past the weekly target by the user (M.ORCH-T694): its week stops at the wall meanwhile.
        if (cutoffEmail is { Length: > 0 } allowedEmail)
        {
            var allowedResult = WeeklyAllowances.Apply(Allowances(), allowedEmail, paceSettings, now);
            paceSettings = allowedResult.Settings;
            allowedWhy = allowedResult.Why;
        }
        // The global login let run into the usage credits by the owner (M.ORCH-T5368), as AccountPacer lets an own one: past both
        // cutoffs to the walls while it's under its own dollar stop and the balance isn't spent.
        var credits = ReportedUsagePath is null && signIn is not { IsApiKey: true } ? UsageCreditOptIns.Load(Store) : null;
        var creditOptIn = UsageCreditOptIns.For(credits, cutoffEmail);
        if (credits is not null && UsageCreditOptIns.May(creditOptIn, credits, settings)) paceSettings = UsageCreditOptIns.Apply(paceSettings);
        else creditOptIn = null;
        var budget = BudgetCalculator.Compute(events, paceSettings, now, startOfTodayUtc, learned: calibration,
            reported: reported, reportedLimit: reportedLimit, ledgerFromUtc: signIn?.LedgerFrom, reportedSeenUtc: ReportedLimit.FirstSeen(mine, reported));
        budget = HoldWeeklyStop(budget, now);
        budget = BudgetCalculator.HoldStopPercent(budget, ref stopHold);

        var recentFrom = now - BudgetCalculator.RecentWindow;
        var active = subscriptionSessions.Count(s => s.Events.Count > 0 && s.Events[^1].AtUtc >= recentFrom);
        DateTime? marksSeenThrough = null;
        // A global login with no 5-hour window (Ultra, owner 2026-12-08) is paced on its week alone, as AccountPacer paces an own one (M.ORCH-T4543).
        var paceBudget = noFiveHour ? Pacer.WithoutFiveHour(budget) : budget;
        var pace = Pacer.Compute(paceBudget, active, typicalPerSession, paceSettings, now,
            rateLimitFile?.AgentDelay(now) ?? 0, rateLimitFile is null ? 0 : contextCycler.Subagents(out marksSeenThrough));
        pace = pace with
        {
            SubagentsSeenThroughUtc = marksSeenThrough,
            SubagentsByCli = rateLimitFile is null ? new Dictionary<int, int>() : contextCycler.AliveSubagents(now)
                .Where(x => x.Cli is not null).GroupBy(x => x.Cli!.Value).ToDictionary(g => g.Key, g => g.Count()),
        };
        if (allowedWhy is not null) pace = pace with { Note = $"{pace.Note} {allowedWhy}" };
        // No 5-hour window: no 5-hour trend, so no cool-off, abort, alert or chart reads one (M.ORCH-T4556).
        var utilization = noFiveHour ? null : UtilizationSeries.Build(mine, budget, paceSettings.PaceTargetPercent, now, settings.PaceExponent, settings.UtilizationMinSpacingSeconds);
        // The weekly chart (M.ORCH-T1403), for the global login the same way each per-CLI login gets its own (AccountPacer.Pace).
        var weeklyUtilization = WeeklyUtilizationSeries.Build(mine, budget, paceSettings.WeeklyStopPercent, now);
        // On course to end under its target: the allowance shown to the CLIs (and held to by the pace gate) says to start more (M.ORCH-T529).
        // No 5-hour window (Ultra): no 5-hour trend raises or cools anything (owner 2026-12-08).
        pace = Pacer.UnderTarget(pace, noFiveHour ? null : utilization, settings.MaxSubagents);
        // Split across many CLIs whose live trend together crossed the pace line: new subagents start slower until it bends back (M.ORCH-T785).
        pace = Pacer.CoolOff(pace, noFiveHour ? null : utilization, Math.Max(active, pace.SubagentsByCli.Count), settings);
        // Under the pace guards' start line on both windows, none of the above holds anything: full speed (M.ORCH-T1592).
        pace = Pacer.Dormant(pace, paceBudget, paceSettings, active);
        if (pace.GuardsDormant && allowedWhy is not null) pace = pace with { Note = $"{pace.Note} {allowedWhy}" };
        // An API key has no 5-hour or weekly window: nothing it spends is held against the subscription's learned limits.
        if (signIn is { IsApiKey: true })
        {
            budget = BudgetCalculator.Compute(events, settings with { BlockBudget = null, WeeklyBudget = null }, now, startOfTodayUtc);
            pace = new Pace(PaceMode.Unpaced, settings.MaxConcurrentSessions, 0, budget.RecentFreshPerHour, null, null, null, Pacer.ApiKeyNote);
        }
        else
        {
            // The week's own pace, its session admission and its wind-down at the cutoff, as for an own login (M.ORCH-T4543).
            if (noFiveHour)
                pace = Pacer.WeeklyPace(pace, weeklyUtilization, rateLimitFile?.AgentDelay(now) ?? 0, settings.MaxSubagents, paceSettings);
            pace = Pacer.WeeklySessions(pace, weeklyUtilization, active);
            // A login that may spend the usage credits (M.ORCH-T5368) has no cutoff to wind down short of, week or 5-hour.
            if (creditOptIn is null) pace = Pacer.WeeklyWindDown(pace, weeklyUtilization, active, paceSettings);
            // From the pace guards' start line the login works single-threaded: no new subagents (M.ORCH-T5420).
            pace = Pacer.SingleThread(pace, paceBudget, paceSettings);
            // The room under the stop limits a burst of new subagents (M.ORCH-T959): they spend past the stop while it waits for a tool call.
            if (creditOptIn is null) pace = Pacer.CapByStopHeadroom(pace, noFiveHour ? null : ReportedUsage.Usable(reported?.FiveHour, now)?.Percent, Pacer.StopPercent(paceSettings), paceSettings);
            // No window's stop holds it while it may spend the usage credits (M.ORCH-T5368); a lock still does, just below.
            if (creditOptIn is not null) pace = AccountPacer.LiftForUsageCredits(pace, creditOptIn);
            // The global login's own lock (M.ORCH-T2117), scoped exactly as its own weekly cutoff just above: never the API key's.
            if (cutoffEmail is { Length: > 0 } ownEmail && LoginLocks.For(Locks(), ownEmail) is { } locked)
                pace = AccountPacer.LockedPace(pace, ownEmail, locked);
        }
        // Short of RAM, nothing new starts, whatever the windows allow (M.ORCH-T1494).
        pace = Pacer.CapByMemory(pace, Activity.NodeAdmission.Observe(settings, now), settings);
        // Under the disk floor even after a self-cleanup, nothing new starts either (M.ORCH-T1679): the pace carries why.
        pace = Pacer.HoldForDisk(pace, Activity.DiskGuard.Shared.Observe(settings, now), settings);
        var writing = !Follower && rateLimitFile is not null && (statusLease is null || statusLease.IsHeld || statusLease.TryAcquire());
        if (writing) rateLimitFile!.Write(budget, pace, settings, noFiveHour);
        // What the global login spends past 100% of either window is counted against the usage credits (M.ORCH-T5368), once, by
        // the process writing its status.
        if (writing && creditOptIn is not null && cutoffEmail is { Length: > 0 } creditEmail && events.Count > 0 && events[^1].AtUtc > creditOptIn.CountedThroughUtc)
        {
            var pastPlan = ReportedUsage.Usable(reported?.FiveHour, now)?.Percent >= 100 || ReportedUsage.Usable(reported?.Week, now)?.Percent >= 100;
            try { UsageCreditOptIns.Count(Store, creditEmail, events, pastPlan, settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { warnings.Add($"usage credits: {ex.Message}"); }
        }
        // Each per-CLI login's own budget and pace (M.ORCH-T559), written for its CLIs' hooks by the process writing the global one.
        IReadOnlyList<AccountPace> accountPaces = [];
        try { accountPaces = Accounts.Tick(claudeSessions, ownLogin, settings, now, startOfTodayUtc, writing && rateLimitFile?.Path == new RateLimitStatusWriter().Path, globalReading); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { warnings.Add($"per-CLI logins: {ex.Message}"); }
        // Each member's name and role as claude.ai has them (M.ORCH-T701), read at each sign-in and periodically after, by the
        // process keeping the real status.
        if (writing && ReportedUsagePath is null && rateLimitFile?.Path == new RateLimitStatusWriter().Path)
        {
            try
            {
                IEnumerable<(string, string)> configs = Accounts.Dirs.All().Select(d => (d.ConfigPath, d.CredentialsPath));
                if (SignIn is { } global) configs = configs.Prepend((global.ConfigPath, ClaudeMeterProbe.DefaultCredentialsPath));
                MemberProfiles.Tick(Db, [.. configs], now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add($"member sync: {ex.Message}"); }
        }

        var runningSubagents = subagents.Poll(SubagentMarkCyclers(), now);
        var sessionContexts = contextCycler.Load().DistinctBy(c => c.SessionId, StringComparer.Ordinal).ToDictionary(c => c.SessionId, StringComparer.Ordinal);
        var asking = contextCycler.AskingQuestions(now);
        var agentBoard = AgentBoard.Build(result, pace, Store.LoadAssignments(), runningSubagents, options.WorkingWindow, now, contextCycler.LiveSessions(now),
            sessionContexts.Values.Where(c => c.Pid is not null).ToDictionary(c => c.SessionId, c => c.Pid!.Value, StringComparer.Ordinal),
            asking.Keys.ToHashSet(StringComparer.Ordinal), Sessions.BackgroundJobs.RunningByCli(contextCycler.Directory, now), sessionContexts, asking);
        // A repo whose CLI's own turn sits idle still counts as working while one of its subagents runs on (M.ORCH-T1824):
        // Classify (above, building result/Repo()) only read each session's own last write and open Launcher tabs, blind to
        // a subagent the context gate already knows is alive -- the same "busy" a CLI's own badge already means
        // (AgentBoardRow.IsBusy) -- so a CLI whose subagents kept it busy read Waiting (or worse, Dormant) here, which fed a
        // false "needs you" alert below and every dashboard tab's repo card (LoginScope.Keep re-derives from this same
        // Snapshot, M.ORCH-T1824 fixed there too).
        var workingBySubagent = agentBoard.Where(a => a.Subagents.Count > 0).Select(a => a.Repo).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (workingBySubagent.Count > 0)
            for (var i = 0; i < result.Count; i++)
                if (result[i].State != RepoState.Working && workingBySubagent.Contains(result[i].Name))
                    result[i] = result[i] with { State = RepoState.Working };
        // The Claude login each CLI bills, on its card (M.ORCH-T606): its own login's name, else the global login's, by the
        // name each login's folder gives it (M.ORCH-T614) with the email for the tooltip.
        var globalLogin = SignIn?.Profile?.Email;
        var globalName = globalLogin is null ? null : LoginLook.For(Accounts.Dirs.ClaudeDir, globalLogin).Alias;
        var ownNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var onKey = false;
        try { onKey = BillingSwitch.Mode(out _) == Billing.BillingModes.Api; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        string? OwnOf(string session) => ownLogin.TryGetValue(session, out var dir) ? Accounts.Dirs.Of(dir)?.Email : null;
        string? LoginOf(string session) => LoginText(OwnOf(session) is { } own
            ? ownNames.TryGetValue(own, out var n) ? n : ownNames[own] = LoginLook.For(Accounts.Dirs.For(own).Directory, own).Alias
            : null, globalName, onKey);
        string? LoginEmailOf(string session) => OwnOf(session) ?? globalLogin;
        agentBoard = [.. agentBoard.Select(a => a with { Login = LoginOf(a.SessionId), LoginEmail = LoginEmailOf(a.SessionId), OwnLogin = OwnOf(a.SessionId) })];
        // Who's billed, and each CLI's own billing on its card (M.ORCH-T436); never the refresh's failure.
        Billing.BillingStatus? billing = null;
        try
        {
            billing = BillingSwitch.Status([.. result.SelectMany(r => r.Hosts)], now);
            var bySession = billing.Clis.ToDictionary(c => c.SessionId, c => Billing.BillingText.Of(c), StringComparer.Ordinal);
            agentBoard = [.. agentBoard.Select(a => bySession.TryGetValue(a.SessionId, out var b) ? a with { Billing = b } : a)];
            // Each CLI's Launcher tab, for its card's "Go to tab" (M.ORCH-T619).
            var hostBySession = billing.Clis.Where(c => c.Host is not null).GroupBy(c => c.SessionId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Host!, StringComparer.Ordinal);
            agentBoard = [.. agentBoard.Select(a => hostBySession.TryGetValue(a.SessionId, out var h) ? a with { Host = h } : a)];
            // Each Launcher tab's login, by the CLI running in it (M.ORCH-T606).
            var hostLogins = billing.Clis.Where(c => c.Host is not null).GroupBy(c => c.Host!.ProcessId)
                .ToDictionary(g => g.Key, g => (Name: LoginOf(g.First().SessionId), Email: LoginEmailOf(g.First().SessionId), Own: OwnOf(g.First().SessionId)));
            for (var i = 0; i < result.Count; i++)
                if (result[i].Hosts.Any(h => hostLogins.ContainsKey(h.ProcessId)))
                    result[i] = result[i] with { Hosts = [.. result[i].Hosts.Select(h => hostLogins.TryGetValue(h.ProcessId, out var l) ? h with { Login = l.Name, LoginEmail = l.Email, OwnLogin = l.Own } : h)] };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            warnings.Add($"billing: {ex.Message}");
        }

        var weekFrom = now.AddDays(-7);
        var providerUsage = new[] { (Providers.Claude, (IEnumerable<TranscriptSession>)allSessions) }
            .Concat(providerSessions.GroupBy(s => s.Provider).Select(g => (g.Key, (IEnumerable<TranscriptSession>)g)))
            .Select(p => new ProviderUsage(p.Item1,
                p.Item2.Aggregate(default(TokenUsage), (sum, s) => sum + s.UsageToday),
                p.Item2.Aggregate(default(TokenUsage), (sum, s) => sum + s.UsageSince(weekFrom)),
                [.. OtherProviders.Limits.Where(l => l.Provider == p.Item1 && l.ResetsUtc > now)]))
            .ToList();
        // The other providers' own limits, for their CLIs' hooks (M.ORCH-T5623), by the process writing the pace status.
        if (writing) providerLimits.Publish(Db, providerUsage, settings.ProviderCapPercent, now);

        // A database held past its busy timeout reads as empty: merged and saved, a year of history would be cut to the week.
        var historyRead = Db.TryLoadUsageHistory(out var storedHistory);
        // Each Claude day is kept per account, and a session billed elsewhere apart, and the reset day's tokens before the reset apart
        // from those after it, so the weekly bars count what the budget does.
        // Each folder's sign-in read once, not once a session: an account's .claude.json can run to megabytes.
        var folderAccounts = ownLogin.Values.Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(d => d, d => Accounts.Dirs.Of(d)?.Account, StringComparer.OrdinalIgnoreCase);
        var ownAccounts = ownLogin.Where(o => folderAccounts[o.Value] is not null)
            .ToDictionary(o => o.Key, o => folderAccounts[o.Value]!, StringComparer.Ordinal);
        string? AccountOf(TranscriptSession s, UsageEvent e) =>
            s.Provider != Providers.Claude ? null
            : s.SessionId is { } id && offSubscription.TryGetValue(id, out var auth) ? UsageHistory.BilledElsewhere + auth
            : s.SessionId is { } own && ownAccounts.TryGetValue(own, out var key) ? key
            : signIn?.AccountAt(e.AtUtc);
        var history = UsageHistory.Merge(storedHistory, UsageHistory.Observe(allSessions.Concat(providerSessions), Bucket, historyStartUtc, AccountOf, budget.WeekStartUtc),
            DateOnly.FromDateTime(startOfToday.AddDays(-HistoryDays)), DateOnly.FromDateTime(startOfToday));
        // Today's numbers grow every refresh; a few minutes' lag in the saved copy costs nothing.
        if (historyRead && now - historySavedUtc >= TimeSpan.FromMinutes(5) && !history.SequenceEqual(storedHistory))
        {
            historySavedUtc = now;
            try { Db.SaveUsageHistory(history); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        }

        var costsRead = Db.TryLoadTicketCosts(out var storedCosts);
        var costs = TicketCosts.Merge(storedCosts, TicketCosts.Observe(allSessions.Concat(providerSessions), Bucket), now,
            TicketCosts.Unticketed(allSessions.Concat(providerSessions)));
        if (costsRead && !costs.SequenceEqual(storedCosts))
        {
            try { Db.SaveTicketCosts(costs); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        }

        // The API key person's money (M.ORCH-T906): its sessions' spend, priced per model, kept per hour across restarts.
        Billing.ApiSpend? apiSpend = null;
        try
        {
            var ledger = apiLedger ??= new Billing.ApiSpendLedger(Path.Combine(Store.Directory, Billing.ApiSpendLedger.FileName));
            var onKeyPerson = ownLogin.Where(o => Billing.ApiKeyPerson.Is(Accounts.Dirs.Of(o.Value)?.Email)).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
            var observed = ledger.Observe(claudeSessions.Where(s => onKeyPerson.Contains(s.SessionId)), now);
            // Anthropic's own bill (M.ORCH-T953), when the daemon has read one with the Vault's Admin API key: folded in each time
            // a new read lands (or the read is dropped), so the ledger the pace gate sums holds it too; no network call here.
            var billPath = Path.Combine(Store.Directory, Billing.AnthropicCostReport.FileName);
            var billStamp = File.Exists(billPath) ? File.GetLastWriteTimeUtc(billPath) : DateTime.MinValue;
            var billed = false;
            if (billStamp != apiBillStamp)
            {
                apiBillStamp = billStamp;
                billed = ledger.Bill(billStamp == DateTime.MinValue ? null : Billing.AnthropicCostReport.Load(billPath), settings.ApiCreditSinceUtc);
            }
            if ((observed || billed) && writing) ledger.Save();
            apiSpend = ledger.Spend(settings.ApiCreditUsd, settings.ApiCreditSinceUtc, now, startOfTodayUtc);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { warnings.Add($"API key spend: {ex.Message}"); }

        // The Team plan's monthly API credit (M.ORCH-T5356): the roster's seats, less this cycle's billed spend.
        Billing.TeamApiCredit? teamCredit = null;
        try { teamCredit = Billing.TeamApiCredit.Of(MemberRoster.Load(Db), settings, apiLedger, now); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { warnings.Add($"Team API credit: {ex.Message}"); }

        // The daemon's last mesh doctor run (M.ORCH-T2710): each check that warns or fails, with its fix; only a file read here.
        warnings.AddRange(Mesh.MeshDoctor.SavedWarnings(Path.Combine(Store.Directory, Mesh.MeshDoctor.FileName), settings.MeshDoctorIntervalMinutes, now));

        return new Snapshot(now, result, warnings) { ApiSpend = apiSpend, TeamCredit = teamCredit, Budget = budget, Pace = pace, Utilization = utilization, WeeklyUtilization = weeklyUtilization, NoFiveHourWindow = noFiveHour, PlanHasNoFiveHourWindow = AccountPacer.HasNoFiveHourWindow(SignIn?.Profile?.Plan), ProviderUsage = providerUsage, Costs = new TicketCosts(costs), LinkedRepos = LinkedRepos(), History = history, Account = signIn?.Account, Requires = tickets.Requires, PartOf = tickets.PartOf, UnknownRepos = new HashSet<string>(tickets.Unknown, StringComparer.OrdinalIgnoreCase), Approved = tickets.Approved, Epics = tickets.Epics, Containers = tickets.Containers, Levels = tickets.Levels, Roles = tickets.Roles, OwnerWaiting = tickets.OwnerWaiting, AutoFiled = tickets.AutoFiled, Priorities = tickets.Priorities, GraphWeights = tickets.GraphWeights, Names = tickets.Names, Milestones = tickets.Milestones, MilestoneScopes = tickets.MilestoneScopes, Proposals = tickets.Proposals, Assignees = tickets.Assignees, Reservations = tickets.Reservations, Agents = agentBoard, Billing = billing, Accounts = accountPaces,
            // Each session's per-CLI login, and the global login's email: what the dashboard's tabs split it by (M.ORCH-T613).
            OwnLogins = ownLogin.Select(o => (Session: o.Key, Email: Accounts.Dirs.Of(o.Value)?.Email)).Where(o => o.Email is not null)
                .ToDictionary(o => o.Session, o => o.Email!, StringComparer.Ordinal),
            GlobalEmail = globalLogin,
            // The moves in flight (M.ORCH-T637): what locks a moving CLI's controls and tickets everywhere.
            Moves = new MoveLocks(Store).All(),
            // The tickets the last-resort cool-off aborted (M.ORCH-T786): first in the queue for the next round.
            Requeued = AgentAbort.Requeued(Store, now),
            // The host's branch tickets waiting on their pushed branch (M.ORCH-T1661): open, but not handed out again meanwhile.
            AwaitingBranch = BranchBuilds.AwaitingTickets(Store),
            // A ticket's Codex chat works it while it's open (M.ORCH-T5630).
            CodexChats = [.. OpenChats().Where(c => c.IsCodex)] };

        RepoStatus Repo(string name, string path, IReadOnlyList<MindAttic.Tickets.Log.Ticket> open)
        {
            var repoSessions = sessions[name].OrderByDescending(s => s.LastWriteUtc).ToList();
            var repoHosts = hostSessions[name].ToList();
            DateTime? last = repoSessions.Count > 0 ? repoSessions[0].LastWriteUtc : null;
            var usage = repoSessions.Aggregate(default(TokenUsage), (sum, s) => sum + s.UsageToday);
            return new RepoStatus(name, path, Classify(last, repoHosts.Count, now), repoHosts, repoSessions, open, last, usage);
        }
    }

    /// <summary>How far back the first run looks for limit hits: about as long as Claude Code keeps transcripts.</summary>
    public const int BackfillDays = 30;

    /// <summary>
    /// Folds limit hits in the transcripts into <c>limits.json</c>. The first run reads the last
    /// month once, so limits are learned from hits you already had rather than the next one.
    /// </summary>
    /// <summary>Keeps a week of Claude's 5-hour reports (with the local tokens behind each) in
    /// orchestrator.db's <c>usage_samples</c> and sizes the limit from how they moved; null until one window has moved enough.</summary>
    /// <remarks>Every account's samples are kept; only <paramref name="signIn"/>'s size its limit.</remarks>
    private long? ReportedLimitFrom(ReportedUsage? reported, IReadOnlyList<UsageEvent> events, DateTime now, SignInState? signIn, OrchestratorSettings settings)
    {
        var stamped = Db.TryUsageSamplesStamp(out var stamp);
        if (samples is null || stamped && stamp != samplesStamp)
        {
            // A database another process holds past the busy timeout isn't an empty week: keep what was read before and try
            // again next tick. Taken as empty, the running window's samples were gone for that tick (no 5-hour limit, so no
            // pace, M.ORCH-T245).
            if (!stamped || !Db.TryLoadUsageSamples(out var loaded)) return samplesEstimate;
            samples = [.. loaded.Concat(unsavedSamples.Where(u => loaded.All(s => s.AtUtc != u.AtUtc))).OrderBy(s => s.AtUtc)];
            samplesStamp = stamp;
        }
        var recorded = ReportedLimit.Record(samples, reported, events, now, signIn is null ? null : signIn.Contains);
        samplesEstimate = ReportedLimit.Estimate(signIn is null ? samples : [.. samples.Where(s => signIn.Contains(s.AtUtc))], settings);
        if (recorded)
        {
            unsavedSamples.Add(samples.Last(s => s.AtUtc == reported!.AtUtc));
            // Like every other save here, a held database mustn't fail the whole refresh (no rl-status.json that tick); the
            // sample stays in memory and goes out with the next one recorded.
            try
            {
                Db.AddUsageSamples(unsavedSamples, now - OrchestratorHistory.KeepSamples);
                unsavedSamples.Clear();
                if (Db.TryUsageSamplesStamp(out var saved)) samplesStamp = saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        }
        return samplesEstimate;
    }

    /// <summary>The latest reset of <paramref name="reading"/>'s windows that came after it was read and has passed by now; null when none has.</summary>
    internal static DateTime? ResetSinceReading(ReportedUsage? reading, DateTime now) =>
        new[] { reading?.FiveHour, reading?.Week }.Where(w => w is not null && w.ResetUtc > reading!.AtUtc && w.ResetUtc <= now)
            .Select(w => (DateTime?)w!.ResetUtc).Max();

    /// <summary>Whether a window <paramref name="snapshot"/> was worked out for has reset since it was taken: its pace, stop and
    /// room are the old window's.</summary>
    internal static bool ResetSince(Snapshot snapshot, DateTime now) =>
        new[] { snapshot.Pace?.ResetUtc, snapshot.Budget?.CurrentBlock?.EndUtc, snapshot.Budget?.WeekResetUtc, snapshot.Budget?.AtLimitUntilUtc }
            .Any(r => r is { } at && at > snapshot.TakenUtc && at <= now);

    /// <summary>
    /// <paramref name="reported"/>, or, when it has no 5-hour window still running (an idle tab restamping its last reply
    /// from a window that already reset, a report with no 5-hour part), the last one that had, while that window runs.
    /// Without a 5-hour window the budget had no limit to count against, so the pace went unpaced for that tick and
    /// rl-status.json was withdrawn: every call held at the pace went through at once (M.ORCH-T245, Oct 17 04:37-04:58Z,
    /// once a minute as an idle tab's statusline redrew). The samples' running window covers this too; this keeps the
    /// limit when they can't (not recorded yet, or unreadable).
    /// </summary>
    /// <summary>
    /// <paramref name="budget"/> with Claude's week at the stop line held until its reset (M.ORCH-T438). The hooks latch that
    /// stop the moment they see it; every open session's statusline restamps its own last, lower weekly percent each minute, and
    /// a report older than <see cref="ReportedUsage.MaxAge"/> drops out, so without the hold the daemon would lift the stop
    /// (and hand out tickets) while every tool call is still refused. Usage in a week never goes down.
    /// </summary>
    internal BudgetStatus HoldWeeklyStop(BudgetStatus budget, DateTime now)
    {
        // A held stop below the line as it is now (the weekly reserve lowered, M.ORCH-T609) lifts: the week has room again.
        if (weekStop is { } held && (held.ResetUtc <= now || held.Percent < budget.WeeklyStopPercent)) weekStop = null;
        if (budget.WeeklyStopped(now) && budget.WeeklyStop is { } seen &&
            (weekStop is null || seen.ResetUtc != weekStop.ResetUtc || seen.Percent >= weekStop.Percent))
            weekStop = seen;
        return weekStop is null ? budget : budget with { WeeklyStop = weekStop };
    }

    private ReportedUsage? KeepWindow(ReportedUsage? reported, DateTime now)
    {
        if (ReportedUsage.Usable(reported?.FiveHour, now) is not null)
        {
            lastReported = reported;
            return reported;
        }
        if (lastReported?.FiveHour is not { } kept || kept.ResetUtc <= now) return reported;
        return reported is null ? lastReported
            : new ReportedUsage(kept, reported.Week, lastReported.AtUtc) { WeekAtUtc = reported.WeekAt };
    }

    private LimitCalibration Calibrate(IReadOnlyList<TranscriptSession> sessions, IReadOnlyList<UsageEvent> events, DateTime historyStartUtc, DateTime now,
        IReadOnlyList<AccountSpan>? signIns = null)
    {
        // A wall is learned from the tokens of the account that hit it, not every account's in its window: one signed in to
        // for an hour of it would make the limit look bigger than it is (M.ORCH-T347).
        string? AccountAt(DateTime utc) => signIns?.LastOrDefault(s => utc >= s.From && (s.To is not { } to || utc < to))?.Account;
        IReadOnlyList<LimitObservation> Observe(IEnumerable<LimitHit> hits, IReadOnlyList<UsageEvent> evs, DateTime since) =>
            signIns is not { Count: > 1 } ? LimitCalibration.Observe(hits, evs, since)
            : [.. hits.GroupBy(h => AccountAt(h.AtUtc)).SelectMany(g => LimitCalibration.Observe(g,
                g.Key is null ? evs : [.. evs.Where(e => AccountAt(e.AtUtc) == g.Key)], since)).OrderBy(o => o.HitUtc)];
        var read = Store.TryLoadLimits(out var stored);
        // Unreadable right now (held, or caught mid-write): the hits last read stand in, or the learned limit would go for this
        // refresh, the pace with it, and rl-status.json would be withdrawn as M.ORCH-T245's was (M.ORCH-T346).
        if (read) lastLimits = stored;
        else stored = lastLimits ?? [];
        var observed = Observe(sessions.SelectMany(s => s.Hits), events, historyStartUtc);
        if (!Store.HasLimits)
        {
            var since = now.AddDays(-BackfillDays);
            var old = new TranscriptReader(options.ClaudeProjectsDir).Poll(since);
            List<UsageEvent> oldEvents = [.. old.SelectMany(s => s.Events).OrderBy(e => e.AtUtc)];
            observed = [.. observed, .. Observe(old.SelectMany(s => s.Hits), oldEvents, since)];
        }

        var merged = LimitCalibration.Merge(stored, observed, now);
        if (read && (!Store.HasLimits || !merged.SequenceEqual(stored)))
        {
            try { Store.SaveLimits(merged); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new LimitCalibration(merged);
    }

    /// <summary>Repos the last audit found sharing duplicated code; reread only when the audit file changes.</summary>
    private IReadOnlyDictionary<string, IReadOnlySet<string>> LinkedRepos()
    {
        var stamp = Store.WrittenUtc("audit") ?? default;
        if (stamp == auditStamp) return links;
        // Taken only once read: a failed read kept the map empty until the next audit, up to a day later (M.ORCH-T433).
        if (!new Audit.AuditRunner(options, Store).TryLatest(out var latest)) return links;
        auditStamp = stamp;
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in latest?.Duplicates ?? [])
        {
            var repos = group.Files.Select(f => f.Repo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var a in repos)
                foreach (var b in repos.Where(b => !b.Equals(a, StringComparison.OrdinalIgnoreCase)))
                    (map.TryGetValue(a, out var set) ? set : map[a] = new(StringComparer.OrdinalIgnoreCase)).Add(b);
        }
        return links = map.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    internal RepoState Classify(DateTime? lastActivityUtc, int hostCount, DateTime nowUtc) =>
        LoginScope.Classify(lastActivityUtc, hostCount, nowUtc, options.WorkingWindow, options.WaitingWindow);
}
