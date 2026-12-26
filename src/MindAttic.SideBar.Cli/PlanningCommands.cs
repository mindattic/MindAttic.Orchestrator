using System.ComponentModel;
using MindAttic.SideBar;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>Which CLIs have /allocate on, and what each would hand its subagents next, without claiming anything.</summary>
internal sealed class DryRunCommand : Command
{
    public override int Execute(CommandContext context)
    {
        var (_, store, snapshot, plan) = Ctx.Load();
        var cycler = new MindAttic.SideBar.Sessions.ContextCycler();
        var clis = cycler.AllocateClis();
        if (clis.Count == 0) { AnsiConsole.MarkupLine("[grey]/allocate is off in every CLI; type /allocate (optionally -repo=A,B) in the CLI that should work the tickets.[/]"); return 0; }
        var since = cycler.AllocateSince();
        var own = cycler.OnOwnLogin();
        var orgs = MindAttic.SideBar.Sessions.OrgRouting.Load(store, store.LoadSettings(), snapshot.GlobalEmail);
        var dirs = new MindAttic.SideBar.Sessions.AccountDirs();
        foreach (var (pid, allocRepos) in clis)
        {
            // /crossrepo bounds what the /allocate list widens to (M.ORCH-T1258).
            var repos = cycler.CrossRepoOf(pid) is { } crossList ? Allocate.WithinCrossRepo(allocRepos, crossList, null, snapshot) : allocRepos;
            AnsiConsole.MarkupLine($"/allocate is on in CLI {pid} for {Markup.Escape(string.Join(", ", repos))}:");
            var self = cycler.LatestSessionOf(pid);
            // Its login (M.ORCH-T668): a ticket assigned to a user goes only to a CLI on theirs.
            var login = (self is not null && own.TryGetValue(self, out var dir) ? dirs.Of(dir)?.Email : null) ?? snapshot.GlobalEmail;
            var (handed, why, switchedTo) = Allocate.NextOrSwitch(plan, store.LoadSettings(), store, repos, null, claim: false, DateTime.UtcNow,
                RepoSwitch.For(pid, repos, clis, cycler, store.LoadSettings(), snapshot), self: self,
                // Each CLI's login (M.ORCH-T2246): without it every login's claims counted against this one's allowance, as `next` never does.
                cli: pid, pilots: clis, onSince: since, loginOf: cycler.LoginOfCli(), login: login, orgs: orgs);
            if (switchedTo is not null) AnsiConsole.MarkupLine($"  switched: {Markup.Escape(string.Join(", ", repos))} has nothing for it now, so it would work {Markup.Escape(switchedTo)}");
            foreach (var h in handed) AnsiConsole.MarkupLine($"  next: {Markup.Escape(h.Item.Id)} in {Markup.Escape(h.Item.Repo)}" +
                (h.Model is { } m ? $" on {m.Model}" : "") + $": {Markup.Escape(h.Item.Ticket.Summary)}");
            if (why is not null) AnsiConsole.MarkupLine($"  [grey]{Markup.Escape(why)}[/]");
        }
        AnsiConsole.MarkupLine("[grey]Each CLI hands these to its own subagents (orchestrator next --claim). Nothing was claimed.[/]");
        return 0;
    }
}

