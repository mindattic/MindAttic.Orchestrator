using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>Why <c>orchestrator next</c> hands a CLI nothing, as a kind beside its text (M.ORCH-T5552).</summary>
public enum NextHold
{
    /// <summary>No open ticket there is approved: the repos ran dry, or what's left waits for approval.</summary>
    NoApprovedWork,
    /// <summary>What's left waits on other open tickets.</summary>
    Blocked,
    /// <summary>What's left is being worked, or was just claimed by another CLI.</summary>
    BeingWorked,
    /// <summary>What's left is for another machine, login or org.</summary>
    Elsewhere,
    /// <summary>What's left the CLI released itself, held back from it for now (<see cref="ReleasedTickets"/>).</summary>
    Released,
    /// <summary>The repos are set to be skipped, or at a cap you set.</summary>
    Skipped,
    /// <summary>The login's window, its pace, or its subagent allowance has no room.</summary>
    Pace,
    /// <summary>The machine is short of RAM or another resource a subagent needs.</summary>
    Ram,
    /// <summary>The disk is under its floor.</summary>
    Disk,
    /// <summary>Quiet hours.</summary>
    QuietHours,
    /// <summary>/allocate is paused in the settings.</summary>
    Paused,
    /// <summary>The CLI is moving to another login.</summary>
    Moving,
    /// <summary>It couldn't be told: the CLI is in no repo of the workspace, or the tickets couldn't be read or changed meanwhile.</summary>
    Unknown,
}

/// <summary>
/// What each CLI would be handed if it asked now (M.ORCH-T5552): <see cref="Allocate.Next"/> as its own <c>orchestrator next</c>
/// would run it, on its own login's pace, org and mesh pins, with nothing claimed. One instance answers for one pass over the CLIs,
/// planning each login once. <see cref="AllocateWaker"/> asks it.
/// </summary>
public sealed class CliWork(ContextCycler cycler, JsonStore store, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc, Snapshot? snapshot = null)
{
    /// <summary>What one CLI would be handed: the tickets' ids, or none, with why as <paramref name="Hold"/> and in words.</summary>
    public sealed record Answer(IReadOnlyList<string> Tickets, NextHold? Hold, string? Why);

    private readonly Dictionary<string, SchedulePlan> plans = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<QueueItem, bool>?> pins = new(StringComparer.OrdinalIgnoreCase);
    private OrgRouting? orgs;
    private IReadOnlyDictionary<int, string>? switched;
    private IReadOnlyDictionary<string, string>? own;

    /// <summary>Each CLI's newest session, by process id (<see cref="NewestSessions"/>).</summary>
    public IReadOnlyDictionary<int, SessionContext> Newest { get; init; } = NewestSessions(cycler);

    /// <summary>The CLIs /allocate is on in, and their repos.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>> Pilots { get; init; } = cycler.AllocateClis();

    /// <summary>When /allocate turned on in each of them: one still warming up (M.ORCH-T558) isn't offered what it can't have yet.</summary>
    public IReadOnlyDictionary<int, DateTime> Since { get; init; } = cycler.AllocateSince();

    /// <summary>The per-CLI logins, to find the account a CLI runs on (seam).</summary>
    internal AccountDirs Dirs { get; init; } = new();

    /// <summary>The session's <c>CLAUDE_CONFIG_DIR</c> when it runs on a login of its own (seam; <see cref="ContextCycler.OnOwnLogin"/>).</summary>
    internal Func<IReadOnlyDictionary<string, string>>? OwnLogins { get; init; }

    /// <summary>The orgs and the repos' orgs (seam; <see cref="OrgRouting.Load"/>).</summary>
    internal Func<OrgRouting>? Orgs { get; init; }

    /// <summary>What's pinned to another machine or login (seam; <see cref="MeshPins.ElsewhereFor"/>).</summary>
    internal Func<OrchestratorSettings, string?, Func<QueueItem, bool>?> PinnedElsewhere { get; init; } = (s, login) => MeshPins.ElsewhereFor(s, login);

    /// <summary>The repos CLI <paramref name="cli"/> may be given work from: its /allocate list when that's on, else the one repo it
    /// runs in. None when it runs in no repo of the workspace.</summary>
    public IReadOnlyList<string> ReposOf(int cli) =>
        Pilots.TryGetValue(cli, out var listed) && listed.Count > 0 ? listed
        : snapshot is not null && Newest.TryGetValue(cli, out var c) && Allocate.RepoFor(c.Cwd, snapshot) is { } here ? [here.Name] : [];

