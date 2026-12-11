using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Ui.Dashboard.Unattended;

/// <summary>Where a login stands for unattended work (M.ORCH-T3876), the first that holds in this order.</summary>
public enum UnattendedState
{
    /// <summary>Locked by hand or at its weekly cutoff; nothing runs until it's unlocked.</summary>
    Locked,
    /// <summary>Not signed in on this machine.</summary>
    Off,
    /// <summary>At or past its weekly cutoff; until its weekly reset.</summary>
    WeeklyCutoff,
    /// <summary>At or past its 5-hour cutoff; until the window resets.</summary>
    WaitingReset,
    /// <summary>Has room, but the memory guard holds new work.</summary>
    MemoryHold,
    /// <summary>A CLI of it is busy or a ticket is being worked on it.</summary>
    Working,
    /// <summary>Has room and nothing running.</summary>
    Idle,
}

/// <summary>One open CLI: its session, process, repo, login when known, whether /allocate is on in it (for which repos), and
/// the mesh machine it runs on (<see cref="Node"/>, null on this one; M.ORCH-T4306).</summary>
public sealed record UnattendedCli(string SessionId, int Pid, string Repo, string? Login, bool Allocate, IReadOnlyList<string> AllocateRepos, bool Idle,
    string? Node = null);

/// <summary>One login in the unattended slice: its state, the line saying it, when that lifts (<see cref="Until"/>, null when
/// nothing times it), its usage against its own cutoffs (reported, never changed here), the tickets worked on it and queued for
/// it, and its CLIs.</summary>
public sealed record UnattendedLogin(string Email, string Name, UnattendedState State, string Line, DateTime? Until,
    double? FiveHourUsed, int FiveHourCutoffPercent, double? WeeklyUsed, int WeeklyCutoffPercent, bool AllowedPastWeek,
    IReadOnlyList<string> Working, IReadOnlyList<string> Queued, IReadOnlyList<UnattendedCli> Clis)
{
    /// <summary>Its week's pace as the pacer worked it out, shown only (M.ORCH-T4796).</summary>
    public WeeklyPaceLine WeeklyPace { get; init; } = WeeklyPaceLine.None;
}

/// <summary>The unattended slice (M.ORCH-T3876): the master /allocate switch, whether pacing is on (the Pacing setting), the memory
/// guard's level (null before a reading), every login but the API key's, and the open CLIs no login is known for.</summary>
public sealed record UnattendedSlice(bool AllocateOn, bool Pacing, MemoryLevel? Memory, IReadOnlyList<UnattendedLogin> Logins, IReadOnlyList<UnattendedCli> Unplaced)
{
    public static UnattendedSlice Empty { get; } = new(true, true, null, [], []);
}

/// <summary>One login folder as the slice reads it: its email, its name and whether it's signed in.</summary>
public sealed record UnattendedLoginDir(string Email, string Name, bool SignedIn);

/// <summary>What one pass reads: the login folders, the roster's usage rows, the settings with each login's cutoffs, allowances
/// past its weekly cutoff and locks, the memory guard's state, the open CLIs with each session's login, and the ticket rows.</summary>
public sealed record UnattendedRead(IReadOnlyList<UnattendedLoginDir> Logins, IReadOnlyList<AccountRow> Rows, OrchestratorSettings Settings,
    IReadOnlyList<UsageCutoff> Cutoffs, IReadOnlyList<WeeklyAllowance> Allowances, IReadOnlyList<LoginLock> Locks, MemoryState? Memory,
    IReadOnlyList<CliRow> Clis, Func<string, string?> LoginOfSession, IReadOnlyList<TicketRow> Tickets)
{
    /// <summary>The other mesh machines' open CLIs, each naming its machine (<see cref="UnattendedPeers"/>); none outside a mesh.</summary>
    public IReadOnlyList<UnattendedCli> Peers { get; init; } = [];

    /// <summary>Each login's pace from the last snapshot the login cards read (<see cref="AccountPace"/>); none before one.</summary>
    public IReadOnlyList<AccountPace> Paces { get; init; } = [];
}