/// <summary>The next tickets a CLI running /allocate hands to its subagents: each with its repo checkout and full prompt when
/// claimed (M.ORCH-T1122: worked on main there, never a worktree).</summary>
internal sealed class NextCommand : Command<NextCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--repos <REPOS>")]
        [Description("Repos to take tickets from, comma-separated (also --repo), wildcards allowed (\"GTFO.*\"); \"*\" for every repo. Default: the repo of the current folder, or every child repo at the workspace root.")]
        public string? Repos { get; init; }

        [CommandOption("--repo <REPOS>")]
        public string? Repo { get; init; }

        [CommandOption("--count <N>")]
        [Description("How many to hand out (default: as many as the pace's subagent allowance has room for).")]
        public int? Count { get; init; }

        [CommandOption("--claim")]
        [Description("Claim them: record each as assigned (worked in its repo's own checkout on main) and print the subagent's prompt.")]
        public bool Claim { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        // The calling CLI, as the pace gate finds it: MINDATTIC_CLI_PID, else the claude.exe this runs under (M.ORCH-T195).
        var cli = int.TryParse(Environment.GetEnvironmentVariable("MINDATTIC_CLI_PID"), out var envPid) && envPid > 0 ? envPid
            : MindAttic.SideBar.Sessions.ProcessTree.ClaudeAncestor(Environment.ProcessId);
        // Planned on the account that CLI itself runs on, not the global or latest login (M.ORCH-T673).
        var (_, store, snapshot, plan) = Ctx.Load(cli);
        IReadOnlyList<string> repos = (settings.Repos ?? settings.Repo) is { } list
            ? [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]
            : Allocate.DefaultRepos(Environment.CurrentDirectory, snapshot);
        if (repos.Count == 0) { Console.Error.WriteLine("No repo here; name them with --repos A,B (or \"*\")."); return 1; }
        // A name that matches no repo is said as one, not read as a repo that ran dry with a bug hunt offered (M.ORCH-T728).
        if (Allocate.Unmatched(repos, snapshot) is { Count: > 0 } unknown)
        {
            Console.Error.WriteLine($"No repo named {string.Join(", ", unknown)} in the workspace.");
            if (unknown.Count == repos.Count) return 1;
            repos = [.. repos.Except(unknown)];
        }
        var cycler = new MindAttic.SideBar.Sessions.ContextCycler();
        // /crossrepo bounds what /allocate's -repo= (or --repos) may widen to (M.ORCH-T1258).
        if (cli is { } crossPid && cycler.CrossRepoOf(crossPid) is { } crossList)
        {
            var narrowed = Allocate.WithinCrossRepo(repos, crossList, Allocate.RepoFor(Environment.CurrentDirectory, snapshot)?.Name, snapshot);
            if (narrowed.Count == 0) { Console.WriteLine($"Nothing handed out: none of {string.Join(", ", repos)} is in this CLI's /crossrepo list ({string.Join(", ", crossList)})."); return 0; }
            repos = narrowed;
        }
        var unthrottled = cli is { } pid && cycler.IsUnthrottled(pid);
        // What the calling CLI filed itself isn't held from its own subagents; what anyone else (its subagents included) filed
        // and is fixing is (M.ORCH-T255).
        var self = cli is { } me ? cycler.LatestSessionOf(me) : null;
        var orchestratorSettings = store.LoadSettings();
        var dirs = new MindAttic.SideBar.Sessions.AccountDirs();
        // The calling CLI's login (M.ORCH-T668), as its plan was made (M.ORCH-T673): its recorded per-CLI login, else this process's
        // CLAUDE_CONFIG_DIR's, else the global login's. A ticket assigned to a user is handed only to a CLI on theirs.
        var own = Ctx.CurrentLogin is { } seam ? seam() : Ctx.LoginOfCli(cli) ?? dirs.Current();
        var login = own?.Email ?? snapshot.GlobalEmail;
        IReadOnlyList<Allocate.Handout> all;
        string? why, switchedTo;
        var pilots = cycler.AllocateClis();
        try
        {
            // M.ORCH-T5657: an /allocate CLI whose own repo is dry is handed another repo's approved tickets.
            (all, why, switchedTo) = Allocate.NextOrSwitch(plan, orchestratorSettings, store, repos, settings.Count, settings.Claim, DateTime.UtcNow,
                cli is { } asking ? RepoSwitch.For(asking, repos, pilots, cycler, orchestratorSettings, snapshot) : null,
                unthrottled: unthrottled, self: self,
                cli: cli, pilots: pilots, onSince: cycler.AllocateSince(), loginOf: cycler.LoginOfCli(),
                login: login,
                orgs: MindAttic.SideBar.Sessions.OrgRouting.Load(store, orchestratorSettings, snapshot.GlobalEmail),
                // M.ORCH-T1676: each claimed ticket gets its own scratch dir, in the resource ledger, named in its prompt as ORCH_SCRATCH.
                scratchFor: item => MindAttic.SideBar.Activity.TicketScratch.Prepare(
                    new MindAttic.SideBar.Activity.ResourceLedger(store.Db), orchestratorSettings, item.Id, DateTime.UtcNow),
                // M.ORCH-T2565: in a mesh, each claim is also granted in the shared database, so no other machine's CLI takes it.
                meshClaim: settings.Claim ? MindAttic.SideBar.Mesh.MeshLeases.ClaimFor(orchestratorSettings, cli, self, login) : null,
                // M.ORCH-T2624: what's pinned to another machine or login isn't offered here.
                meshPinnedElsewhere: MindAttic.SideBar.Mesh.MeshPins.ElsewhereFor(orchestratorSettings, login),
                // M.ORCH-T3142: held here, the answer names the peers with room.
                meshPeers: MindAttic.SideBar.Mesh.MeshResources.PeersFor(orchestratorSettings),
                // M.ORCH-T3775: each ready leaf is placed on the mesh node with headroom within this login's share there.
                meshCapacity: MindAttic.SideBar.Mesh.NodeCapacity.PeersFor(orchestratorSettings,
                    snapshot.Accounts.FirstOrDefault(a => a.Email.Equals(login, StringComparison.OrdinalIgnoreCase))?.Cluster));
        }
        catch (IOException ex) when (ex.Message.Contains("stayed busy", StringComparison.Ordinal))
        {
            // M.ORCH-T1617: the database stayed busy past every retry; report it (nothing was claimed) so /allocate asks again.
            Console.WriteLine($"Nothing handed out: the orchestrator's database is busy right now ({ex.Message}) - nothing was claimed; ask again shortly.");
            return 0;
        }
        // Never starting with "===", which the context gate counts as a ticket.
        if (switchedTo is not null)
            Console.WriteLine($"switched: {string.Join(", ", repos)} has nothing for this CLI now, so {(settings.Claim ? "it works" : "it would work")} {switchedTo} " +
                "until that runs dry or its own repo has work again (keep asking for its own repo; settings --allocate-switch-repos false stops this).");
        foreach (var d in all.Where(h => h.DelegatedTo is not null))
            Console.WriteLine($"=== {d.Item.Id} ({d.Item.Repo}) {d.Delegated}. A tab opened on {d.DelegatedTo!.Label} works it: it isn't this CLI's to start.");
        var handed = all.Where(h => h.DelegatedTo is null).ToList();
        // M.ORCH-T2569: each claimed ticket's checkout is brought up to date with origin before its work starts, whichever
        // machine it's worked on (never discarding local work).
        if (settings.Claim)
            foreach (var dir in handed.Where(h => h.Branch is null && h.Directory is not null).Select(h => h.Directory!).Distinct(StringComparer.OrdinalIgnoreCase))
                Console.WriteLine("sync: " + MindAttic.SideBar.Mesh.MeshLeases.SyncCheckout(dir));
        foreach (var h in handed)
        {
            // M.ORCH-T1457: the ticket's friendly name (M.TIX-T313) when it has one, after the "=== ID (" the context gate reads.
            var named = string.IsNullOrWhiteSpace(h.Item.Name) ? "" : $" · {h.Item.Name}";
            Console.WriteLine($"=== {h.Item.Id} ({h.Item.Repo}, {h.Item.Ticket.Type}){named}: {h.Item.Ticket.Summary}");
            // M.ORCH-T563: the model /allocate starts this ticket's subagent on (the Agent tool's model).
            if (h.Model is { } model) Console.WriteLine(ModelChoice.Line(model));
            // M.ORCH-T1746: the role it's worked as (its role: label, else implementer).
            if (h.Role is not null) Console.WriteLine($"role: {h.Role}");
            // M.ORCH-T1633: on the remote host with branch builds on, its own work branch in a worktree of its own.
            if (h.Directory is not null && h.Branch is not null) Console.WriteLine($"worktree: {h.Directory} (on {h.Branch}, its own; pushed to origin/{h.Branch}, never main)");
            else if (h.Directory is not null) Console.WriteLine($"checkout: {h.Directory} (on main, shared with this repo's other agents)");
            if (h.Scratch is not null) Console.WriteLine($"scratch: {h.Scratch} ({MindAttic.SideBar.Activity.TicketScratch.EnvVar}, its own)");
            if (h.Prompt is not null) Console.WriteLine("prompt:\n" + h.Prompt + "\n");
        }
        if (why is not null) Console.WriteLine($"Nothing handed out: {why}.");
        // M.ORCH-T529: a CLI held two claims unstarted to avoid merge conflicts while the window went under its target.
        else if (settings.Claim && handed.Count > 0) Console.WriteLine(Allocate.StartAllLine(handed.Count));
        return 0;
    }
}

