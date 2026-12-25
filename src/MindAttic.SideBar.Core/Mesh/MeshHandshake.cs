namespace MindAttic.SideBar.Mesh;

/// <summary>
/// <c>orchestrator mesh handshake</c> (M.ORCH-T2755, part of M.ORCH-T2751's release gate): whether a node is up on the build it
/// should run, judged from what was observed of it. In order: its daemon answers (its <c>mesh_members</c> heartbeat is within
/// <c>MeshPeerStaleSeconds</c> of the database clock, and on this machine its daemon runs), its gateway answers <c>/health</c> over
/// its pinned certificate, it speaks this build's mesh protocol (<see cref="MeshClaims.Protocol"/>, 2) on a shared database at
/// schema <see cref="MeshUiState.SchemaVersion"/> (10), so the UI stream works with it (M.ORCH-T3031), its dashboard runs in an interactive desktop session (not session 0, where an SSH redeploy left it unseen,
/// M.ORCH-T2817), <c>mesh doctor</c> finds nothing failing for it, and its <c>mesh_builds</c> rows show the expected commit
/// for each app. <see cref="Wait"/> observes again until every step passes or the time is up.
/// </summary>
public static class MeshHandshake
{
    public const string DaemonStep = "daemon", ProtocolStep = "protocol", GatewayStep = "gateway", DashboardStep = "dashboard", DoctorStep = "doctor", BuildsStep = "builds";

    /// <summary>What was observed of a node. <see cref="HeartbeatUtc"/> is null when it has no <c>mesh_members</c> row, and
    /// <see cref="DbNowUtc"/> is the database clock it is judged against; <see cref="LocalDaemon"/> is set only for this machine.
    /// <see cref="Gateway"/> is null when no gateway is recorded for it. <see cref="Builds"/> are the node's own rows;
    /// <see cref="BuildsSchema"/> false when the shared database is older than <see cref="MeshBuilds.SchemaVersion"/>.
    /// <see cref="DatabaseProblem"/> says why the shared database couldn't be read, when it couldn't. <see cref="Dashboard"/> is whether its
    /// dashboard runs in an interactive session (this machine's processes, or its gateway's <c>/health</c>), null when unknown.
    /// <see cref="Protocol"/> is the mesh protocol its <c>mesh_members</c> row says it speaks (null without a row), and
    /// <see cref="UiSchema"/> whether the shared database is at <see cref="MeshUiState.SchemaVersion"/> or later (M.ORCH-T3031).</summary>
    public sealed record Facts(DateTime? HeartbeatUtc, DateTime DbNowUtc, bool? LocalDaemon, MeshDoctor.Health? Gateway,
        IReadOnlyList<MeshDoctor.Check> Doctor, bool BuildsSchema, IReadOnlyList<MeshBuilds.Row> Builds, string? DatabaseProblem = null, bool? Dashboard = null,
        int? Protocol = null, bool UiSchema = false);

    /// <summary>One step's result.</summary>
    public sealed record Step(string Name, bool Ok, string Detail);

    /// <summary>The last observation's steps, whether they all passed, whether the wait ran out, and how many observations it took.</summary>
    public sealed record Outcome(bool Ok, IReadOnlyList<Step> Steps, bool TimedOut, int Attempts)
    {
        public Step? FirstFailed => Steps.FirstOrDefault(s => !s.Ok);
    }

    /// <summary>The steps for <paramref name="node"/> from <paramref name="facts"/>, in order, each expected app's commit a full hash
    /// or a prefix of one.</summary>
    public static IReadOnlyList<Step> Evaluate(string node, Facts facts, IReadOnlyList<(string App, string Commit)> expected, int staleSeconds) =>
    [
        Daemon(node, facts, staleSeconds),
        Protocol(node, facts),
        Gateway(node, facts.Gateway),
        Dashboard(node, facts.Dashboard),
        Doctor(node, facts.Doctor),
        Builds(node, facts, expected),
    ];

    /// <summary>Of <c>mesh doctor</c>'s checks, those about <paramref name="machine"/>: on this machine every one but those about
    /// another member (ping, health, dns), so a peer that is down doesn't fail this one; for another node, the ones naming it and
    /// this machine's own links to the mesh (Tailscale, the mesh database or the hub).</summary>
    public static IReadOnlyList<MeshDoctor.Check> DoctorChecksFor(IEnumerable<MeshDoctor.Check> checks, string machine, bool here) =>
        here ? [.. checks.Where(c => !PerMember.Any(p => c.Name.StartsWith(p, StringComparison.Ordinal)))]
        : [.. checks.Where(c => c.Name is "tailscale" or "mesh" or "members" or "db mesh" or "hub" or "hub schema" || c.Name.EndsWith(" " + machine, StringComparison.OrdinalIgnoreCase))];

    private static readonly string[] PerMember = ["ping ", "path ", "health ", "dns "];

    /// <summary>Observes and evaluates until every step passes, or until <paramref name="timeout"/> has gone by, when the last
    /// observation's steps say what still fails. A zero timeout observes once.</summary>
    public static Outcome Wait(Func<IReadOnlyList<Step>> observe, TimeSpan timeout, TimeSpan poll, Func<DateTime> now, Action<TimeSpan> sleep)
    {
        var until = now() + timeout;
        for (var attempts = 1; ; attempts++)
        {
            var steps = observe();
            if (steps.All(s => s.Ok)) return new(true, steps, false, attempts);
            var left = until - now();
            if (left <= TimeSpan.Zero) return new(false, steps, true, attempts);
            sleep(left < poll ? left : poll);
        }
    }