    /// <summary>What CLI <paramref name="cli"/> would be handed from <see cref="ReposOf"/> it.</summary>
    public Answer For(int cli) => For(cli, ReposOf(cli));

    /// <summary>What CLI <paramref name="cli"/> would be handed from <paramref name="repos"/> or, while they are
    /// dry, from the repo it would switch to (M.ORCH-T5658, <see cref="RepoSwitch"/>). <paramref name="configDir"/>: the login
    /// folder it was started on, for a CLI that has recorded no session yet (M.ORCH-T5553).</summary>
    public Answer For(int cli, IReadOnlyList<string> repos, string? configDir = null)
    {
        if (repos.Count == 0) return new([], NextHold.Unknown, "it runs in no repo of the workspace");
        var session = Newest.GetValueOrDefault(cli)?.SessionId;
        var (cliPlan, email) = PlanOf(cli, configDir);
        // Offered only its own org's tickets (M.ORCH-T753), as its next --claim would hand them out.
        orgs ??= Orgs?.Invoke() ?? OrgRouting.Load(store, settings, snapshot?.GlobalEmail);
        if (!pins.TryGetValue(email ?? "", out var pinned)) pins[email ?? ""] = pinned = PinnedElsewhere(settings, email);
        var (handed, why, hold) = Allocate.DryRun(cliPlan, settings, store, repos, nowUtc, cli, session, cycler.IsUnthrottled(cli), Pilots, Since, LoginOf, email, orgs, pinned,
            snapshot is null ? null : RepoSwitch.For(cli, repos, AsPilot(cli, repos), cycler, settings, snapshot, Newest, switched ??= cycler.SwitchClis()));
        return new([.. handed.Select(h => h.Item.Id)], hold, why);
    }

    /// <summary>The pilots with <paramref name="cli"/> among them: one with /allocate off is only asked about here by the Foreman,
    /// which turns it on for <paramref name="repos"/> before it prompts it.</summary>
    private IReadOnlyDictionary<int, IReadOnlyList<string>> AsPilot(int cli, IReadOnlyList<string> repos) =>
        Pilots.ContainsKey(cli) ? Pilots : new Dictionary<int, IReadOnlyList<string>>(Pilots) { [cli] = repos };

    /// <summary>The plan CLI <paramref name="cli"/> is held to, its own login's, and that login's email.</summary>
    public (SchedulePlan Plan, string? Email) PlanOf(int cli, string? configDir = null)
    {
        var session = Newest.GetValueOrDefault(cli)?.SessionId;
        // As its own `orchestrator next --claim` plans it (M.ORCH-T640): a CLI on a login of its own is held to that account's
        // pace and allowance, not the global login's, or the nudge fired every tick for a claim that was answered "no room".
        var cliPlan = plan;
        // Its login (M.ORCH-T668): a ticket assigned to a user is offered only to a CLI on theirs.
        var email = snapshot?.GlobalEmail;
        var dir = session is null ? configDir : Own.GetValueOrDefault(session);
        if (snapshot is not null && dir is { Length: > 0 } && Dirs.Of(dir) is { } login)
        {
            email = login.Email;
            if (!plans.TryGetValue(login.Email, out var forLogin))
            {
                var account = snapshot.Accounts.FirstOrDefault(a => a.Email.Equals(login.Email, StringComparison.OrdinalIgnoreCase));
                plans[login.Email] = forLogin = Scheduler.Plan(snapshot with { Budget = account?.Budget, Pace = account?.Pace, Utilization = account?.Utilization, Account = account?.Account },
                    settings, store.LoadAssignments());
            }
            cliPlan = forLogin;
        }
        return (cliPlan, email);
    }

    private IReadOnlyDictionary<string, string> Own => own ??= snapshot is null ? new Dictionary<string, string>() : OwnLogins?.Invoke() ?? cycler.OnOwnLogin();

    /// <summary>Each CLI's login, from its newest session, so only CLIs on the same login share its allowance (M.ORCH-T674).</summary>
    private string? LoginOf(int pid) => Newest.TryGetValue(pid, out var c) && Own.TryGetValue(c.SessionId, out var d)
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)) : null;

    /// <summary>Each CLI's newest session, by process id: the one whose state the context gate wrote last, its start included.</summary>
    public static Dictionary<int, SessionContext> NewestSessions(ContextCycler cycler) => cycler.Load().Where(c => c.Pid is not null).GroupBy(c => c.Pid!.Value)
        .ToDictionary(g => g.Key, g => g.MaxBy(c => (File.GetLastWriteTimeUtc(Path.Combine(cycler.Directory, c.SessionId + ".state.json")), c.TurnUtc))!);
}