/// <summary>A Sonnet ticket's one Opus review of its diff before it lands (M.ORCH-T563), run from the ticket's repo checkout; or,
/// given a commit or <c>--by</c>, a review by the other vendor (M.ORCH-T5636, <see cref="CrossReview"/>).</summary>
internal sealed class ReviewCommand : AsyncCommand<ReviewCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TICKET|COMMIT>")]
        public string Ticket { get; init; } = "";

        [CommandOption("--by <codex|claude>")]
        [Description("Have this vendor review the ticket's commits, landed or not, noting the result on the ticket and filing each finding under it as a proposed fix. A commit is always reviewed so, by the vendor that didn't write it unless this names one.")]
        public string? By { get; init; }

        [CommandOption("--model <ID>")]
        [Description("The model a --by or commit review runs on. Default: the vendor's own.")]
        public string? Model { get; init; }

        [CommandOption("--dry-run")]
        [Description("Only say whether the diff gets its review, and why.")]
        public bool DryRun { get; init; }

        [CommandOption("--force")]
        [Description("Review it whatever its size or model, even a second time.")]
        public bool Force { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var root = OrchestratorOptions.Load(store).WorkspaceRoot;
        if (settings.By is not null || CrossReview.CommitIn(Environment.CurrentDirectory, settings.Ticket) is not null) return await CrossAsync(store, root, settings);
        if (settings.Model is not null) { Console.Error.WriteLine("--model goes with --by or a commit."); return 1; }
        var id = Ctx.Id(settings.Ticket);
        MindAttic.SideBar.Tickets.TicketQueue.Found? found = null;
        // The review needs only the diff; a ticket database that's locked or unreachable costs it the ticket's type and summary,
        // not the review itself (M.ORCH-T4547).
        try
        {
            using var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(root);
            found = MindAttic.SideBar.Tickets.TicketQueue.Find(db, root, id);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Couldn't read {id} from the ticket database ({ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}); reviewing without its summary.");
        }
        var outcome = DiffReview.Review(store, store.LoadSettings(), Environment.CurrentDirectory, id, found?.Ticket, found?.Repo,
            settings.Force, settings.DryRun, DateTime.UtcNow);
        Console.WriteLine(outcome.Text);
        return 0;
    }

    /// <summary>The other vendor's review of a commit here or of a ticket's commits, recorded on the ticket: the one named, else the one
    /// the commit's own subject ends in.</summary>
    private static async Task<int> CrossAsync(JsonStore store, string root, Settings settings)
    {
        string? by = null;
        if (settings.By is { } named)
        {
            by = new[] { Providers.Codex, Providers.Claude }.FirstOrDefault(v => v.Equals(named.Trim(), StringComparison.OrdinalIgnoreCase));
            if (by is null) { Console.Error.WriteLine($"--by is codex or claude, not \"{named}\"."); return 1; }
        }
        var directory = Environment.CurrentDirectory;
        var commit = CrossReview.CommitIn(directory, settings.Ticket);
        var id = commit is null ? Ctx.Id(settings.Ticket)
            : CrossReview.TicketOf(CrossReview.MessagesOf(directory, [commit]));
        using var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(root);
        var found = id is null || db is null ? null : MindAttic.SideBar.Tickets.TicketQueue.Find(db, root, id);
        if (commit is null)
        {
            if (found is null) { Console.Error.WriteLine($"No ticket {id}."); return 1; }
            var checkout = Path.Combine(root, found.Repo);
            if (Directory.Exists(checkout)) directory = checkout;
        }
        IReadOnlyList<string> commits = commit is null ? CrossReview.CommitsOf(directory, id!) : [commit];
        if (commits.Count == 0) { Console.Error.WriteLine($"No commits name {id} in {directory}."); return 1; }
        if (settings.DryRun)
        {
            by ??= CrossReview.Reviewer(CrossReview.AuthorOf(CrossReview.MessagesOf(directory, commits)));
            Console.WriteLine($"{by} would review {commits.Count} commit{(commits.Count == 1 ? "" : "s")} (not run: --dry-run).");
            return 0;
        }
        var review = await CrossReview.ReviewAsync(directory, commits, by, settings.Model, store.LoadSettings());
        if (!review.Ok) { Console.Error.WriteLine($"No review: {review.Error}."); return 1; }
        Console.WriteLine(CrossReviews.Said(review));
        if (found is null) Console.WriteLine("\nNot recorded: no ticket is named for it.");
        else if (CrossReviews.Record(db!, found.Repo, found.Ticket.Id, review) is { Count: > 0 } filed)
            Console.WriteLine($"\nFiled under {found.Ticket.Id}, waiting for approval: {string.Join(", ", filed)}.");
        else Console.WriteLine($"\nNoted on {found.Ticket.Id}.");
        return 0;
    }
}