    private static Step Daemon(string node, Facts f, int staleSeconds)
    {
        if (f.DatabaseProblem is { } problem) return new(DaemonStep, false, "Couldn't read mesh_members: " + problem);
        if (f.LocalDaemon == false) return new(DaemonStep, false, "No Orchestrator daemon runs on this machine (start the dashboard or orchestrator daemon).");
        if (f.HeartbeatUtc is not { } seen) return new(DaemonStep, false, $"{node} isn't in mesh_members.");
        var ago = (f.DbNowUtc - seen).TotalSeconds;
        return MeshCompat.IsStale(seen, f.DbNowUtc, staleSeconds)
            ? new(DaemonStep, false, $"{node}'s daemon last wrote its heartbeat {ago:0}s ago (over MeshPeerStaleSeconds, {staleSeconds}s).")
            : new(DaemonStep, true, $"Heartbeat {Math.Max(0, ago):0}s ago.");
    }

    private static Step Protocol(string node, Facts f)
    {
        if (f.DatabaseProblem is { } problem) return new(ProtocolStep, false, "Couldn't read mesh_members: " + problem);
        if (f.Protocol is not { } speaks) return new(ProtocolStep, false, $"{node} hasn't recorded the mesh protocol it speaks in mesh_members.");
        if (speaks != MeshClaims.Protocol)
            return new(ProtocolStep, false, $"{node} speaks mesh protocol {speaks}, not {MeshClaims.Protocol} (the shared UI stream, M.ORCH-T3031): "
                + (speaks < MeshClaims.Protocol ? "update it." : "this machine's build is older; update it."));
        if (!f.UiSchema)
            return new(ProtocolStep, false, $"Schema v{MeshUiState.SchemaVersion} needed: the shared database has no mesh_ui_state yet (orchestrator mesh schema --check says whether the owner step is due).");
        return new(ProtocolStep, true, $"Mesh protocol {speaks}, shared database at schema v{MeshUiState.SchemaVersion} or later.");
    }

    private static Step Gateway(string node, MeshDoctor.Health? health) =>
        health is null ? new(GatewayStep, false, $"No gateway is recorded for {node} in mesh_members (orchestrator mesh serve there).")
        : health.PinRefused ? new(GatewayStep, false, "The gateway's certificate isn't the one pinned in mesh_members: " + health.Detail)
        : !health.Ok ? new(GatewayStep, false, "The gateway didn't answer: " + health.Detail)
        : new(GatewayStep, true, health.Detail);

    private static Step Dashboard(string node, bool? interactive) => interactive switch
    {
        true => new(DashboardStep, true, "Runs in an interactive desktop session."),
        false => new(DashboardStep, false, $"{node}'s dashboard isn't running in an interactive desktop session (down, or started unseen in session 0 over SSH): run.ps1 -Redeploy there starts it in the signed-in user's session."),
        null => new(DashboardStep, false, $"Can't tell whether {node}'s dashboard runs in an interactive session: its gateway didn't say (down, or a build from before M.ORCH-T2817)."),
    };

    private static Step Doctor(string node, IReadOnlyList<MeshDoctor.Check> checks)
    {
        if (checks.FirstOrDefault(c => c.Verdict == MeshDoctor.Verdict.Fail) is { } failed)
            return new(DoctorStep, false, $"mesh doctor fails {failed.Name}: {failed.Detail}");
        var warns = checks.Count(c => c.Verdict == MeshDoctor.Verdict.Warn);
        return new(DoctorStep, true, $"{checks.Count} check(s) for {node} pass" + (warns > 0 ? $", {warns} with a warning" : "") + ".");
    }

    private static Step Builds(string node, Facts f, IReadOnlyList<(string App, string Commit)> expected)
    {
        if (f.DatabaseProblem is { } problem) return new(BuildsStep, false, "Couldn't read mesh_builds: " + problem);
        if (!f.BuildsSchema)
            return new(BuildsStep, false, $"Schema v{MeshBuilds.SchemaVersion} needed: the shared database has no mesh_builds yet (orchestrator mesh schema --check says whether the owner step is due).");
        var seen = new List<string>();
        foreach (var (app, commit) in expected)
        {
            var row = f.Builds.FirstOrDefault(r => string.Equals(MeshBuildReport.CoreApp(r.App), MeshBuildReport.CoreApp(app), StringComparison.OrdinalIgnoreCase));
            if (row is null) return new(BuildsStep, false, $"{node} hasn't reported a build of {app}.");
            if (!row.Commit.StartsWith(commit, StringComparison.OrdinalIgnoreCase))
                return new(BuildsStep, false, $"{node} runs {app} at {Short(row.Commit)}, not {Short(commit)}.");
            if (row.Dirty) return new(BuildsStep, false, $"{node}'s {app} at {Short(row.Commit)} was built from a dirty tree.");
            seen.Add($"{app} {Short(row.Commit)}" + (row.VersionLabel is { } l ? $" {l}" : ""));
        }
        return new(BuildsStep, true, string.Join(", ", seen) + ".");
    }

    private static string Short(string commit) => commit[..Math.Min(7, commit.Length)];
}