/// <summary>
/// Each login's unattended state (M.ORCH-T3876), published at unattended: working, waiting for its 5-hour reset (with the time),
/// at its weekly cutoff (until when), locked, off or held by the memory guard, with what is queued for it and /allocate on or
/// off per CLI. <see cref="Of"/> works it out from a <see cref="UnattendedRead"/>; the API key is never listed (ORCH-LAW-1).
/// While something listens (UiHost's slice adapter) the model reads again every <see cref="Every"/>.
/// </summary>
public sealed class UnattendedModel(Func<DateTime, UnattendedRead?> read) : IUiSliceSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, UnattendedModel> Owned = [];

    /// <summary><paramref name="model"/>'s one unattended model, read from its stores, its tabs' logins and the other mesh
    /// machines' CLIs (<see cref="UnattendedPeers"/>, which has it read again when theirs change); made on first use.</summary>
    public static UnattendedModel For(DashboardModel model) =>
        Owned.GetValue(model, m =>
        {
            UnattendedModel? made = null;
            var peers = new UnattendedPeers(m.Store, () => m.MeshFeed.Last, () => made?.Tick());
            return made = new(now => Read(m.Store, m.Aggregator.Options.WorkspaceRoot, m.Tabs.LoginOf, now) with { Peers = peers.Current(now), Paces = m.LoginsFeed.Last?.Snapshot is { } last ? LoginScope.Paces(last) : [] });
        });

    private readonly Lock gate = new();
    private UnattendedSlice current = UnattendedSlice.Empty;
    private Action? changed;
    private Timer? timer;

    /// <summary>How often a listened-to model reads again.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The clock (a test's fake one).</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>The slice as last worked out.</summary>
    public UnattendedSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Unattended;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after a pass changed the slice; the first listener starts the passes and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                timer ??= new Timer(_ => Tick(), null, TimeSpan.Zero, Every);
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                timer?.Dispose();
                timer = null;
            }
        }
    }

    /// <summary>One pass: reads and works out the slice, raising <see cref="Changed"/> when it differs. Never throws.</summary>
    public UnattendedSlice Tick()
    {
        try
        {
            var now = Clock();
            if (read(now) is { } r) Set(Of(r, now));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Unattended").Warning(ex, "The unattended state couldn't be read");
        }
        return Current;
    }

    private void Set(UnattendedSlice next)
    {
        var was = Interlocked.Exchange(ref current, next);
        if (Same(was, next)) return;
        changed?.Invoke();
    }

    private static bool Same(UnattendedSlice a, UnattendedSlice b) =>
        a.AllocateOn == b.AllocateOn && a.Pacing == b.Pacing && a.Memory == b.Memory && a.Logins.Count == b.Logins.Count && a.Unplaced.Count == b.Unplaced.Count &&
        a.Logins.Zip(b.Logins).All(p => p.First with { Working = [], Queued = [], Clis = [] } == p.Second with { Working = [], Queued = [], Clis = [] } &&
            p.First.Working.SequenceEqual(p.Second.Working) && p.First.Queued.SequenceEqual(p.Second.Queued) && p.First.Clis.SequenceEqual(p.Second.Clis, CliSame)) &&
        a.Unplaced.SequenceEqual(b.Unplaced, CliSame);

    internal static readonly IEqualityComparer<UnattendedCli> CliSame = EqualityComparer<UnattendedCli>.Create(
        (x, y) => x is not null && y is not null && x with { AllocateRepos = [] } == y with { AllocateRepos = [] } && x.AllocateRepos.SequenceEqual(y.AllocateRepos),
        x => HashCode.Combine(x.SessionId, x.Pid));

    /// <summary>The slice <paramref name="r"/> comes to at <paramref name="nowUtc"/>: each login (by name) in the first state that
    /// holds of locked, off, at its weekly cutoff, at its 5-hour cutoff, held by the memory guard, working and idle.</summary>
    public static UnattendedSlice Of(UnattendedRead r, DateTime nowUtc)
    {
        var clis = r.Clis.Select(c => new UnattendedCli(c.SessionId, c.Pid, c.Repo, AccountDirs.Normalize(r.LoginOfSession(c.SessionId)), c.Allocate, c.AllocateRepos, c.Idle))
            .Concat(r.Peers.Select(c => c with { Login = AccountDirs.Normalize(r.LoginOfSession(c.SessionId)) }))
            .OrderBy(c => c.Repo, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Node, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Pid).ToList();
        var open = r.Tickets.Where(t => string.Equals(t.Status, TicketRules.Open, StringComparison.OrdinalIgnoreCase)).ToList();
        var logins = new List<UnattendedLogin>();
        foreach (var dir in r.Logins.Where(l => !ApiKeyPerson.Is(l.Email)).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
        {
            var email = AccountDirs.Normalize(dir.Email) ?? dir.Email;
            var row = r.Rows.FirstOrDefault(x => string.Equals(AccountDirs.Normalize(x.Email), email, StringComparison.Ordinal));
            var allowed = WeeklyAllowances.For(r.Allowances, email, nowUtc) is not null;
            var weeklyCutoff = allowed ? 100 : UsageCutoffs.WeeklyFor(r.Cutoffs, email, r.Settings.WeeklyStopPercent);
            var fiveHourCutoff = UsageCutoffs.FiveHourFor(r.Cutoffs, email, r.Settings.PaceTargetPercent);
            var week = row?.WeekUsedAt(nowUtc);
            var five = row?.FiveHourUsedAt(nowUtc);
            var mine = clis.Where(c => c.Login == email).ToList();
            var working = Ids(open.Where(t => Same(t.Login, email)));
            var queued = Ids(open.Where(t => Same(t.Assignee, email) && t.Login is null));
            var (state, line, until) = LoginLocks.For(r.Locks, email) is { } locked
                ? (UnattendedState.Locked, $"Locked ({locked.Reason}) since {WeeklyAllowances.When(locked.SinceUtc)}", locked.Reason == LoginLocks.ReasonWeeklyCutoff ? row?.WeekResetAt(nowUtc) : null)
                : !dir.SignedIn ? (UnattendedState.Off, "Not signed in on this machine", (DateTime?)null)
                : week is { } w && w >= weeklyCutoff ? (UnattendedState.WeeklyCutoff, Until($"At its {weeklyCutoff}% weekly cutoff", row?.WeekResetAt(nowUtc)), row?.WeekResetAt(nowUtc))
                : five is { } f && f >= fiveHourCutoff ? (UnattendedState.WaitingReset, Resumes($"Waiting for its 5-hour reset ({fiveHourCutoff}% cutoff)", row?.FiveHourResetAt(nowUtc), r.Settings), row?.FiveHourResetAt(nowUtc))
                : r.Memory is { Level: > MemoryLevel.Ok } m ? (UnattendedState.MemoryHold, $"Held by the memory guard ({m.Key})", null)
                : working.Count > 0 || mine.Any(c => !c.Idle) ? (UnattendedState.Working, working.Count > 0 ? $"Working {string.Join(", ", working)}" : "Working", null)
                : (UnattendedState.Idle, queued.Count > 0 ? $"Idle, {queued.Count} queued" : "Idle", null);
            var pace = r.Paces.FirstOrDefault(p => AccountDirs.Normalize(p.Email) == email);
            logins.Add(new(email, dir.Name, state, line, until, five, fiveHourCutoff, week, weeklyCutoff, allowed, working, queued, mine)
            {
                WeeklyPace = pace is null ? WeeklyPaceLine.None : WeeklyPaceLine.Of(pace.Pace, pace.WeeklyUtilization, pace.NoFiveHourWindow, pace.PlanHasNoFiveHourWindow),
            });
        }
        var known = logins.Select(l => l.Email).ToHashSet(StringComparer.Ordinal);
        return new(r.Settings.Allocate, r.Settings.Pacing, r.Memory?.Level, logins, [.. clis.Where(c => c.Login is null || !known.Contains(c.Login))]);
    }

    /// <summary>The slice as <c>orchestrator unattended</c> prints it: the master switch and the memory guard, then a line per login
    /// (its state's line, its usage against its cutoffs or "no 5-hour window", what it works and what is queued), its week's pace
    /// (<see cref="WeeklyPaceLine.Text"/>, M.ORCH-T4798) and one per CLI under it, then the CLIs
    /// no login is known for. A CLI on another mesh machine names it.</summary>
    public static IReadOnlyList<string> Lines(UnattendedSlice slice)
    {
        var lines = new List<string>
        {
            $"/allocate: {(slice.AllocateOn ? "on" : "paused globally")} · pacing: {(slice.Pacing ? "on" : "off")} · memory guard: {slice.Memory?.ToString().ToLowerInvariant() ?? "no reading"}",
        };
        foreach (var l in slice.Logins)
        {
            lines.Add($"{l.Name} ({l.Email}): {l.Line} · " +
                (l.WeeklyPace.NoFiveHourWindow ? "no 5-hour window" : l.WeeklyPace.NoFiveHourReading ? "no 5-hour reading" : $"5-hour {Percent(l.FiveHourUsed)} of {l.FiveHourCutoffPercent}%") +
                $" · week {Percent(l.WeeklyUsed)} of " +
                $"{l.WeeklyCutoffPercent}%{(l.AllowedPastWeek ? " (allowed past it)" : "")}" +
                (l.Working.Count > 0 ? $" · working {string.Join(", ", l.Working)}" : "") +
                (l.Queued.Count > 0 ? $" · queued {string.Join(", ", l.Queued)}" : ""));
            lines.Add("  Week: " + l.WeeklyPace.Text);
            lines.AddRange(l.Clis.Select(c => "  " + CliLine(c)));
        }
        if (slice.Unplaced.Count > 0)
        {
            lines.Add("CLIs on no login known here:");
            lines.AddRange(slice.Unplaced.Select(c => "  " + CliLine(c)));
        }
        return lines;
    }

    private static string CliLine(UnattendedCli c) =>
        $"{c.Repo} (pid {c.Pid}{(c.Node is null ? "" : $" on {c.Node}")}): /allocate {(c.Allocate ? "on" + (c.AllocateRepos.Count > 0 ? $" for {string.Join(", ", c.AllocateRepos)}" : "") : "off")}, {(c.Idle ? "idle" : "busy")}";

    private static string Percent(double? p) => p is { } v ? $"{Math.Floor(v):0}%" : "unread";

    private static bool Same(string? a, string email) => AccountDirs.Normalize(a) == email;

    private static List<string> Ids(IEnumerable<TicketRow> rows) =>
        [.. rows.Select(t => t.Id.ToUpperInvariant()).Order(StringComparer.Ordinal)];

    private static string Until(string what, DateTime? whenUtc) => whenUtc is { } w ? $"{what} until {WeeklyAllowances.When(w)}" : what;

    /// <summary>When a login waiting for its 5-hour reset has its work resumed (M.ORCH-T3908): the reset plus the resume delay.</summary>
    private static DateTime? Resume(DateTime? resetUtc, OrchestratorSettings s) => resetUtc is { } r ? LimitWaker.ResumeUtc(r, s) : null;

    private static string Resumes(string what, DateTime? resetUtc, OrchestratorSettings s) =>
        Resume(resetUtc, s) is { } at ? $"{Until(what, resetUtc)}; work resumes at {WeeklyAllowances.When(at)}" : what;

    /// <summary>What the stores hold now: <paramref name="store"/>'s settings, cutoffs, allowances and locks, its database's usage
    /// rows and CLI roster, the login folders in <paramref name="dirs"/>, the shared memory guard's state, and the ticket rows of
    /// <paramref name="workspaceRoot"/>'s ticket cache. A session's login comes from <paramref name="loginOfSession"/>.</summary>
    public static UnattendedRead Read(JsonStore store, string? workspaceRoot, Func<string, string?>? loginOfSession, DateTime nowUtc,
        AccountDirs? dirs = null)
    {
        var settings = store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        dirs ??= new AccountDirs();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var p in MemberLookup.People(store.Db, dirs))
                if (AccountDirs.Normalize(p.Email) is { } e && !string.IsNullOrWhiteSpace(p.Name)) names[e] = p.Name!;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        var logins = dirs.All().Select(d => AccountDirs.Normalize(d.Email) ?? d.Email)
            .Distinct(StringComparer.Ordinal)
            .Select(e => new UnattendedLoginDir(e, names.GetValueOrDefault(e) ?? e.Split('@')[0], dirs.For(e).SignedIn)).ToList();
        IReadOnlyList<AccountRow> rows = [];
        try { rows = AccountRoster.Load(store.Db); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        var tickets = TicketCache.For(workspaceRoot);
        try { tickets.Refresh(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException) { }
        return new(logins, rows, settings, UsageCutoffs.Load(store), WeeklyAllowances.Active(store, nowUtc), LoginLocks.Load(store),
            MemoryGuard.Shared.Observe(settings, nowUtc), CliRoster.Read(store.Db)?.Clis ?? [], loginOfSession ?? (_ => null),
            [.. tickets.Snapshot.Rows.Values]);
    }
}