internal static class TokenText
{
    /// <summary>The most tokens that can be typed: a quadrillion, far past any limit, with room for thousands of them summed.</summary>
    public const double MaxTokens = 1e15;

    /// <summary>20000000, 20M, 1.5B, 500k.</summary>
    public static bool TryParse(string text, out long value)
    {
        value = 0;
        var t = text.Trim().Replace(",", "").Replace("_", "");
        if (t.Length == 0) return false;
        var scale = char.ToUpperInvariant(t[^1]) switch { 'K' => 1e3, 'M' => 1e6, 'B' => 1e9, _ => 1 };
        if (scale != 1) t = t[..^1];
        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n) || n < 0) return false;
        // Under one token would round to 0, which clears a budget or releases a reservation; only a plain 0 means that.
        if (n * scale is > 0 and < 1) return false;
        // Past a quadrillion is a typo, not a budget: it was taken as long.MaxValue, and two such reservations overflowed the
        // scheduler's sum of them, so every plan threw (M.ORCH-T458).
        if (n * scale > MaxTokens) return false;
        value = (long)(n * scale);
        return true;
    }
}

/// <summary>A CLI claiming one named ticket it starts by hand at the user's request (M.ORCH-T1696): a real Assignment for this CLI
/// and session, the one <c>next --claim</c> records, so /allocate skips it and the daemon keeps its "working" mark.</summary>
internal sealed class ClaimCommand : Command<ClaimCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TICKET>")]
        [Description("The ticket to claim, e.g. M.ORCH-T123.")]
        public string Ticket { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var cli = Ctx.CallingCli();
        // No CLI to hold it means nothing would ever release it, and a retry would find it "assigned to an unknown owner".
        if (cli is null) { Console.Error.WriteLine("Can't tell which CLI is calling (no MINDATTIC_CLI_PID, not under claude.exe); run this from the CLI working the ticket."); return 1; }
        var (_, store, snapshot, _) = Ctx.Load(cli);
        var id = Ctx.Id(settings.Ticket);
        var root = OrchestratorOptions.Load(store).WorkspaceRoot;
        MindAttic.SideBar.Tickets.TicketQueue.Found? found;
        using (var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(root))
            found = MindAttic.SideBar.Tickets.TicketQueue.Find(db, root, id);
        if (found is null) { Console.Error.WriteLine($"No ticket {id} in the workspace."); return 1; }
        if (found.Ticket.Status == MindAttic.Tickets.Log.TicketRules.Closed) { Console.Error.WriteLine($"{id} is closed; nothing to claim."); return 1; }
        var repo = snapshot.Repos.FirstOrDefault(r => r.Path.Length > 0 && r.Name.Equals(found.Repo, StringComparison.OrdinalIgnoreCase));
        if (repo is null) { Console.Error.WriteLine($"{id}'s repo ({found.Repo}) has no checkout in this workspace."); return 1; }
        var cycler = new MindAttic.SideBar.Sessions.ContextCycler();
        var self = cli is { } me ? cycler.LatestSessionOf(me) : null;
        var dirs = new MindAttic.SideBar.Sessions.AccountDirs();
        var login = (Ctx.CurrentLogin is { } seam ? seam() : Ctx.LoginOfCli(cli) ?? dirs.Current())?.Email ?? snapshot.GlobalEmail;
        var result = NamedClaim.Claim(store, id, repo.Name, repo.Path, cli, self, login,
            MindAttic.SideBar.Sessions.ContextCycler.IsClaude, a => a.Pilot is { } p && MindAttic.SideBar.Sessions.BackgroundAgent.IsRunning(p, a.PilotStartedUtc), DateTime.UtcNow);
        if (!result.Claimed) { Console.Error.WriteLine(result.Message); return 1; }
        // M.ORCH-T2565: in a mesh the claim is also granted in the shared database; refused there, this machine's claim is undone.
        if (MindAttic.SideBar.Mesh.MeshLeases.For(store.LoadSettings()) is { } mesh &&
            MindAttic.SideBar.Mesh.MeshLeases.Claim(mesh, id, repo.Name, cli, self, login) is { } refused)
        {
            store.UpdateAssignments(all => all.RemoveAll(a => a.TicketId.Equals(id, StringComparison.OrdinalIgnoreCase) && a.Cli == cli));
            Console.Error.WriteLine(refused);
            return 1;
        }
        // M.ORCH-T2569: the checkout brought up to date with origin before the work starts.
        Console.WriteLine("sync: " + MindAttic.SideBar.Mesh.MeshLeases.SyncCheckout(repo.Path));
        // Who works it, for Tickets Desktop's link back, and kept by the daemon's sync now there's an assignment behind it.
        MindAttic.SideBar.Tickets.TicketWorking.Set(root, id, login, self);
        Console.WriteLine(result.Message);
        return 0;
    }
}

