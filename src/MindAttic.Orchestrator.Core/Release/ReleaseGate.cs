using MindAttic.Orchestrator.Scheduling;

namespace MindAttic.Orchestrator.Release;

/// <summary>
/// The release gate's state (M.ORCH-T2751), the JsonStore record <see cref="StateName"/>: the candidate commit of each core app
/// and each gate step's status, reason and time. Deploy Latest offers the candidate only once every step passed. Step 1,
/// <see cref="GreenStep"/> (M.ORCH-T2752): each core app's main-line suite (<see cref="MainlineTests"/>) completed green on that
/// exact commit, skipping nothing, and the commit is on origin/main. Step 2, <see cref="BuildStep"/> (M.ORCH-T2753): a clean
/// Release build of every core app's solution at its candidate commit. Step 3, <see cref="SchemaStep"/> (M.ORCH-T2754): the mesh
/// and tickets schema checks pass against the shared databases. The daemon (<see cref="ReleaseGateRunner"/>) runs steps 2 and 3
/// once per candidate set (<see cref="RanFor"/>), and again only when asked (<see cref="RunRequested"/>).
/// </summary>
public sealed class ReleaseGate
{
    public const string StateName = "release-gate";

    /// <summary>Step 1: every core app's full suite green on its candidate commit.</summary>
    public const string GreenStep = "green";

    public const string Pass = "pass";
    public const string Fail = "fail";

    /// <summary>One core app's candidate: its green commit and when it went green.</summary>
    public sealed class AppCommit
    {
        public string Commit { get; set; } = "";
        public DateTime? GreenAt { get; set; }
    }

    /// <summary>A step's last outcome: <see cref="Pass"/> or <see cref="Fail"/>, why, and when (UTC).</summary>
    public sealed class StepState
    {
        public string Status { get; set; } = "";
        public string? Reason { get; set; }
        public DateTime At { get; set; }
    }

    /// <summary>The candidate set: each core app's commit; empty while step 1 fails.</summary>
    public Dictionary<string, AppCommit> Candidates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each step's last outcome, by step name.</summary>
    public Dictionary<string, StepState> Steps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The candidate set (<see cref="KeyOf"/>) the daemon last started steps 2 and 3 for; null when it hasn't for this one.</summary>
    public string? RanFor { get; set; }

    /// <summary>Set by <c>orchestrator release gate --run</c>: the daemon runs steps 2 and 3 again for the same candidate set.</summary>
    public bool RunRequested { get; set; }