/// <summary>The commit gate's mesh close check (M.ORCH-T2585): exit 0 when this session may close the ticket (no mesh, never
/// claimed, or it holds the claim), 2 with the reason when another machine or another CLI here holds it, 3 with a warning when
/// the shared database can't be reached. On exit 0 a claimed ticket also prints <c>generation &lt;n&gt; holder &lt;machine&gt;</c> (or
/// <c>generation &lt;n&gt; released</c>): the commit gate records the first generation a session sees as its own claim, stamps it into
/// commit trailers, and refuses a commit, push or close once it moved on (M.ORCH-T2632).</summary>
internal sealed class MayCloseCommand : Command<MayCloseCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TICKET>")]
        [Description("The ticket about to be closed, e.g. M.ORCH-T123.")]
        public string Ticket { get; init; } = "";

        [CommandOption("--session <ID>")]
        [Description("The Claude session closing it; a claim held by another session on this machine refuses the close.")]
        public string? Session { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MindAttic.SideBar.Mesh.MeshLeases.For(Ctx.Settings) is not { } mesh) return 0;
        try
        {
            var id = Ctx.Id(settings.Ticket);
            if (mesh.CloseRefusal(id, settings.Session) is not { } refusal)
            {
                if (mesh.Holder(id) is { } h)
                    Console.WriteLine($"generation {h.Generation} " + (h.Machine is { } m ? $"holder {m}" : "released"));
                return 0;
            }
            Console.WriteLine(refusal);
            return 2;
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or MindAttic.SideBar.Mesh.Transport.PeerRpcException)
        {
            // Any hub error is a 3 too: the commit gate fails closed on it, but lets a close through on another exit code.
            Console.WriteLine($"the shared mesh database is unreachable ({ex.Message.Split('\n')[0].Trim()}); the close isn't checked against mesh_claims");
            return 3;
        }
    }
}

/// <summary>The step before an agent's git merge origin/main (M.ORCH-T3111): puts HEAD's copy of data/orchestrator.sql and
/// data/orchestrator.db back when the sync daemon left them dirty, so the merge isn't refused and brings in origin/main's
/// (LandSync, M.ORCH-T3110, M.ORCH-T3170).</summary>
internal sealed class LandSyncCommand : Command
{
    public override int Execute(CommandContext context)
    {
        var replaced = LandSync.DiscardDirtyDataFiles(ProcessRunner.Default, Directory.GetCurrentDirectory(), TimeSpan.FromSeconds(30));
        AnsiConsole.MarkupLine(replaced.Count == 0
            ? "[grey]Nothing to sync: no dirty data file (or mid-merge, or no origin/main).[/]"
            : $"Put HEAD's copy of {Markup.Escape(string.Join(", ", replaced))} back; the merge brings in origin/main's.");
        return 0;
    }
}

/// <summary>An agent's landing merge in a shared checkout, one that never resets the tree (LandSync.Merge, M.ORCH-T5766).</summary>
internal sealed class LandMergeCommand : Command<LandMergeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[REF]")]
        public string? Ref { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var cwd = Directory.GetCurrentDirectory();
        var result = LandSync.Merge(ProcessRunner.Default, cwd, TimeSpan.FromSeconds(60), settings.Ref ?? $"origin/{Dispatcher.Mainline(cwd)}");
        AnsiConsole.MarkupLine(Markup.Escape(result.Message));
        return result.Merged ? 0 : 1;
    }
}