    /// <summary>A candidate set's identity: each app and its commit, in a fixed order, case ignored.</summary>
    public static string KeyOf(IEnumerable<KeyValuePair<string, string>> commits) =>
        string.Join(",", commits.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => $"{c.Key}@{c.Value}".ToLowerInvariant()));

    /// <summary>This record's candidate set as <see cref="KeyOf"/> names it ("" when there's none).</summary>
    public string CandidateKey => KeyOf(Candidates.Select(c => KeyValuePair.Create(c.Key, c.Value.Commit)));

    /// <summary>What <see cref="Candidate"/> found: each app it could offer, and why each other one can't be.</summary>
    public sealed record Resolution(IReadOnlyList<(string App, string Commit, DateTime? GreenAt)> Greens, IReadOnlyList<string> Failures)
    {
        public bool Passed => Failures.Count == 0;
    }

    /// <summary>
    /// Each of <paramref name="apps"/>' green commit from the <c>mainline-tests</c> record <paramref name="suites"/>: the commit
    /// whose full suite completed with no failures and no skipped tests, which is also the last one tested (a red, untested or
    /// given-up head after it offers nothing), and which <paramref name="onOrigin"/>(app, commit) confirms is on origin/main
    /// (false: it isn't; null: couldn't tell). Every app that has none is a failure naming it.
    /// </summary>
    public static Resolution Candidate(IReadOnlyDictionary<string, MainlineTests.RepoState> suites, IEnumerable<string> apps, Func<string, string, bool?> onOrigin)
    {
        var greens = new List<(string, string, DateTime?)>();
        var failures = new List<string>();
        foreach (var app in apps)
        {
            var st = suites.FirstOrDefault(s => string.Equals(s.Key, app, StringComparison.OrdinalIgnoreCase)).Value;
            if (Why(app, st, onOrigin) is { } why) failures.Add(why);
            else greens.Add((app, st!.Green!, st.GreenAt));
        }
        return new Resolution(greens, failures);
    }

    private static string? Why(string app, MainlineTests.RepoState? st, Func<string, string, bool?> onOrigin)
    {
        if (st?.Tested is not { } tested) return $"{app}: the daemon hasn't tested its main line yet";
        if (!string.Equals(st.Green, tested, StringComparison.OrdinalIgnoreCase))
        {
            if (st.GaveUp) return $"{app}: its full suite at {Short(tested)} never completed (given up on)";
            return st.Green is null ? $"{app}: its full suite has never passed (last tested {Short(tested)})"
                : $"{app}: its full suite failed at {Short(tested)} (last green {Short(st.Green)})";
        }
        if (st.GreenSkipped > 0) return $"{app}: {st.GreenSkipped} test(s) skipped at {Short(tested)}";
        return onOrigin(app, tested) switch
        {
            true => null,
            false => $"{app}: {Short(tested)} isn't on origin/main",
            null => $"{app}: couldn't check {Short(tested)} against origin/main",
        };
    }

    /// <summary>Records step 1's outcome at <paramref name="nowUtc"/>. A candidate set that changed clears every later step: they
    /// were for other commits.</summary>
    public void Record(Resolution r, DateTime nowUtc)
    {
        var next = r.Passed ? r.Greens.ToDictionary(g => g.App, g => new AppCommit { Commit = g.Commit, GreenAt = g.GreenAt }, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, AppCommit>(StringComparer.OrdinalIgnoreCase);
        var same = next.Count == Candidates.Count && next.All(n => Candidates.TryGetValue(n.Key, out var c) && string.Equals(c.Commit, n.Value.Commit, StringComparison.OrdinalIgnoreCase));
        if (!same)
        {
            Steps.Clear();
            RanFor = null;
        }
        Candidates = next;
        Steps[GreenStep] = new StepState { Status = r.Passed ? Pass : Fail, Reason = r.Passed ? null : string.Join("; ", r.Failures), At = nowUtc };
    }

    /// <summary>Step 2 (M.ORCH-T2753): a clean Release build of every core app's solution at its candidate commit.</summary>
    public const string BuildStep = "build";

    /// <summary>
    /// Whether nothing would change if <paramref name="r"/> were recorded and the daemon has nothing to start: the same candidate
    /// set and step 1 outcome, and (with <paramref name="started"/>) steps 2 and 3 already started for it and not asked again.
    /// The daemon skips the write then.
    /// </summary>
    public bool Settled(Resolution r, bool started = true)
    {
        var key = r.Passed ? KeyOf(r.Greens.Select(g => KeyValuePair.Create(g.App, g.Commit))) : "";
        var reason = r.Passed ? null : string.Join("; ", r.Failures);
        return Steps.TryGetValue(GreenStep, out var green) && green.Status == (r.Passed ? Pass : Fail) && green.Reason == reason
            && CandidateKey == key && (!started || !r.Passed || RanFor == key && !RunRequested);
    }

    /// <summary>
    /// Steps 2 and 3's due candidate set, each app's commit, or null when none is: step 1 must have passed, and the set must be
    /// one the daemon hasn't started them for (or asked again). Taking it marks it started, so it runs once.
    /// </summary>
    public IReadOnlyDictionary<string, string>? TakeDue()
    {
        if (Candidates.Count == 0 || !Steps.TryGetValue(GreenStep, out var green) || green.Status != Pass) return null;
        var key = CandidateKey;
        if (RanFor == key && !RunRequested) return null;
        RanFor = key;
        RunRequested = false;
        return Candidates.ToDictionary(c => c.Key, c => c.Value.Commit, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Records <paramref name="step"/> for the candidate set <paramref name="ranFor"/> a run started with, unless the
    /// candidate changed while it ran: then its result is for other commits and nothing is recorded (false).</summary>
    public bool RecordRun(IReadOnlyDictionary<string, string> ranFor, string step, IEnumerable<string?> failures, DateTime nowUtc)
    {
        if (KeyOf(ranFor) != CandidateKey) return false;
        RecordStep(step, failures, nowUtc);
        return true;
    }

    /// <summary>Why one app's Release build fails step 2, or null when it built: its first errors, else the end of its output;
    /// a build stopped at its time limit, or one that couldn't start, says so.</summary>
    public static string? BuildFailure(string app, string commit, ProcessResult r, TimeSpan timeout)
    {
        if (r.TimedOut && !r.Exited) return $"{app} at {Short(commit)}: the Release build ran past {timeout.TotalMinutes:0} minutes and was stopped";
        if (r.ExitCode == 0) return null;
        var errors = MainlineTests.BuildErrors(r.Output + "\n" + r.Error);
        return $"{app} at {Short(commit)}: the Release build failed (exit {r.ExitCode})" + (errors.Length > 0 ? ": " + errors : "");
    }

    /// <summary>Step 3 (M.ORCH-T2754): the shared databases' schemas suit the candidate: <see cref="MeshSchemaCheck"/> and
    /// <see cref="TicketsSchemaCheck"/> both report nothing due.</summary>
    public const string SchemaStep = "schema";

    public const string MeshSchemaCheck = "orchestrator mesh schema --check";
    public const string TicketsSchemaCheck = "tickets db schema --check";

    /// <summary>The schema step's reason when the tickets CLI has no <c>db schema --check</c>.</summary>
    public const string TicketsCheckMissing = "tickets schema check missing";

    /// <summary>
    /// Why one schema check's run fails the step, or null when it passed. Both checks share one convention: exit 0 the schema is
    /// current and this login holds data rights only, 2 the owner step is due (the schema is behind or the login is db_owner),
    /// 3 the database didn't answer, 1 not configured here; anything else (a crash, a timeout as -1) is a failure too. A CLI
    /// that doesn't know the command at all is "missing" (<see cref="TicketsCheckMissing"/> for the tickets one).
    /// </summary>
    public static string? SchemaCheckFailure(string check, int exitCode, string? output)
    {
        if (exitCode == 0) return null;
        var text = OneLine(output);
        if (text.Contains("Unknown command", StringComparison.OrdinalIgnoreCase) || text.Contains("Unknown option", StringComparison.OrdinalIgnoreCase))
            return check == TicketsSchemaCheck ? TicketsCheckMissing : $"{check}: missing";
        var said = text.Length > 0 ? ": " + text : "";
        return exitCode switch
        {
            2 => $"{check}: owner step due{said}",
            3 => $"{check}: the shared database didn't answer{said}",
            1 => $"{check}: not configured here{said}",
            _ => $"{check}: exited {exitCode}{said}",
        };
    }

    /// <summary>Records step <paramref name="step"/> at <paramref name="nowUtc"/>: passed when <paramref name="failures"/> is
    /// empty (nulls are passes), else failed with every failure as its reason.</summary>
    public void RecordStep(string step, IEnumerable<string?> failures, DateTime nowUtc)
    {
        var why = failures.Where(f => f is { Length: > 0 }).ToList();
        Steps[step] = new StepState { Status = why.Count == 0 ? Pass : Fail, Reason = why.Count == 0 ? null : string.Join("; ", why), At = nowUtc };
    }

    private static string OneLine(string? output)
    {
        var text = string.Join(" ", (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return text.Length > 300 ? text[..297] + "..." : text;
    }

    /// <summary>How long ago <paramref name="at"/> was, briefly ("3h 12m", "2d 4h"); "unknown" without one.</summary>
    public static string Age(DateTime? at, DateTime nowUtc)
    {
        if (at is not { } when) return "unknown";
        var d = nowUtc - when;
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return d.TotalDays >= 1 ? $"{(int)d.TotalDays}d {d.Hours}h" : d.TotalHours >= 1 ? $"{(int)d.TotalHours}h {d.Minutes}m" : $"{(int)d.TotalMinutes}m";
    }

    private static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;
}
