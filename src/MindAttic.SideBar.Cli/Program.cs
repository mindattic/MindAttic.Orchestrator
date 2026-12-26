using System.ComponentModel;
using System.Text.Json;
using MindAttic.SideBar;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

// Thrown when there's no real console attached (M.ORCH-T1160): stdout/stdin redirected to pipes or NUL, as when
// pace-gate.py shells out with capture_output and stdin=DEVNULL. Falling back to the default encoding is fine there.
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }
// LAMP (M.ORCH-T1308): run.ps1's install step imports today's settings into MindAttic Vault and writes its manifest, then exits.
if (OrchestratorSettingsManifest.TryRun(args, Console.Out, out var manifestExit)) return manifestExit;
// A deploy script's dashboard start (M.ORCH-T1691): `spawn <program> [arguments...]` starts it outside the calling CLI's job, then exits.
if (MindAttic.SideBar.Setup.SpawnVerb.TryRun(args, Console.Out, Console.Error, out var spawnExit)) return spawnExit;
OrchestratorLog.Start(args.FirstOrDefault() == "daemon" ? "Daemon" : "Cli");
// A change this command makes to the members, orgs, settings, pause or reminders is pushed to every dashboard through the
// daemon's inbox as it commits (M.ORCH-T891), so none has to poll for it. Sent before the command returns: the process exits next.
MindAttic.SideBar.Status.StateBus.Enable(background: false);

var app = CliApp.Create();
try
{
    return app.Run(args);
}
catch (Exception ex) when (ex is Spectre.Console.Cli.CommandParseException or Spectre.Console.Cli.CommandRuntimeException)
{
    // A typing mistake (an unknown flag, a missing argument, a value that isn't a number) is said in one line, not
    // logged as a crash.
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
    return 1;
}
catch (InvalidDataException ex)
{
    // A store file that can't be read (settings.json with a hand edit's typo, or held past the retries) was left as it
    // is rather than saved over: the message says so and what to do. Not a crash (M.ORCH-T332).
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
    return 1;
}
catch (Exception ex)
{
    // Only the command's name: its options and arguments may hold secrets, such as db migrate --connection's password (M.ORCH-T716).
    OrchestratorLog.For("Cli").Fatal(ex, "orchestrator {Command:l} crashed", CliApp.CommandName(args));
    AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
    return 1;
}
finally
{
    if (args.FirstOrDefault() == "daemon") OrchestratorLog.Stop();
    else OrchestratorLog.StopBriefly();
}

/// <summary>Every command the CLI has, so tests can run them in-process (see <see cref="Ctx.StoreDirectory"/>).</summary>
internal static class CliApp
{
    /// <summary>The command <paramref name="args"/> runs (say "db migrate"), without its options or arguments, which may
    /// hold secrets: the leading words that are plain lower-case command names (M.ORCH-T716).</summary>
    public static string CommandName(IEnumerable<string> args)
    {
        var words = args.TakeWhile(a => a.Length > 0 && a.All(c => c is (>= 'a' and <= 'z') or '-') && a[0] != '-').Take(3).ToList();
        return words.Count == 0 ? "(no command)" : string.Join(' ', words);
    }

    /// <summary>The app, which takes <c>--5h</c> as typed: Spectre won't name an option with a leading digit, so it's declared as
    /// <c>--five-hour</c> and the argument is renamed before parsing (M.ORCH-T707).</summary>
    public sealed class Runner(CommandApp app)
    {
        public int Run(IEnumerable<string> args)
        {
            var all = args.ToList();
            // Only org limit has the option, so a --5h elsewhere (in a prompt, say) stays as typed.
            if (all.Count >= 2 && all[0].Equals("org", StringComparison.OrdinalIgnoreCase) && all[1].Equals("limit", StringComparison.OrdinalIgnoreCase))
                all = [.. all.Select(a =>
                    a.Equals("--5h", StringComparison.OrdinalIgnoreCase) ? "--five-hour"
                    : a.StartsWith("--5h=", StringComparison.OrdinalIgnoreCase) ? "--five-hour" + a[4..]
                    : a)];
            // "release" returns a ticket to the queue, so "release smoke" (M.ORCH-T2756) is the hidden release-smoke command and
            // "release gate" the hidden release-gate one (M.ORCH-T2754: as a "release" branch it was never reached).
            if (all.Count >= 2 && all[0].Equals("release", StringComparison.OrdinalIgnoreCase)
                && (all[1].Equals("smoke", StringComparison.OrdinalIgnoreCase) || all[1].Equals("gate", StringComparison.OrdinalIgnoreCase)))
                all = ["release-" + all[1].ToLowerInvariant(), .. all.Skip(2)];
            return app.Run(MembersOrgFirst(all));
        }

        /// <summary>The members branch's <c>--org</c> (M.ORCH-T755) is the branch's option, which Spectre takes only before its
        /// subcommand, so <c>org members add &lt;email&gt; ... --org sales</c> has it moved to just after <c>members</c>.</summary>
        internal static List<string> MembersOrgFirst(List<string> all)
        {
            var members = all.Count > 0 && all[0].Equals("members", StringComparison.OrdinalIgnoreCase) ? 0
                : all.Count > 1 && all[0].Equals("org", StringComparison.OrdinalIgnoreCase) && all[1].Equals("members", StringComparison.OrdinalIgnoreCase) ? 1
                : -1;
            if (members < 0) return all;
            var at = all.FindIndex(members + 1, a => a.Equals("--org", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--org=", StringComparison.OrdinalIgnoreCase));
            if (at <= members + 1) return all;
            var take = all[at].Contains('=') || at + 1 >= all.Count ? 1 : 2;
            var option = all.GetRange(at, take);
            all.RemoveRange(at, take);
            all.InsertRange(members + 1, option);
            return all;
        }
    }

    public static Runner Create() => new(CreateApp());

    private static CommandApp CreateApp()
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            // The CLI is orchestrator; the sidebar copy beside it (M.ORCH-T4967) names itself in help when it is the one run.
            config.SetApplicationName(Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { } name
                && name.Equals("sidebar", StringComparison.OrdinalIgnoreCase) ? "sidebar" : "orchestrator");
            // Help goes where every command writes, so a test swapping AnsiConsole.Console sees it too (M.ORCH-T496).
            config.ConfigureConsole(AnsiConsole.Console);
            // The root help says once that sidebar is the same CLI; every example and hint says orchestrator (M.ORCH-T4974).
            config.SetHelpProvider(new AliasNoteHelpProvider(config.Settings));
            config.AddCommand<StatusCommand>("status").WithDescription("Every repo: state, live sessions, open tickets, tokens today.");
            config.AddCommand<DoctorCommand>("doctor").WithDescription("Check this machine's own setup (M.ORCH-T4756): where secrets are kept (DPAPI, the macOS Keychain, the Linux Secret Service, or a warning for Linux's user-only key file with no keyring), proven by sealing and unsealing a throwaway value; never prints a secret. Exit 0 ok or warn, 2 fail; --json. Mesh links: orchestrator mesh doctor.");
            config.AddCommand<StartCommand>("start").WithDescription("Start a CLI for a repo; --account <email> runs its Claude CLI on that per-CLI login's token pool; --resume <session> reopens a Claude conversation (e.g. one cut off by a crash); --window runs it under its own CliHost and opens its window (a tab in the login's Windows Terminal window, M.ORCH-T4982).");
            config.AddCommand<SplitCommand>("split").WithDescription("Split work off to a new CLI (M.ORCH-T5331): split <repo> --account <email> --brief <file> [[--ticket ID]]... [[--from <session>]] starts a Claude CLI in <repo> on that login in its own window with the brief as its first prompt, prints its session id, moves the prompts queued for <repo> in the --from CLI's queue (else this CLI's own) to the new one, and notes each --ticket with the new session.");
            config.AddCommand<RecoverCommand>("recover").WithDescription("After a crash or reboot (M.ORCH-T5770, docs/RECOVERY.md): the CLIs it cut off and whether each runs again; --resume reopens the rest on their own conversation, login and tab; --session <host>=<id> names a conversation the save lacks; --sign-off closes the recovery, and until then no new one is written.");
            config.AddCommand<DockCommand>("dock").WithDescription("Give a hosted CLI (its id, else this CLI's own) its dashboard tab back now, never restarting it (M.ORCH-T1448).");
            config.AddCommand<AttachCommand>("attach").WithDescription("Make this console window a hosted CLI's own terminal (M.ORCH-T4980): attach <session> joins its CliHost session as a viewer, shows its output, sends keys and the window's size, and holds its viewer slot so no other window opens for it; ends when the CLI does, and closing the window leaves the CLI running. attach <machine>:<session> does it for a CLI on another mesh machine, over its link (M.ORCH-T5479).");
            config.AddCommand<QuickLoadAllCommand>("quickload-all").WithDescription("Ask the running dashboard to run Quick Load All (every CLI resumes its repo's latest quicksave) and print what it resumed (M.ORCH-T2070, /quickload all).");
            config.AddCommand<EngineCommand>("engine").WithDescription("Call the daemon's Engine API (M.ORCH-T5042, docs/SERVICES.md): engine <method> [[params-json]], e.g. engine engine.ping; prints the JSON result, exit 1 when the daemon doesn't answer or refuses.");
            config.AddCommand<UndockCommand>("undock").WithDescription("Drop a hosted CLI's dashboard tab (its id, else this CLI's own); the CLI keeps running headless until orchestrator dock (M.ORCH-T1448).");
            config.AddCommand<LauncherCommand>("launcher").WithDescription("Bring up the next of this login's Launcher tabs in the dashboard (cycling), or open one when it has none (M.ORCH-T1487).");
            config.AddCommand<SendCommand>("send").WithDescription("Type text into a live Launcher-hosted session.");
            config.AddCommand<BudgetCommand>("budget").WithDescription("Token budget for the current 5-hour block and the week, and the pace; --block/--weekly/--warn/--pace/--target set them, --hits lists learned limits.");
            config.AddCommand<QueueCommand>("queue").WithDescription("Every open ticket across the workspace, in the order the scheduler would start them: explicit priority, then fixes and the active milestone, then build wave, then graph weight, then newest first, each ticket's open prerequisites just before it.");
            config.AddCommand<InboxCommand>("inbox").WithDescription("Everything waiting on the owner right now (M.ORCH-T1689): tickets to approve, tickets parked as waiting-on-owner, stale and orphaned tickets nobody picked up, logins to sign in again, consent requests; each with the command that answers it. --json for scripts.");
            config.AddCommand<DispatchCommand>("dispatch").WithDescription("Start a session on a ticket, in its repo's own checkout on main.");
            config.AddCommand<ReleaseCommand>("release").WithDescription("Return a ticket to the queue; --remove-worktree also deletes its old clean worktree (one made before tickets were worked on main).");
            config.AddCommand<ReleaseGateCommand>("release-gate").IsHidden().WithDescription("orchestrator release gate [[--run]] [[--json]]: the release gate Deploy Latest waits on (M.ORCH-T2751). Resolve and record the candidate: each core app's main-line suite green on that exact commit with nothing skipped and the commit on origin/main, with how long ago it went green; then every step's status and reason. Exit 0 all passed, 2 a step failed (M.ORCH-T2752); --run also runs step 3, mesh and tickets schema --check against the shared databases (M.ORCH-T2754).");
            config.AddCommand<ReleaseSmokeCommand>("release-smoke").IsHidden().WithDescription("orchestrator release smoke [[--json]]: against this machine's installed build, the dashboard window responds, the daemon and the gateway answer, a CLI under a CliHost on an idle login replies on the cheapest model, and a note on the scratch smoke ticket reads back; one line per check, exit 2 naming the first failure (ReleaseSmokeTimeoutSeconds each, M.ORCH-T2756).");
            config.AddCommand<DaemonCommand>("daemon").WithDescription("Keep the budget file, pace and hooks fresh without the dashboard open.");
            config.AddCommand<SettingsCommand>("settings").WithDescription("Show or change scheduler settings.");
            config.AddCommand<DiskCleanupCommand>("disk-cleanup").WithDescription("Delete agent-made temp (ended sessions, stale scratch builds) oldest first when the temp drive is under --disk-cleanup-gb; --dry-run lists it.");
            config.AddCommand<AuditCommand>("audit").WithDescription("Find drift in shared agent files and code duplicated across repos.");
            config.AddCommand<ClaimCommand>("claim").WithDescription("Claim one named ticket this CLI starts by hand at the user's request (a real assignment for this CLI and session): /allocate and other CLIs skip it until it closes or is released; refused when another live CLI holds it (M.ORCH-T1696).");
            config.AddCommand<PinCommand>("pin").WithDescription("Pin a repo's or a ticket's work to a mesh machine and/or a login (M.ORCH-T2624): pin <repo|ticket-id> [[--machine NAME]] [[--login EMAIL]]; no other machine or login is ever granted it. A ticket's pin overrides its repo's.");
            config.AddCommand<UnpinCommand>("unpin").WithDescription("Clear a repo's or a ticket's mesh pin (M.ORCH-T2624): unpin <repo|ticket-id>.");
            config.AddCommand<PinsCommand>("pins").WithDescription("List every mesh pin: what, to which machine and login, who set it and when (M.ORCH-T2624).");
            config.AddCommand<MayCloseCommand>("may-close").WithDescription("The commit gate's close check in a mesh (M.ORCH-T2585): exit 0 when this session may close <TICKET>, 2 with the reason when another machine or another CLI here holds its mesh claim, 3 when the shared database is unreachable; always 0 outside a mesh.");
            config.AddCommand<NextCommand>("next").WithDescription("The next tickets a CLI running /allocate hands its subagents, each with its model (--claim: assignment and prompt, worked in the repo's own checkout on main).");
            config.AddCommand<ReviewCommand>("review").WithDescription("From a Sonnet ticket's repo checkout: its one Opus review of the diff before it lands, when the diff is big or touches risky files (--dry-run only says). With --by codex|claude, or a commit instead of a ticket, the other vendor reviews the commits read-only and each finding is noted on the ticket and filed under it as a proposed fix (M.ORCH-T5636).");
            config.AddCommand<LandSyncCommand>("land-sync").WithDescription("Before git merge origin/main: take origin/main's copy of data/orchestrator.sql and .db when the sync left them dirty (M.ORCH-T3111).");
            config.AddCommand<LandMergeCommand>("land-merge").WithDescription("After git fetch: merge origin's main line (or REF) into this shared checkout without ever resetting its tree (in place of git merge).");
            config.AddCommand<DryRunCommand>("dryrun").WithDescription("Show what /allocate would start right now, without starting anything.");
            config.AddCommand<ShowCommand>("show").WithDescription("The sessions the orchestrator ran on a ticket (the ticket itself, its history and commits: tickets ticket show).");
            config.AddCommand<MockupCommand>("mockup").WithDescription("A Braille-dot wireframe of one of Orchestrator's own screens (MindAttic.Helpers.Ascii.AsciiMockup): dashboard, queue or settings; with no screen, or an unknown one, lists the names.");
            config.AddCommand<UsageReportCommand>("report").WithDescription("The usage report: every member's 5-hour and weekly use and resets, points left to the weekly target, how old each reading is and whether it's accurate; --detail adds the CLIs' spend and the API key's; --since <date>, --csv, --json; --md/--html <file> write it to share.");
            config.AddCommand<ReportCommand>("tokens").WithDescription("Uncached tokens by week, repo, provider and ticket type, and cost per completed ticket by model; --csv writes it out (was report before M.ORCH-T685).");
            config.AddBranch("term", term =>
            {
                term.SetDescription("The headless CLIs on this machine, each under its own CliHost (M.ORCH-T4623): list [[--json]] works with no frontend, UiHost or daemon running.");
                term.AddCommand<TermListCommand>("list").WithDescription("Every headless CLI on this machine: id, repo, login, state, size, host pid and start, from the CliHost session registry (M.ORCH-T4625).");
                term.AddCommand<TermScreenCommand>("screen").WithDescription("A headless CLI's visible screen as plain text, read once from its CliHost without joining its viewers (M.ORCH-T4627).");
            });
            config.AddBranch("gateway", gw =>
            {
                gw.SetDescription("The team gateway (M.ORCH-T933), off by default: on|off, and where it listens (--bind, --port) and its certificate (--cert-path, --cert-thumbprint, --dev-cert-names); shows whether it runs and its certificate pin. Who may watch or interact: grant, revoke, grants; who did: audit; a member's token: token (M.ORCH-T934). Teammates' gateways the Team Wall watches: remote add|remove|list (M.ORCH-T936).");
                gw.SetDefaultCommand<GatewayCommand>();
                gw.AddCommand<GatewayCommand>("on").WithDescription("Turn the gateway on (with any of the gateway options).");
                gw.AddCommand<GatewayCommand>("off").WithDescription("Turn the gateway off.");
                gw.AddCommand<GatewayGrantCommand>("grant").WithDescription("Let a member watch or interact: grant <who> watch|interact [[--session <id>]] [[--for 2h]] (interact defaults to 1h; watch never expires unless --for).");
                gw.AddCommand<GatewayRevokeCommand>("revoke").WithDescription("Take a member's grants back: revoke <who> [[--session <id>]]; a stream they allowed closes within seconds.");
                gw.AddCommand<GatewayGrantsCommand>("grants").WithDescription("List the grants (--all: expired ones too); same-org members may watch by default.");
                gw.AddCommand<GatewayAuditCommand>("audit").WithDescription("Who attached, detached and typed (counts, never content): audit [[--since 2h|<date>]] [[--limit N]].");
                gw.AddCommand<GatewayTokenCommand>("token").WithDescription("A bearer token for a member, to hand them: token <who> [[--scope watch|interact]] [[--minutes N]].");
                gw.AddBranch("remote", r =>
                {
                    r.SetDescription("Teammates' gateways the dashboard's Team Wall watches (M.ORCH-T936): add, remove, list.");
                    r.SetDefaultCommand<GatewayRemoteListCommand>();
                    r.AddCommand<GatewayRemoteAddCommand>("add").WithDescription("Add or replace a teammate's gateway: add <name> <url> --pin <sha256> [[--person <who>]] [[--token <token>]] (asked for when left out; the token they issued you with orchestrator gateway token <you>, kept DPAPI-sealed).");
                    r.AddCommand<GatewayRemoteRemoveCommand>("remove").WithDescription("Remove a teammate's gateway: remove <name>.");
                    r.AddCommand<GatewayRemoteListCommand>("list").WithDescription("List the teammates' gateways: name, person, URL, pin and when each token expires; --check also asks each for its sessions.");
                });
            });
            config.AddBranch("mesh", m =>
            {
                m.SetDescription("This machine in the mesh (docs/MESH_ARCHITECTURE.md b): serve its gateway to the other machines.");
                m.AddCommand<MeshServeCommand>("serve").WithDescription("Turn the gateway on at this machine's Tailscale address and record its URL and certificate pin in mesh_members (M.ORCH-T2588).");
                m.AddCommand<MeshJoinCommand>("join").WithDescription("Pair with every other mesh member: each admits this machine at its /mesh/join and both keep the other as a peer remote (M.ORCH-T2590); --again pairs anew with members already paired. join <code> --via <host> instead joins with a code from mesh invite, waiting for its approval there (M.ORCH-T3780); without --via it goes through MeshRendezvous, or with none set finds the issuer on this network (M.ORCH-T5183).");
                m.AddCommand<MeshRemoveCommand>("remove").WithDescription("Take a machine out of the mesh (M.ORCH-T2591): remove <machine> deletes its mesh_members row, revokes its peer key on every peer and here (its tokens stop at once), drops its remotes and its SQL login (or prints the T-SQL).");
                m.AddCommand<MeshStartCommand>("start").WithDescription("Start a CLI on another mesh machine (M.ORCH-T2715): start <machine> <repo> [[--login <who>]] [[--prompt <text> | --prompt-file <path>]], through that machine's gateway on this machine's peer key; prints the session and agent id it started (orchestrator tell reaches it).");
                m.AddCommand<MeshDeployCommand>("deploy").WithDescription("deploy --app <core repo>[[,<core repo>...]] [[--commit <sha>]] [[--user U]] [[--transport auto|mesh|ssh]]: bring every other online member, in parallel (MeshDeployParallel at a time), to this node's deployed commit of each app (its .publish.json) or --commit. --transport ssh runs node update on each; mesh ships the build deployed here over the node's mesh link through this machine's gateway and fails a node with no link; auto (default) ships it when there is a link and runs node update otherwise (M.ORCH-T3798); one line per node saying which path it took, each node's log under <Temp folder>\\MindAttic\\MeshDeploy; offline nodes are listed, never this node's deploy touched; exit 4 when a node failed (M.ORCH-T2739).");
                m.AddCommand<MeshDoctorCommand>("doctor").WithDescription("Check this machine's mesh links (M.ORCH-T2709): Tailscale, each member's ping (direct or relayed) and pinned /health, database open times, Mesh and Tickets on one instance, DNS vs MagicDNS, the SQL firewall rule and clock skew; with --no-tailscale (or the node forbidding Tailscale) that no link, Flow edge, remote, gateway URL, database address or bind uses Tailscale. Exit 0 ok, 1 warn, 2 fail; --json.");
                m.AddCommand<MeshSendCommand>("send").WithDescription("send <machine> <file> [[--timeout <minutes>]] (M.ORCH-T5189): send a file over that machine's mesh link, through this machine's gateway, into its mesh inbox; one cut off resumes when sent again. Exit 2 when the roster names no such machine, 3 when it can't be reached, 4 when this file wasn't kept.");
                m.AddCommand<MeshCollectCommand>("collect").WithDescription("collect <folder> (M.ORCH-T5189): move every file other machines sent here with mesh send out of this machine's mesh inbox into a folder.");
                m.AddCommand<MeshVersionsCommand>("versions").WithDescription("Every node's build of each core app from mesh_builds (M.ORCH-T2737): short commit and version label per node and app, builds behind their app's newest clean publish marked; --json.");
                m.AddCommand<MeshHandshakeCommand>("handshake").WithDescription("Check a node is up on the expected build (M.ORCH-T2755): handshake <node>|--here --app <repo>[[,...]] --commit <sha>[[,...]] waits (MeshHandshakeTimeoutSeconds, or --timeout s) until its daemon heartbeats, its gateway answers on its pin, mesh doctor passes for it and mesh_builds shows each app's commit. Exit 0 ok, 2 naming the first check that failed; --json.");
                m.AddCommand<MeshCompareCommand>("compare").WithDescription("Check two nodes look identical (M.ORCH-T2792): compare [[node]] [[--out dir]] has this dashboard and the peer's (through its gateway's /mesh/capture, on this machine's peer key) each render their own window, writes <node>.png, <here>.png and a side-by-side compare.png and prints the sidebars' mean pixel difference (0 identical), then compares both nodes' shared UI state (ui dump --json, the peer's through its gateway's /mesh/ui-dump; M.ORCH-T2997) and names every key whose value, rev or deleted flag differs, then diffs each node's running dashboard replica (mesh replica, the peer's /mesh/ui-live; M.ORCH-T3042) against its catch-up and the other's unless --no-live; --json prints it all as JSON. Waits MeshCaptureTimeoutSeconds; exit 1 when the states differ, 2 naming a node that couldn't be captured or read.");
                m.AddCommand<MeshMirrorCheckCommand>("mirror-check").WithDescription("Check a CLI typed into shows the same text to every viewer (M.ORCH-T3105): mirror-check [[node]] starts a probe session on the node through its gateway (POST /mesh/mirror-probe, this machine's peer key), attaches two viewers from here, types a nonce through one and checks the other's live output, a fresh attach's replay, the Typing frame naming this machine and the typist's own echo within MirrorEchoMaxMs, then ends the probe; each step gets MirrorCheckTimeoutSeconds. --both also has the node run it back against this machine (its POST /mesh/mirror-check; M.ORCH-T3106), each step named with its side. --json prints the result. Exit 2 naming the first failing step (and side).");
                m.AddCommand<MeshStoreCutoverCommand>("store-cutover").WithDescription("store-cutover <machine> (M.ORCH-T3299): has that peer's gateway (POST /mesh/store-cutover, this machine's peer key) run orchestrator db cutover --yes there and prints its report; waits MeshStoreCutoverTimeoutSeconds; the exit code is the peer's.");
                m.AddCommand<MeshStoreStatusCommand>("store-status").WithDescription("store-status <machine> (M.ORCH-T3299): bare orchestrator db on that peer through its gateway (GET /mesh/store-status), where its data is and each table's rows; read-only.");
                m.AddCommand<MeshReplicaCommand>("replica").WithDescription("The shared UI replica the running dashboard holds (M.ORCH-T3042): replica [[--json]] prints its scope, restore epoch, watermark, rows and pending outbox, as it holds them rather than a fresh catch-up. A mesh peer's GET /mesh/ui-live runs it; mesh compare reads it on both nodes unless --no-live. Exit 2 when there's none, saying why.");
                m.AddCommand<MeshCaptureCommand>("capture").WithDescription("The running dashboard renders its own window to a PNG (M.ORCH-T2792): capture [[--out file]] prints the file and the sidebar's rectangle in it. A mesh peer's GET /mesh/capture runs it. Exit 2 when there's no capture, saying why.");
                m.AddCommand<MeshSchemaCommand>("schema").IsHidden().WithDescription("setup-node.ps1's owner step (M.ORCH-T2604): --print writes the shared mesh database's idempotent schema T-SQL; --check exits 2 when the schema is behind or this machine's login is still db_owner.");
                m.AddCommand<MeshTlsCommand>("tls").IsHidden().WithDescription("setup-node.ps1's certificate step (M.ORCH-T2635): connects to the shared server verifying its certificate against --cert; with --apply, pins it in this machine's mesh and Tickets connections. Exit 2 when the server doesn't present that certificate, 3 when it doesn't answer.");
                m.AddCommand<MeshRestoreEpochCommand>("restore-epoch").WithDescription("The shared database's restore epoch (M.ORCH-T2631); --bump, the restore runbook's step after a restore, raises it so every claim made before the restore is fenced until its holder claims it again.");
                m.AddCommand<MeshRepointCommand>("repoint").WithDescription("After tools/mesh-move.ps1 moved the shared databases (M.ORCH-T2719): repoint <server> [[--address <ip>]] [[--cert <file>]] rewrites only the address in this machine's mesh and Tickets database.json (password stays sealed) and pins the new server's certificate when given; repoint --tunnel (M.ORCH-T4516) points both at this machine's db tunnel, tcp:127.0.0.1,<MeshDbTunnelPort>, keeping the pin and a certificate check by the server's name.");
                m.AddCommand<MeshSealPasswordCommand>("seal-password").WithDescription("Once per machine set up before M.ORCH-T2711: move the mesh SQL login's password out of the mesh and Tickets database.json files into the DPAPI-sealed sql-login.json beside them, checking it unseals to the same password first. Running it again changes nothing.");
                m.AddBranch("db", d =>
                {
                    d.SetDescription("A node's own databases, reached by other mesh nodes (M.ORCH-T2718, docs/MESH_OPERATIONS.md \"Sharing a node's own database\").");
                    d.AddCommand<MeshDbHostCommand>("host").WithDescription("On the database's machine: host <name> --database <db> [[--instance <instance>]] checks it exists here, records it in mesh_databases as this machine's, and checks the SQL firewall rule is on the Tailscale adapter.");
                    d.AddCommand<MeshDbGrantCommand>("grant").WithDescription("On the host: grant <name> <peer> makes (or resets) the peer's login meshdb_<peer>_<name>, data read and write only, with a random password never shown, and hands it to the peer's gateway; refused when the peer is offline.");
                    d.AddCommand<MeshDbRevokeCommand>("revoke").WithDescription("On the host: revoke <name> <peer> drops that peer's user and login.");
                    d.AddCommand<MeshDbListCommand>("list").WithDescription("Every database in mesh_databases, and which peers this machine granted each it hosts.");
                    d.AddCommand<MeshDbConnectStringCommand>("connect-string").WithDescription("On a peer: connect-string <name> prints the connection string a granted database resolves to, its password shown as ***.");
                    d.AddCommand<MeshDbReceiveCommand>("receive").IsHidden().WithDescription("The gateway's /mesh/db-credential runs it: keeps a granted credential from --from <machine>, read on standard input, only when that machine hosts the database.");
                });
                m.AddCommand<MeshInviteCommand>("invite").WithDescription("Make a one-time join code on this issuer node (M.ORCH-T3780): 8 words, shown once, live MeshJoinCodeMinutes, burned after MeshJoinCodeAttempts wrong tries; --found founds a mesh here when this machine holds no issuer or root yet.");
                m.AddCommand<MeshApproveCommand>("approve").WithDescription("The machines waiting to join on this node's codes (M.ORCH-T3780), each with its machine, user, OS, address and key; approve <key> signs its certificate for MeshNodeCertDays, --refuse turns it away. Nothing joins without it.");
                m.AddCommand<MeshRevokeCommand>("revoke").WithDescription("revoke <node> [[--reason <why>]] [[--root]] (M.ORCH-T3696): on an issuer node, publishes the next signed roster with the machine (or NodeId) revoked, which every peer then refuses; an issuer can't revoke itself, --root signs with the mesh root and overrides any issuer.");
                m.AddCommand<MeshRotateKeyCommand>("rotate-key").WithDescription("Give this node a new mesh key without joining again (M.ORCH-T3696): an issuer (this machine's, else --via <host> or one the roster names, M.ORCH-T3791) certifies it under the same machine name on the old key's signature and the roster keeps accepting the old key for MeshRotateGraceHours so open links drain.");
                m.AddBranch("rendezvous", r =>
                {
                    r.SetDescription("The mesh rendezvous's certificate (M.ORCH-T4484, docs/electron/rendezvous-runbook.md).");
                    r.AddCommand<MeshRendezvousIssueCommand>("issue").WithDescription("issue <csr> --name <host> --out <cer>: on an issuer node, signs the request MindAttic.Orchestrator.Rendezvous keygen made on the rendezvous box for MeshNodeCertDays, adds it to the roster with the rendezvous role (not node, so no link is kept to it) and writes its certificate, then this issuer's, as PEM to --out.");
                });
                m.AddBranch("client", c =>
                {
                    c.SetDescription("Client devices paired with the mesh (M.ORCH-T4742, docs/electron/remote-clients.md section 3).");
                    c.AddCommand<MeshClientPairCommand>("pair").WithDescription("On an issuer node, make a one-time client pairing code: 6 words, shown once, live ClientPairCodeMinutes, burned after ClientPairCodeAttempts wrong tries.");
                    c.AddCommand<MeshClientListCommand>("list").WithDescription("The client devices the roster lists: id prefix, name, added, last seen and revoked. Never a code or a key.");
                    c.AddCommand<MeshClientRevokeCommand>("revoke").WithDescription("revoke <device> [[--reason <why>]] [[--yes]]: on an issuer node, publishes the next signed roster with the device (name or id prefix) revoked; it stays listed and every node refuses it. Asks first unless --yes.");
                });
                m.AddCommand<MeshEnrolCommand>("enrol").IsHidden().WithDescription("The gateway's /mesh/enrol and /mesh/rotate run it (M.ORCH-T3780, M.ORCH-T3791): enrol submit|collect|rotate --from <address> --chain <hash>, the body on standard input; prints one line of JSON.");
                m.AddCommand<MeshAdmitCommand>("admit").IsHidden().WithDescription("The gateway's /mesh/join runs it (M.ORCH-T2589): admit <machine> --nonce <nonce>, the joiner's peer key on standard input; prints the key minted for it.");
            });
            config.AddBranch("ui", u =>
            {
                u.SetDescription("The mesh-wide shared UI state (docs/MESH_ARCHITECTURE.md j, M.ORCH-T3028), read and written through this machine's replica after it catches up from the shared database. Exit 1 not in a mesh, 2 a key outside the shared families, 3 the shared database didn't answer or is behind (run setup-node.ps1), 4 no value.");
                u.AddCommand<UiGetCommand>("get").WithDescription("get <key> [[--json]]: the key's value (a JSON string printed bare); --json prints its whole row.");
                u.AddCommand<UiSetCommand>("set").WithDescription("set <key> <value> [[--string]] [[--json]]: write the key, last writer wins; the value is JSON, or text kept as a JSON string.");
                u.AddCommand<UiDeleteCommand>("delete").WithDescription("delete <key> [[--json]]: delete the key (a tombstone every replica takes up), last writer wins.");
                u.AddCommand<UiListCommand>("list").WithDescription("list [[prefix]] [[--json]]: every key with a value, key = value, optionally only those under a prefix.");
                u.AddCommand<UiDumpCommand>("dump").WithDescription("dump [[--json]]: the replica's epoch, watermark and every row, tombstones included, with revision, who set it and when.");
                u.AddCommand<UiFollowCommand>("follow").IsHidden().WithDescription("The gateway runs it to feed GET /mesh/ui/stream (M.ORCH-T3044): follow [[--poll-ms N]] prints a JSON batch per line, a snapshot first, then the newer rows every N ms and at once on each line of standard input; ends when standard input closes.");
            });
            config.AddBranch("node", n =>
            {
                n.SetDescription("Set up another machine as a mesh node from this one, over SSH on the tailnet (M.ORCH-T2628, docs/MESH.md).");
                n.AddCommand<NodeInstallKeyCommand>("install-key").WithDescription("Make the mesh install key once (private half DPAPI-sealed here) and print its public half, which the gateway serves at /mesh/install-key.");
                n.AddCommand<NodeInviteCommand>("invite").WithDescription("invite <tailnet-name> [[--user U]]: send Add-This-PC-As-Mesh-Node.cmd and .ps1 there with tailscale file cp, wait for its sshd once they're double-clicked there, then check it (M.ORCH-T2732).");
                n.AddCommand<NodeInstallCommand>("install").WithDescription("install <tailnet-name> [[--user U]] [[--workspace X\\]] [[--temp Y\\]] [[--github-owner O]] [[--topic T]] [[--logins a@x,b@y]] [[--redeploy]]: run setup-node.ps1 there over SSH, its log streamed here; --check reports reachability, sshd, the key and admin; --disable turns remote install off there.");
                n.AddCommand<NodeUpdateCommand>("update").WithDescription("update [[tailnet-name]] --app <core repo> --commit <sha> [[--user U]] [[--staged <folder>]]: run update-node-app.ps1 there over SSH (here with no name or this machine's): fast-forward that repo's workspace checkout to the commit, refusing uncommitted changes or a non-fast-forward, then its run.ps1 -Redeploy (M.ORCH-T2738). --staged <folder> (here only) installs the build the mesh deploy channel verified in that folder, checked again against <folder>.manifest.json, instead of building the commit (M.ORCH-T3799).");
                n.AddCommand<NodeRunCommand>("run").WithDescription("run [[--install-dir D]] [[--stop-grace-seconds N]]: the headless node's supervisor (M.ORCH-T5482): runs the daemon and the gateway in the foreground (no UiHost, Electron, Scheduler or SQL), restarts either with the gateway backoff (GatewayFirstRetryMinutes to GatewayMaxRetryMinutes), logs to standard output and stops both on SIGTERM; --systemd writes and starts a systemd --user unit running it, --systemd --remove takes it away (docs/MESH_OPERATIONS.md \"A headless node\").");
                n.AddCommand<NodeExecCommand>("exec").WithDescription("exec <tailnet-name> [[--user U]] -- <command>: run a PowerShell command there over SSH with the mesh install key, like node update; its output streams here, its exit code is returned and the command (never the key) is logged (M.ORCH-T2911).");
            });
            config.AddCommand<BroadcastCommand>("broadcast").WithDescription("What the team gateway shows remote viewers (M.ORCH-T935), nothing by default: share|unshare|pause|resume <session|all>, mask|unmask <session>; without an action, every hosted session's choices and who is watching.");
            config.AddCommand<BillingCommand>("billing").WithDescription("Who every CLI bills (Claude Team or the Vault's API key) and each open CLI's own billing; team or api switches every CLI.");
            config.AddBranch("accounts", a =>
            {
                a.SetDescription("Every Claude account signed in to here: weekly % used and left, its reset, the 5-hour % and reset, and when each was last read (orchestrator.db).");
                a.SetDefaultCommand<AccountsCommand>();
                a.AddCommand<AccountsAliasCommand>("alias").WithDescription("Name a Claude login (alias <email> \"<name>\"): the dashboard, the Accounts view, agent cards and its status line show the name, the email in the tooltip; without a name, says its name; --reset goes back to the email's part before the @.");
                a.AddCommand<AccountsPickCommand>("pick").WithDescription("The Auto login a new Claude CLI should start on (one CLI per account): prints its CLAUDE_CONFIG_DIR, or an empty line for the global login.");
            });
            config.AddBranch<MembersBranchSettings>("members", m =>
            {
                m.SetDescription("The organization's members (orchestrator.db): name, email, role, tier, status, and whether each has signed in here; the dashboard has a tab for each.");
                m.SetDefaultCommand<MembersCommand>();
                m.AddCommand<MembersAddCommand>("add").WithDescription("Add a member: add <email> --name \"<name>\" --role primary-owner|owner|admin|member --tier premium|standard [[--status active|pending]].");
                m.AddCommand<MembersSetCommand>("set").WithDescription("Change a member: set <email> with any of --name, --role, --tier, --status active|pending, --seat yes|no (--name \"\" clears the name).");
                m.AddCommand<MembersRemoveCommand>("remove").WithDescription("Remove a member from the roster: remove <email>. To delete a login entirely (its tabs and login folder too), use the dashboard's Settings > Users.");
            });
            // The global /org and /organization commands run these (M.ORCH-T686); each is a command above, a member named any way.
            config.AddBranch("org", o =>
            {
                o.SetDescription("The organization: usage (the usage report), login <who>, members, start <repo> <who>, allow <who> [[--until reset|<time>]], disallow <who>, limit [[<who> --weekly <pct> --5h <pct> | --reset]], lock <who>, unlock <who>, locks; <who> is a member's email, the part before the @, name, first name, login alias or initials. Each works on the org chosen in the dashboard's switcher, or --org <id|name>'s (M.ORCH-T755).");
                o.SetDefaultCommand<OrgHelpCommand>();
                o.AddCommand<OrgHelpCommand>("help").WithDescription("List the org subcommands.");
                o.AddCommand<UsageReportCommand>("usage").WithDescription("The usage report, as orchestrator report prints it: --detail, --since <date>, --csv, --json, --md/--html <file>.");
                o.AddCommand<OrgLoginCommand>("login").WithDescription("Sign a member's own login in (orchestrator login --account <their email>); opens the browser.");
                o.AddCommand<OrgOpenCommand>("open").WithDescription("Open claude.ai in a member's own browser profile, already signed in as them (M.ORCH-T1835).");
                o.AddBranch<MembersBranchSettings>("members", m =>
                {
                    m.SetDescription("The members, as orchestrator members lists them; add, set and remove change them.");
                    m.SetDefaultCommand<MembersCommand>();
                    m.AddCommand<MembersAddCommand>("add").WithDescription("Add a member: add <email> --name \"<name>\" --role primary-owner|owner|admin|member --tier premium|standard [[--status active|pending]].");
                    m.AddCommand<MembersSetCommand>("set").WithDescription("Change a member: set <email> with any of --name, --role, --tier, --status, --seat yes|no.");
                    m.AddCommand<MembersRemoveCommand>("remove").WithDescription("Remove a member from the roster: remove <email>. To delete a login entirely (its tabs and login folder too), use the dashboard's Settings > Users.");
                });
                o.AddCommand<OrgStartCommand>("start").WithDescription("Start a CLI in <repo> on a member's login (orchestrator start <repo> --account <their email>).");
                o.AddCommand<OrgAllowCommand>("allow").WithDescription("Let a member's login take work past its weekly target: allow <who> [[--until reset|<time>]], until its weekly reset by default (M.ORCH-T694).");
                o.AddCommand<OrgLimitCommand>("limit").WithDescription("Per-user usage cutoffs (M.ORCH-T707): limit alone lists them; limit <who> --weekly <pct> --5h <pct> sets them, --reset puts back 90 and 98; limit <who> --usage-credits on|off [[--credit-stop <usd>]] lets that login run into the Team's usage credits (M.ORCH-T5368).");
                o.AddCommand<OrgDisallowCommand>("disallow").WithDescription("Take back org allow: disallow <who>; that login stops at its weekly target again.");
                o.AddCommand<OrgLockCommand>("lock").WithDescription("Lock a member's login by hand: lock <who>; it can't open a CLI, take work, or keep running CLIs until org unlock (M.ORCH-T2114).");
                o.AddCommand<OrgUnlockCommand>("unlock").WithDescription("Take back org lock, or clear a login's own weekly-cutoff lock: unlock <who>; unlocking a weekly-cutoff lock also prints its current weekly use.");
                o.AddCommand<OrgLocksCommand>("locks").WithDescription("Every locked login, with why and since.");
            });
            config.AddCommand<LoginCommand>("login").WithDescription("The account roster (as the dashboard's account menu shows it); with an email or short name, opens that account's login (claude auth login --email); --account <email> signs in a per-CLI login of its own instead; --api-key bills the Vault's API key.");
            config.AddCommand<MoveCommand>("move").WithDescription("Move a running Claude CLI (<repo|pid>) to another signed-in login (--account <email> or --global): its Launcher tab restarts it with claude --resume on that login at its next idle point, keeping its session.");
            config.AddCommand<RestartCommand>("restart").WithDescription("Restart a running Claude CLI (<session|pid|repo>) where it is: its Launcher tab restarts it with claude --resume on the same login at its next idle point, keeping its session.");
            config.AddBranch("clis", c =>
            {
                c.SetDescription("Every open Claude CLI and whether /allocate is on in it (the roster the daemon keeps in orchestrator.db).");
                c.SetDefaultCommand<ClisCommand>();
                // A running CLI's own window (M.ORCH-T4982): the one contract SideBar, the Launcher and scripts use.
                c.AddCommand<ClisShowCommand>("show").WithDescription("Open a running CLI's own window (show <session|repo|pid>): a tab in its login's Windows Terminal window running orchestrator attach, through UiHost when it runs. Exit 1 no such CLI, 2 it couldn't open.");
                c.AddCommand<ClisHideCommand>("hide").WithDescription("Close a running CLI's own window (hide <session|repo|pid>); the CLI runs on headless.");
                c.AddCommand<ClisFocusCommand>("focus").WithDescription("Bring a running CLI's own window forward (focus <session|repo|pid>), opening it when it has none.");
                c.AddCommand<ClisStopCommand>("stop").WithDescription("End a running CLI and its CliHost (stop <session|repo|pid>), as its tab's X does; its window closes with it.");
                c.AddCommand<SendKeysCommand>("send-keys").WithDescription("Type TEXT then Enter into an open CLI's input from outside it (TARGET: a pid or repo, orchestrator clis lists both, or machine\\who\\repo or a session or agent id on any mesh machine, M.ORCH-T2809); M.ORCH-T2262. Idle with an empty queue, it types straight in; busy, asking, unknown or with prompts already queued, the text waits in that CLI's prompt queue (prints queued #n, M.ORCH-T3163); --now types it at once regardless.");
                c.AddBranch("queue", q =>
                {
                    q.SetDescription("A CLI's prompt queue in the shared UI state, synced to every mesh node (M.ORCH-T3153): TARGET as send-keys takes it, or a session id; ITEM an item's id or a unique start of it. Exit 1 not in a mesh, 2 no single CLI, 3 the shared database didn't answer, 4 no such item.");
                    q.AddCommand<PromptQueueListCommand>("list").WithDescription("Position, id, state, who queued it and text of each item in TARGET's queue ([[--json]]).");
                    q.AddCommand<PromptQueueAddCommand>("add").WithDescription("Queue TEXT last in TARGET's queue (add <TARGET> <TEXT>).");
                    q.AddCommand<PromptQueueMoveCommand>("move").WithDescription("Move an item (move <TARGET> <ITEM> --before ITEM|--after ITEM|--first|--last), or carry queued items to the end of another CLI's queue in order, images and all (move <TARGET> [[ITEM]] --to <TARGET> [[--repo REPO]] [[--id ITEM]]...: every queued item, those naming REPO, or the ones named; M.ORCH-T5330).");
                    q.AddCommand<PromptQueueEditCommand>("edit").WithDescription("Replace an item's text, keeping its place (edit <TARGET> <ITEM> <TEXT>).");
                    q.AddCommand<PromptQueueCancelCommand>("cancel").WithDescription("Cancel an item before it is sent (cancel <TARGET> <ITEM>).");
                });
            });
            config.AddCommand<HealthWeekCommand>("health").WithDescription("--week: daemon starts, daemon loop deaths, dashboard crashes and CLI crashes over the last 7 days, from the MindAttic.Log database (M.ORCH-T2367).");
            config.AddCommand<SoakCommand>("soak").WithDescription("soak --agents N --hours H [[--mb-per-agent M]]: keeps N cheap fake agents (stubs under unlisted CliHosts, started through NodeAdmission, each holding M MB and restarting every few minutes) running for H hours, samples the node's health every minute to a CSV, and exits 2 if the node crossed its emergency line or a long-running process grew past LeakGrowthMbPerDay / LeakGrowthHandlesPerDay; --verdict <CSV> only judges an earlier run. Spends no LLM usage (M.ORCH-T3152).");
            config.AddCommand<SoakStubCommand>("soak-stub").IsHidden().WithDescription("The soak's fake agent: --mb M --minutes MIN (M.ORCH-T3152).");
            config.AddCommand<UnattendedCommand>("unattended").WithDescription("Each login's unattended state: working, waiting for its 5-hour reset (until when), at its weekly cutoff (until when), locked, off or held by the memory guard, with its cutoffs, what it works and what is queued for it, and /allocate on or off in each CLI; --json writes the dashboard's unattended slice (M.ORCH-T3876).");
            config.AddCommand<FlowCommand>("flow").WithDescription("Flow health from this machine: its processes, its Gateway's mesh links, the peers' summaries, the memory guard and each login's use against its cutoffs, graded and printed as the flow.health rows (worst first); --json writes the slice; reads only (M.ORCH-T4701).");
            config.AddCommand<MemoryCommand>("memory").WithDescription("What each hosted CLI's whole process tree holds (private and working-set MB, by exe), beside the dashboard, the daemon, the hubs and the other MindAttic processes; --json for scripts (M.ORCH-T1733).");
            config.AddBranch("probe", p =>
            {
                p.SetDescription("Health probes (M.ORCH-T1935, docs/HEALTH.md): each takes its readings, grades them against the health lines, publishes a health report on the app bus and prints it; [[--once]] exits with the Nagios code (0 ok, 1 warn, 2 critical, 3 couldn't run), [[--json]] prints health+json, [[--interval <s>]] sets the loop period.");
                p.AddCommand<MachineProbeCommand>("machine").WithDescription("Free RAM, commit charge, kernel handles and each fixed drive's free space (memory:free, memory:commit, memory:handles, disk:free), M.ORCH-T2022.");
                p.AddCommand<LinksProbeCommand>("links").WithDescription("Latencies the daemon depends on: the status stream and one ticket-database read (link:latency probe->daemon, probe->tickets-db) and the daemon's tick so far or last (daemon:tick, s), degraded past the slow-tick line and unhealthy past the pace gates' stale line, M.ORCH-T2032.");
            });
            config.AddCommand<ForemanCommand>("foreman").WithDescription("What this machine's Foreman (the ForemanMode setting: off, watch or on) last decided about each hosted CLI: working, left alone and why, or idle since when with the ticket it would get; and today's idle time past the limit, by reason. --json for the whole row (M.ORCH-T5553).");
            config.AddCommand<BusyCommand>("busy").WithDescription("Whether any Claude CLI on this machine (any login) is still working: mid-turn, a subagent running, an /allocate claim in flight, or holding on a prompt. Exits 1 when any is working or can't be read, 0 when all are idle; the calling CLI is left out. --wait polls until all are idle. run.ps1 runs it before a redeploy (M.ORCH-T873).");
            config.AddBranch("db", d =>
            {
                d.SetDescription("Where the orchestrator's data is kept: SQL Server (its own database beside Prose's) or data/orchestrator.db (SQLite), with each table's rows in both.");
                d.SetDefaultCommand<DbStatusCommand>();
                d.AddCommand<DbMigrateCommand>("migrate").WithDescription("Copy the orchestrator's data from data/orchestrator.db into SQL Server (--server, --database or --connection; the database is created), check every table's row count, then use it on this machine; --replace copies over a database that already holds data.");
                d.AddCommand<DbBackCommand>("back").WithDescription("Copy the data back from SQL Server into data/orchestrator.db and stop using SQL Server on this machine.");
                d.AddCommand<DbCutoverCommand>("cutover").WithDescription("Move this node's store to MindAttic.Orchestrator.<machine> on the mesh server (M.ORCH-T3299, the runbook in docs/MESH_OPERATIONS.md): checks it opens with the sealed mesh login, records every table's rows, backs up the local store to R:\\Backups\\Databases, stops the daemon and the dashboard, runs db back then db migrate --mesh --replace, compares the counts (rolling back on any difference), starts them again and reads back status, budget and database.json; prints a report with no password. Refused without --yes; exit 1 failed or rolled back.");
                d.AddCommand<DbLocalCheckCommand>("local-check").WithDescription("List everything still opening a local database on this machine (M.ORCH-T3230): user sessions on MSSQLSERVER and running LocalDB instances, ConnectionStrings__* variables, Vault Databases entries and database.json naming localdb, ., localhost or 127.0.0.1; names only. Exit 0 only when nothing is found.");
                d.AddCommand<DbProvisionCommand>("provision").WithDescription("Make or reset app_<app> on mindattic-01 as mindattic_provisioner (M.ORCH-T3225): a new password, db_owner in only the --database values (out of every other database), CREATE ANY DATABASE only with --create-databases; the password is sealed in db-app-<app>.json and one Vault Databases entry is written per --entry NAME=DATABASE. Never shown.");
                d.AddCommand<DbHostStoreCommand>("host-store").WithDescription("Make MindAttic.Orchestrator.<machine> on mindattic-01 as mindattic_provisioner (M.ORCH-T3220), collation Latin1_General_100_BIN2, its files under OrchestratorRemoteDataPath, and make the node's mesh_<machine> login db_owner of it only; --machine defaults to this node. Safe to run again.");
                d.AddCommand<DbLoginsCommand>("logins").WithDescription("Audit the app_* and mesh_* logins on mindattic-01 as mindattic_provisioner (M.ORCH-T3227): each one's databases and roles, flagged when it has server roles or a user outside what was provisioned (exit 1), then open each Vault Databases entry on this node and print ok/failed with latency. Never a password.");
                d.AddBranch("admin", a =>
                {
                    a.SetDescription("Admin access to SQL Server on mindattic-01 through the login mindattic_provisioner (M.ORCH-T3219).");
                    a.AddCommand<DbAdminBootstrapCommand>("bootstrap").WithDescription("Make or reset mindattic_provisioner (dbcreator and securityadmin, not sysadmin) over tailscale ssh, as sa with its password read on the server; the new password is made here, sent only on ssh's standard input and sealed as Vault Databases entry mindattic-01-admin. Never shown.");
                    a.AddCommand<DbAdminCheckCommand>("check").WithDescription("Connect as mindattic_provisioner and print the server's version and the login's server roles.");
                });
            });
            // Organizations above people (M.ORCH-T655); org (above) stays about the members of the current one.
            config.AddBranch("orgs", o =>
            {
                o.SetDescription("The organizations the dashboard switches between above the person tabs, each with its people and their logins (each on its own LLM provider); with none added, one org (MindAttic, id default) holds every login.");
                o.SetDefaultCommand<OrgsListCommand>();
                o.AddCommand<OrgsAddCommand>("add").WithDescription("Add an org (add \"Sales\" [[--id sales]]).");
                o.AddCommand<OrgsRenameCommand>("rename").WithDescription("Rename an org (rename <id> \"<name>\"; default is the default org).");
                o.AddCommand<OrgsRemoveCommand>("remove").WithDescription("Remove an org; its logins go back to the default org.");
                o.AddCommand<OrgsMemberCommand>("member").WithDescription("Put a login in an org as a person's (member <org> \"<person>\" <email|global> [[--provider Codex]]), moving it from any other org.");
                o.AddCommand<OrgsUnmemberCommand>("unmember").WithDescription("Take a login out of its org, back to the default one (unmember <email|global> [[--provider Codex]]).");
                o.AddCommand<OrgsRepoCommand>("repo").WithDescription("Which org a repo's tickets belong to, dispatched only to its members' logins (repo <repo> <org>, repo <repo> --default; no repo lists them); a repo not set is the default org's.");
            });
            config.AddCommand<LedgerCommand>("ledger").WithDescription("Every 5-hour window graded against 99%-never-over (ok, under, blind, over) and the record so far; --csv writes it out. Exits 1 if one went over in --days.");
            config.AddCommand<PaceWatchCommand>("pace-watch").WithDescription("Live: the pace gate's calculated delay right now, and every hold or refusal as it happens, so pacing's actual effect on tool calls is visible outside the chat; --interval seconds (1 by default). Ctrl+C to stop.");
            config.AddCommand<RemindCommand>("remind").WithDescription("Save a reminder the daemon texts through Psst when it's due (\"<text>\" --at \"tomorrow 9am\" [[--to <contact>]]); --list, --cancel <id>. " +
                "One that nags until dismissed or a ticket closes (M.ORCH-T1933): add --text \"<text>\" --every 1d [[--until-ticket <ID>]] [[--backoff N]] [[--max-every 7d]]; list [[--all]]; dismiss <id>.");
            config.AddBranch("workspace", w =>
            {
                w.SetDescription("The workspace as a list of repos: export it, or build it on a new machine.");
                w.AddCommand<WorkspaceExportCommand>("export").WithDescription("Write docs\\workspace-repos.json in the workspace root repo from the repos on disk.");
                w.AddCommand<WorkspaceExportContextGateCommand>("export-context-gate").WithDescription("Write the generated context-gate.py (default settings) over MindAttic.Agency's shared/hooks copy and the mindattic-agent-standard mirror, to commit there; --check only compares (M.ORCH-T1605).");
                w.AddCommand<WorkspaceInstallAppsCommand>("install-apps").WithDescription("Run every app's run.ps1 in the workspace (not the orchestrator's own).");
                w.AddCommand<WorkspaceBuildCommand>("build").WithDescription("Clone the workspace root, then every repo it lists, into a folder.");
            });
            config.AddBranch("machine", m =>
            {
                m.SetDescription("Run the Orchestrator on another machine (a VM or HVD) so it doesn't use this one's memory (M.ORCH-T1473, docs/REMOTE_HOST.md). Bare: this machine's role.");
                m.SetDefaultCommand<MachineShowCommand>();
                m.AddCommand<MachineHandoffCommand>("handoff").WithDescription("On the PC, first: push the data to git, write the host kit (--kit <folder>), and stop running the Orchestrator here (role client).");
                m.AddCommand<MachineConnectCommand>("connect").WithDescription("On the PC, last: connect <host> --pin <sha256> --owner-key <key>, the line setup-host.ps1 prints; the dashboard becomes the host's Team Wall. An org member's PC: --member <email> --member-key <key>, the line machine invite prints.");
                m.AddCommand<MachineHostCommand>("host").WithDescription("On the VM (setup-host.ps1 runs it): role host, the gateway on for the network, the firewall opened, the daemon started; prints the connect line.");
                m.AddCommand<MachineStandaloneCommand>("standalone").WithDescription("Everything on this machine again (undoes handoff or host).");
                m.AddCommand<MachinePullCommand>("pull").WithDescription("git pull every repo in the workspace; on a client, refresh the host's tickets too.");
                m.AddCommand<MachineKitCommand>("kit").WithDescription("Write only the host kit to <folder>.");
                m.AddCommand<MachineInviteCommand>("invite").WithDescription("On the host (hub phase 1, M.ORCH-T1640): invite <member>, an active org member, to connect their own PC: mints their member key (never the owner key) and prints their connect line.");
                m.AddCommand<MachineMembersCommand>("members").WithDescription("On the host: every member invited to connect, their key (live or revoked), when the gateway last saw them, and who is connected now.");
                m.AddCommand<MachineRevokeCommand>("revoke").WithDescription("On the host: revoke <member>'s member key; the gateway refuses it and their tokens within a second, and closes their open streams within 10 seconds.");
                m.AddCommand<MachineIsolateCommand>("isolate").WithDescription("On the host (hub phase 2, M.ORCH-T1641): isolate <member> <windows-account> records which Windows account an admin made for that member's CLIs (--clear forgets it); never creates or changes an account.");
                m.AddCommand<MachineStartCommand>("start").WithDescription("On a member's PC (hub phase 2): start <repo> [[--login <email>]] starts a CLI on the host on one of your own logins.");
                m.AddCommand<MachineStopCommand>("stop").WithDescription("On a member's PC (hub phase 2): stop <session> stops one of your own CLIs on the host.");
                m.AddCommand<MachineConsentsCommand>("consents").WithDescription("On a member's PC (hub phase 2): who is asking right now to type into one of your CLIs on the host.");
                m.AddCommand<MachineConsentCommand>("consent").WithDescription("On a member's PC (hub phase 2): consent <id> allow|deny answers one; no answer in time leaves them watching.");
                m.AddCommand<MachineTicketsCommand>("tickets").WithDescription("On a client: run a tickets command on the host (tickets -- <args>); the tickets shim on this PC does it for you.");
            });
            config.AddBranch("milestone", m =>
            {
                m.SetDescription("Milestones and their acceptance checks (M.ORCH-T1684): bare or list shows the active and accepting ones with tickets done and checks passed; forecast shows each one's projected date, token cost and at-risk mark; check runs the build and exists checks; accept <ID> --by <who> runs every check and marks the milestone reached only when all pass.");
                m.SetDefaultCommand<MilestoneListCommand>();
                m.AddCommand<MilestoneListCommand>("list").WithDescription("The active and accepting milestones: tickets done of total, checks passed of total and the date last projected; --json as data.");
                m.AddCommand<MilestoneForecastCommand>("forecast").WithDescription("Each active and accepting milestone's forecast (forecast [[<ID>]], M.ORCH-T1688): tickets and tokens left, the projected date from tickets closed per day, and whether it is at risk (the date slipped past its first forecast, or it grows faster than it closes); --json as data.");
                m.AddCommand<MilestoneCheckCommand>("check").WithDescription("Run the build and exists checks of a milestone (check [[<ID>]], every active and accepting one when none) and record each result with its evidence; exit code 1 when one ran and failed.");
                m.AddCommand<MilestoneAcceptCommand>("accept").WithDescription("The owner asking for every check: accept <ID> --by <who> moves an active milestone into acceptance, runs its build and exists checks, records its sign-off checks as passed, and marks it reached only when every check has passed. It never forces.");
                m.AddCommand<MilestonePendingCommand>("pending").WithDescription("The tickets and epics waiting to join an active or accepting milestone (pending [[<ID>]], M.ORCH-T1685): its scope is locked, so each waits until the owner approves or declines it; --json as data.");
                m.AddCommand<MilestoneApproveCommand>("approve").WithDescription("The owner approving a waiting addition: approve <ID> <ITEM> --by <who> makes the ticket or epic a member of the milestone.");
                m.AddCommand<MilestoneDeclineCommand>("decline").WithDescription("The owner declining a waiting addition: decline <ID> <ITEM> --by <who> [[--reason <text>]] stops it waiting; it never was a member.");
                m.AddCommand<MilestoneStewardCommand>("steward").WithDescription("The milestone steward (steward [[<ID>]], M.ORCH-T1686): files one ticket for each failed build or exists check no open ticket covers and puts it forward for the milestone, and lists the milestone's closed tickets that came back or cite no evidence; --dry-run prints the plan and changes nothing; --json as data.");
            });
            config.AddBranch("branches", b =>
            {
                b.SetDescription("On the remote host: each origin/work/* branch, its isolated build (M.ORCH-T1501, off unless the Vault's RemoteBranchBuilds) and its local test run (M.ORCH-T1637); --ready lists the ones built clean and waiting for a local test run, --returned the ones whose run failed and are back with their work unit, --json as data.");
                b.SetDefaultCommand<BranchesCommand>();
                b.AddCommand<BranchesTestCommand>("test").WithDescription("On the PC (M.ORCH-T1635): run the full suite of some or all queued branches (test [[<branch>...]] [[--repo <name>]], every queued branch when none), each at the head the host built, in a detached worktree (this checkout stays on main), and report pass/fail per branch head back to the host; --list only lists them.");
                b.AddCommand<BranchesFetchCommand>("fetch").WithDescription("On the PC (M.ORCH-T1634): pull the host's ready-to-test queue through its gateway and keep it here; runs no test. The client's Scheduler job runs it every BranchQueueFetchMinutes (Vault) while RemoteBranchBuilds is on; --show prints the last fetch without asking the host.");
                b.AddCommand<BranchesReportCommand>("report").WithDescription("Record a local test run: report <repo> <branch> <head> --pass|--fail [[--note \"<what failed>\"]]. A fail sends the branch back to its work unit (its ticket noted and handed out again) to keep iterating on the same branch; no other branch waits on it.");
                b.AddCommand<BranchesPushedCommand>("pushed").WithDescription("On the remote host, the agent's last step (M.ORCH-T1661): pushed <repo> <branch> <head> marks the branch's ticket as awaiting its test; it stays open, isn't handed out again meanwhile, and the host closes it when it merges the branch into main (a failed run, failed build or merge conflict hands it back).");
                b.AddCommand<BranchesFastForwardCommand>("ff").WithDescription("On the PC, after the host merged a signed-off branch into main (M.ORCH-T1636): fast-forward main in the named repos' checkouts (ff [[<repo>...]], every workspace repo when none), leaving any off main or with changes in the way as they are.");
            });
            config.AddBranch("agents", a =>
            {
                a.SetDescription("Agents by a stable id (M.ORCH-T1744, roadmap Phase 1): each plays a role, runs on a login under a runtime, and is idle, running, paused or terminated. Bare or list shows them.");
                a.SetDefaultCommand<AgentsListCommand>();
                a.AddCommand<AgentsNewCommand>("new").WithDescription("new <role> [[--owner <email>]] [[--runtime claude]] [[--unit <ID>]] [[--id <agt-...>]] writes an idle agent's row; the role is checked against the roles table and MindAttic.Agency\\shared\\roles (--force skips it).");
                a.AddCommand<AgentsListCommand>("list").WithDescription("The agents not retired (--all: those too), filtered by --role and --owner; --json as data.");
                a.AddCommand<AgentsPauseCommand>("pause").WithDescription("pause <id>: an idle or running agent is paused.");
                a.AddCommand<AgentsResumeCommand>("resume").WithDescription("resume <id>: a paused agent goes back to idle.");
                a.AddCommand<AgentsRetireCommand>("retire").WithDescription("retire <id>: the agent is terminated; its row is kept so the id still names it.");
            });
            config.AddBranch("mail", m =>
            {
                m.SetDescription("The agent mailbox (M.ORCH-T1745, roadmap Phase 1): durable, addressed handoffs between agents by their stable ids; the daemon hands an agent's unread mail to its CLI on its next prompt and marks it read. Bare or list shows the unread.");
                m.SetDefaultCommand<MailListCommand>();
                m.AddCommand<MailSendCommand>("send").WithDescription("send <to> \"<body>\" [[--unit <ID>]]: leaves a message for an agent id (agt-...) or a running CLI, of any product, by process id, login, session id or repo folder, signed with this CLI's own agent (MINDATTIC_AGENT_ID), else its login.");
                m.AddCommand<MailListCommand>("list").WithDescription("list [[<agent>]]: the unread mail (--all: the read too), this CLI's own agent's by default (--everyone: every agent's); --json as data.");
                m.AddCommand<MailWhoCommand>("who").WithDescription("who: every running CLI that can take mail, on any login: process id, agent id, login, folder, state.");
            });
            config.AddCommand<MailSendCommand>("tell").WithDescription("tell <to> \"<body>\": leaves another CLI a message, on any login and of any product (mail send's shortcut, M.ORCH-T2704); <to> is a process id, login, repo folder, session id or agent id; orchestrator mail who lists them. One not running here, or written machine:name, goes through the mesh to that machine (M.ORCH-T2717); --wait <seconds> says when it was delivered and read.");
            config.AddCommand<AskCommand>("ask").WithDescription("ask <codex|claude> \"<question>\": puts a question to the other vendor's CLI and prints only its answer (M.ORCH-T5639); it runs headless in this folder (--repo <name|path> for another), can read it and change nothing; --model <id> picks its model, --timeout <seconds> (default 600) stops a run that takes longer.");
            // Let crashes reach the catch below so they're logged, not just printed.
            config.PropagateExceptions();
        });
        return app;
    }
}

internal sealed class StatusCommand : Command<StatusCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--all")]
        [Description("Include dormant repos with no open tickets.")]
        public bool All { get; init; }

        [CommandOption("--json")]
        [Description("Write the snapshot as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var snapshot = new StatusAggregator(OrchestratorOptions.Load(), store, new RateLimitStatusWriter(), Ctx.Lease(store)).Refresh();
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var usage = snapshot.UsageToday;
        AnsiConsole.MarkupLine(
            $"[bold]{snapshot.Repos.Count}[/] repos · [green]{snapshot.Working} working[/] · [yellow]{snapshot.Waiting} waiting[/] · " +
            $"{snapshot.LiveHosts} hosted tabs · {snapshot.OpenTickets} open tickets · " +
            $"tokens today [bold]{Format.Tokens(usage.Total)}[/] ({Format.Tokens(usage.Fresh)} uncached, {Format.Tokens(usage.Output)} out)");
        if (snapshot.Budget is { } b) AnsiConsole.MarkupLine(BudgetCommand.Line(b, snapshot.TakenUtc));
        if (snapshot.Pace is { IsPaced: true } pace) AnsiConsole.MarkupLine(BudgetCommand.PaceLine(pace));
        if (snapshot.Billing is { } billing) BillingCommand.Write(billing, snapshot.TakenUtc);
        foreach (var x in MindAttic.SideBar.Activity.Watchdog.Stuck(snapshot))
            AnsiConsole.MarkupLine($"[red]looks stuck:[/] a session in {Markup.Escape(x.Repo)} is repeating {Markup.Escape(x.Loop.Describe())} since {x.Loop.SinceUtc.ToLocalTime():t}");
        // Tickets whose CLI or tab exited mid-task (M.ORCH-T748), and what the daemon did about them.
        QueueCommand.WriteOrphans(store);

        var table = new Table().Border(TableBorder.Rounded)
            .AddColumns("Repo", "State", "Sessions", "Open", "Last active", "Tokens today");
        foreach (var r in Order(snapshot.Repos).Where(r => settings.All || r.State != RepoState.Dormant || r.OpenTickets.Count > 0))
        {
            var color = r.State switch { RepoState.Working => "green", RepoState.Waiting => "yellow", _ => "grey" };
            table.AddRow(
                Markup.Escape(r.Name),
                $"[{color}]{r.State}[/]",
                Format.Sessions(r),
                r.OpenTickets.Count == 0 ? "" : r.OpenTickets.Count.ToString(),
                Format.Ago(r.LastActivityUtc, snapshot.TakenUtc),
                r.UsageToday.Total == 0 ? "" : Format.Tokens(r.UsageToday.Total));
        }
        AnsiConsole.Write(table);
        foreach (var w in snapshot.Warnings) AnsiConsole.MarkupLine($"[red]![/] {Markup.Escape(w)}");
        return 0;
    }

    internal static IEnumerable<RepoStatus> Order(IEnumerable<RepoStatus> repos) => repos
        .OrderByDescending(r => r.State)
        .ThenByDescending(r => r.LastActivityUtc ?? DateTime.MinValue)
        .ThenByDescending(r => r.OpenTickets.Count)
        .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase);
}

internal sealed class StartCommand : Command<StartCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<REPO>")]
        public string Repo { get; init; } = "";

        [CommandOption("--provider <PROVIDER>")]
        [DefaultValue("Claude")]
        public string Provider { get; init; } = "Claude";

        [CommandOption("--prompt <TEXT>")]
        public string? Prompt { get; init; }

        [CommandOption("--account <EMAIL>")]
        [Description("Run the CLI on this account's own login (signed in first, in the browser, when it has none yet), paced on its own token pool. Without it a Claude CLI goes on the Auto login: a signed-in per-CLI login no CLI runs on yet (most headroom first); when none has room (or settings --auto-login false), the API key while API billing is on, else it isn't started (never the global login, a member's own seat).")]
        public string? Account { get; init; }

        [CommandOption("--ignore-memory")]
        [Description("Start it even while RAM is low (the memory guard holds new CLIs then).")]
        public bool IgnoreMemory { get; init; }

        [CommandOption("--resume <SESSION>")]
        [Description("Reopen a Claude CLI by resuming this conversation (claude --resume <SESSION>), e.g. one cut off by a crash or reboot; --prompt is ignored. Pass --account for the login whose folder holds the session.")]
        public string? Resume { get; init; }

        [CommandOption("--new")]
        [Description("Open a new CLI even when its login is at the CLIs-per-login limit (settings MaxClisPerLogin).")]
        public bool New { get; init; }

        [CommandOption("--window")]
        [Description("Run the CLI under its own CliHost (never as a ChatHost chat) and open its window: a tab in its login's Windows Terminal window running orchestrator attach (M.ORCH-T4982). orchestrator clis show|hide|focus|stop act on it after.")]
        public bool Window { get; init; }

        [CommandOption("--peer <MACHINE>")]
        [Description("The mesh machine that asked for this start through the gateway (M.ORCH-T2616): never signs a login in here, refuses a repo pinned elsewhere, clones a roster repo not on this machine yet, and opens its own CLI even at the CLIs-per-login limit.")]
        public string? Peer { get; init; }
    }

    /// <summary>Where per-CLI logins' folders are; tests point it elsewhere (never the real ~/.claude-accounts).</summary>
    internal static Func<AccountDirs>? DirsOverride { get; set; }

    /// <summary>The live CLIs' config folders the Auto login sees as taken; tests replace it (null reads the context gate).</summary>
    internal static Func<IEnumerable<string?>>? LiveOverride { get; set; }

    /// <summary>Seam: whether API billing is on; null reads the billing mode in force.</summary>
    internal static Func<bool>? BillingOverride { get; set; }

    /// <summary>The CliHost session this run started, when it started one as a terminal (never a chat); orchestrator split reads it
    /// (M.ORCH-T5331).</summary>
    internal TermSessionRecord? Started { get; private set; }

    public override int Execute(CommandContext context, Settings settings)
    {
        var options = OrchestratorOptions.Load();
        var found = new MindAttic.Tickets.Workspace(options.WorkspaceRoot).Find(settings.Repo);
        var repo = found is null ? null : new { found.Name, found.Path };
        // Another mesh machine's start (M.ORCH-T2616) may name a roster repo not cloned here: it is cloned below, before the CLI starts.
        if (repo is null && settings.Peer is not null
            && ProjectRoster.LoadTaggedAsync().GetAwaiter().GetResult().FirstOrDefault(p => p.NotCloned && p.Name.Equals(settings.Repo, StringComparison.OrdinalIgnoreCase)) is { } roster)
            repo = new { roster.Name, roster.Path };
        if (repo is null) { AnsiConsole.MarkupLine($"[red]No repo named {Markup.Escape(settings.Repo)}.[/]"); return 1; }
        if (Ctx.Provider(settings.Provider) is not { } provider) return 1;
        if (settings.Peer is not null && PeerRefusal(repo.Name, settings.Account, dirs: DirsOverride?.Invoke() ?? new AccountDirs()) is { } refused)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(refused)}. Not started.[/]");
            return 1;
        }
        if (settings.Resume is not null && provider != "Claude")
        {
            AnsiConsole.MarkupLine($"[red]--resume resumes a Claude conversation: {Markup.Escape(provider)} has none.[/]");
            return 1;
        }
        string? configDir = null, email = null, pickNote = null;
        var dirs = DirsOverride?.Invoke() ?? new AccountDirs();
        if (settings.Account is not null)
        {
            if (OwnLogin(dirs, settings.Account, provider) is not { } dir) return 1;
            (configDir, email) = (dir.Directory, dir.Email);
        }
        // No --account: the Auto login (M.ORCH-T605) puts it on a per-CLI login no CLI runs on yet, else the global one.
        else if (new LoginPicker(dirs, LiveOverride) { Settings = Ctx.Settings, Allowances = () => WeeklyAllowances.Active(Ctx.Store(), DateTime.UtcNow), Cutoffs = () => UsageCutoffs.Load(Ctx.Store()) }.ForNewTab(provider, Ctx.Settings.AutoLogin, DateTime.UtcNow, out pickNote, Ctx.Settings.WeeklyStopPercent) is { } auto)
            (configDir, email) = (auto.Directory, auto.Email);
        // No login of its own has room: never the global login, a member's own seat (M.ORCH-T747); the API key when billing is on (M.ORCH-T706), else it waits.
        if (settings.Account is null && configDir is null && provider == "Claude"
            && !(BillingOverride?.Invoke() ?? MindAttic.SideBar.Scheduling.Dispatcher.ApiBillingInForce()))
        {
            // Why the picker found none (bughunt 2026-10-27): Auto login off, or its own reason, not only "no room".
            var why = !Ctx.Settings.AutoLogin ? "Auto login is off" : pickNote is { Length: > 0 } note ? note : "no login of its own has room";
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(why)} and API billing is off: not started on the global login (a member's own seat). Pass --account, or switch API billing on.[/]");
            return 1;
        }
        // The CLIs-per-login limit (M.ORCH-T1736): a login's quota caps its throughput, not its CLI count. A mesh peer's start (M.ORCH-T3525)
        // opens its CLI as the dashboard's own start does, which the limit never holds: the peer is never answered ok with no session.
        if (!settings.New && settings.Peer is null && settings.Resume is null && provider == "Claude" && email is not null && Ctx.Settings.MaxClisPerLogin is > 0 and var cap
            && LoginClis.AtLimit(options, email, cap, repo.Name, repo.Path, settings.Prompt) is { } atLimit)
        {
            AnsiConsole.MarkupLine(atLimit.Sent ? Markup.Escape(atLimit.Line) : $"[red]{Markup.Escape(atLimit.Line)}[/]");
            return atLimit.Sent ? 0 : 1;
        }
        if (!settings.IgnoreMemory && MindAttic.SideBar.Activity.NodeAdmission.StartHeld(Ctx.Settings) is { } low)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(low)} Not started (--ignore-memory starts it anyway).[/]");
            return 1;
        }
        // The disk floor (M.ORCH-T1679) has no override: under it, after a self-cleanup, a new CLI is what fills the drive.
        if (MindAttic.SideBar.Activity.DiskGuard.StartHeld(Ctx.Settings) is { } full)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(full)}. Not started.[/]");
            return 1;
        }
        // A missing checkout is cloned and a clean one fast-forwarded, as the dashboard's pane does (M.ORCH-T3524); a dirty or
        // diverged one is left as it is and the CLI starts in it all the same.
        var cloned = RepoCheckout.EnsureLatestAsync(repo.Name, repo.Path, RepoCheckout.RemoteFor(repo.Name),
            new Progress<string>(line => AnsiConsole.MarkupLine($"[grey]{Markup.Escape(line)}[/]"))).GetAwaiter().GetResult();
        if (!cloned.Usable || !Directory.Exists(repo.Path))
        {
            AnsiConsole.MarkupLine($"[red]Couldn't clone {Markup.Escape(repo.Name)}: {Markup.Escape(cloned.Reason ?? "unknown reason")}. Not started.[/]");
            return 1;
        }
        var request = new SessionControl(options).RepoPaneRequest(repo.Name, repo.Path, provider, settings.Resume is null ? settings.Prompt : null, configDir, email,
            resumeSession: settings.Resume);
        if (request.Problem() is { } problem) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem)}[/]"); return 1; }
        // A local Claude start opens as a chat in ChatHost when it runs (M.ORCH-T4864): headless, shown formatted in every window.
        // Another machine's start (its gateway reads the CliHost line below), an elevated one, or ChatHost down starts a terminal.
        // --window (M.ORCH-T4982) always starts a terminal: a chat has no console to show.
        if (provider == "Claude" && settings.Peer is null && !settings.Window && !request.Elevated && request.CommandLine is null)
        {
            try
            {
                var chatId = MindAttic.SideBar.Chats.ChatHostDirect.OpenAsync(new MindAttic.SideBar.Ui.Dashboard.ChatOpenRequest(email ?? "", repo.Path)
                {
                    Prompt = settings.Resume is null && !string.IsNullOrWhiteSpace(settings.Prompt) ? settings.Prompt : null,
                    Resume = settings.Resume,
                    Title = repo.Name,
                }).GetAwaiter().GetResult();
                AnsiConsole.MarkupLine($"{(settings.Resume is null ? "Started" : "Resumed")} [bold]{provider}[/] in {Markup.Escape(repo.Name)} as chat {Markup.Escape(chatId)}" +
                    (email is null ? "" : $" on {Markup.Escape(email)}'s own login") + ".");
                return 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AnsiConsole.MarkupLine($"[grey]ChatHost didn't open it as a chat ({Markup.Escape(ex.Message)}); starting a terminal.[/]");
            }
        }
        // The daemon starts the CliHost (M.ORCH-T5105): engine.cli.start with this tab request, started exactly as given.
        TermSessionRecord started;
        try
        {
            var sessionId = MindAttic.SideBar.Ui.Dashboard.NewCli.StartPaneThroughEngine(Ctx.Store(), request);
            started = TermSessions.Get(sessionId) ?? throw new InvalidOperationException($"The daemon started {sessionId}, but its CliHost isn't registered.");
            Started = started;
        }
        catch (InvalidOperationException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return ex.Message.StartsWith(MindAttic.SideBar.Engine.EngineDirect.StartWaitEnded, StringComparison.Ordinal) ? 124 : 1;
        }
        AnsiConsole.MarkupLine($"{(settings.Resume is null ? "Started" : "Resumed")} [bold]{provider}[/] in {Markup.Escape(repo.Name)}" +
            (email is null ? "" : $" on {Markup.Escape(email)}'s own login") + $" as agent {Markup.Escape(started.AgentId ?? "?")}.");
        Console.Out.WriteLine(TermStartedLine.For(started));
        // Its own window (M.ORCH-T4982), through UiHost once its tab shows up there, else opened here. The CLI runs on either way.
        if (settings.Window)
        {
            var (shown, how) = CliWindows.Show(started, tabWait: TimeSpan.FromSeconds(5));
            AnsiConsole.MarkupLine(shown ? $"[grey]{Markup.Escape(how)}.[/]" : $"[yellow]Its window didn't open: {Markup.Escape(how)}. orchestrator clis show {Markup.Escape(started.Id)} tries again.[/]");
        }
        return 0;
    }

    /// <summary>Why another mesh machine's start (M.ORCH-T2616) can't go ahead here before the local checks run: it names no login, or
    /// one not signed in here as itself (nobody is at this machine for a browser sign-in), or the repo is pinned to another machine or
    /// login. Pins are read when the shared database answers; a claim checks them again.</summary>
    internal static string? PeerRefusal(string repo, string? account, AccountDirs dirs)
    {
        if (AccountDirs.Normalize(account) is not { } email) return "a start from another mesh machine names its login (--account)";
        var dir = dirs.For(email);
        if (MindAttic.SideBar.Billing.ApiKeyPerson.Is(email))
        {
            if (OwnLogins.SignIn(dirs, email, sso: false) is { Ok: false } notReady) return notReady.Message;
        }
        else if (!dir.SignedIn || (dir.SignedInEmail is { } other && !other.Equals(dir.Email, StringComparison.OrdinalIgnoreCase)))
            return $"{email} isn't signed in on this machine; sign it in here first (orchestrator login --account {email})";
        if (MindAttic.SideBar.Mesh.MeshPins.For(Ctx.Settings) is not { } mesh) return null;
        try { return MindAttic.SideBar.Mesh.MeshPins.StartRefusal(mesh.All(), repo, mesh.Machine, email); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { return null; }
    }

    /// <summary>The per-CLI login (M.ORCH-T559) a tab is started on, brought up to date; null (said in red) when it can't be.</summary>
    internal static AccountDir? OwnLogin(AccountDirs dirs, string email, string provider)
    {
        if (provider != "Claude")
        {
            AnsiConsole.MarkupLine($"[red]--account is a Claude login: {Markup.Escape(provider)} has none.[/]");
            return null;
        }
        if (AccountDirs.Normalize(email) is not { } normalized)
        {
            AnsiConsole.MarkupLine($"[red]\"{Markup.Escape(email)}\" isn't an email address: --account takes the account's whole email.[/]");
            return null;
        }
        // A locked login (M.ORCH-T2122, M.ORCH-T2124) never opens, org start included (it's --account under the hood): refused
        // before any sign-in dance, naming the lock.
        if (LoginLocks.Refusal(LoginLocks.Load(Ctx.Store()), normalized, normalized) is { } refusal)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(refusal)}.[/]");
            return null;
        }
        var dir = dirs.For(email);
        // The API key's folder has no claude.ai sign-in: it's made ready from the Vault's key, which its CLIs bill (M.ORCH-T3523).
        if (MindAttic.SideBar.Billing.ApiKeyPerson.Is(normalized))
        {
            if (OwnLogins.SignIn(dirs, normalized, sso: false) is { Ok: false } notReady)
            {
                AnsiConsole.MarkupLine($"[red]No tab opened: {Markup.Escape(notReady.Message)}[/]");
                return null;
            }
            return dir;
        }
        // A folder signed in as another account (M.ORCH-T1881: a /login inside Amy's CLI landed Ryan's OAuth in her folder)
        // would bill that other seat: it's signed in again as itself first, as one with no login is.
        var asOther = dir.SignedIn && dir.SignedInEmail is { } other && !other.Equals(dir.Email, StringComparison.OrdinalIgnoreCase);
        if (!dir.SignedIn || asOther)
        {
            AnsiConsole.MarkupLine(asOther
                ? $"[yellow]{Markup.Escape(dir.Email)}'s login is signed in as {Markup.Escape(dir.SignedInEmail!)}: signing it in as itself first.[/]"
                : $"{Markup.Escape(dir.Email)} has no login of its own yet: signing it in first.");
            var signedIn = LoginCommand.SignInFirst(dirs, dir.Email);
            if (signedIn.Outcome != OwnLoginOutcome.SignedIn)
            {
                AnsiConsole.MarkupLine($"[red]No tab opened: {Markup.Escape(dir.Email)} isn't signed in as itself.[/]");
                return null;
            }
        }
        // Its settings follow ~/.claude's (hooks, statusline) each time a CLI starts on it.
        foreach (var line in dirs.Prepare(dir)) AnsiConsole.MarkupLine($"[grey]{Markup.Escape(line)}[/]");
        return dir;
    }
}

internal sealed class SendCommand : AsyncCommand<SendCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<REPO>")]
        public string Repo { get; init; } = "";

        [CommandArgument(1, "<TEXT>")]
        public string Text { get; init; } = "";

        [CommandOption("--no-submit")]
        [Description("Type the text without pressing Enter.")]
        public bool NoSubmit { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var snapshot = new StatusAggregator(OrchestratorOptions.Load()).Refresh();
        var repo = snapshot.Repos.FirstOrDefault(r => r.Name.Equals(settings.Repo, StringComparison.OrdinalIgnoreCase));
        if (repo is null || repo.Hosts.Count == 0)
        {
            AnsiConsole.MarkupLine($"[red]No Launcher-hosted session for {Markup.Escape(settings.Repo)}.[/]");
            return 1;
        }
        var sent = 0;
        foreach (var h in repo.Hosts)
            // Text and Enter sent together read as a paste and leave the prompt unsent: Enter goes as a keystroke of its own.
            if (settings.NoSubmit ? await SessionControl.SendAsync(h.PipeName, settings.Text, submit: false)
                                  : await SessionControl.SubmitAsync(h.PipeName, settings.Text)) sent++;
        AnsiConsole.MarkupLine($"Delivered to {sent} of {repo.Hosts.Count} session(s).");
        return sent == repo.Hosts.Count ? 0 : 1;
    }
}

internal sealed class BudgetCommand : Command<BudgetCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--block <TOKENS>")]
        [Description("Uncached tokens per 5-hour block (0 clears it: Claude's reported limit, else the learned one, else your peak block).")]
        public string? Block { get; init; }

        [CommandOption("--weekly <TOKENS>")]
        [Description("Uncached tokens per week (0 clears it).")]
        public string? Weekly { get; init; }

        [CommandOption("--weekly-reset <WHEN>")]
        [Description("When the week resets, local time: \"Mon 9:00\", \"Tue 5pm\". \"none\" clears it. Claude's own reported reset comes first; then this, the learned one, or a rolling 7 days.")]
        public string? WeeklyReset { get; init; }

        [CommandOption("--warn <PERCENT>")]
        public int? Warn { get; init; }

        [CommandOption("--pace <ON>")]
        [Description("true or false: cap sessions so spend lands on the target at the reset instead of hitting the limit.")]
        public bool? Pace { get; init; }

        [CommandOption("--target <PERCENT>")]
        [Description("How much of each limit pacing aims to use by the reset (default 98).")]
        public int? Target { get; init; }

        [CommandOption("--week")]
        [Description("The week day by day, and where it ends at this pace.")]
        public bool Week { get; init; }

        [CommandOption("--hits")]
        [Description("List the limit hits the learned limits come from.")]
        public bool Hits { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        WeeklyReset? reset = null;
        if (settings.WeeklyReset is not null && !WeeklyReset.TryParse(settings.WeeklyReset, out reset))
        {
            AnsiConsole.MarkupLine($"[red]Couldn't read \"{Markup.Escape(settings.WeeklyReset)}\"; use a day and a time, like \"Mon 9:00\" or \"Tue 5pm\".[/]");
            return 1;
        }
        if (settings.Target is < 1 or > 100) { AnsiConsole.MarkupLine("[red]--target is a percent from 1 to 100.[/]"); return 1; }
        if (settings.Warn is < 1 or > 100) { AnsiConsole.MarkupLine("[red]--warn is a percent from 1 to 100.[/]"); return 1; }
        // Token counts read as the README and the Settings panel take them: 20M, 500k, 1.5B, or a plain number.
        long? blockTokens = null, weeklyTokens = null;
        if (settings.Block is { } bt) { if (!TokenText.TryParse(bt, out var v)) { AnsiConsole.MarkupLine("[red]--block: a number like 20M, 500k or 0.[/]"); return 1; } blockTokens = v; }
        if (settings.Weekly is { } wt) { if (!TokenText.TryParse(wt, out var v)) { AnsiConsole.MarkupLine("[red]--weekly: a number like 150M, 500k or 0.[/]"); return 1; } weeklyTokens = v; }
        if (settings.Pace is { } paceOn)
        {
            var marked = MindAttic.SideBar.Sessions.PacingSwitch.Set(new MindAttic.SideBar.Sessions.ContextCycler(), paceOn);
            AnsiConsole.MarkupLine(paceOn ? "Pacing: on (the open CLIs' /pacing off marks cleared)." : $"Pacing: /pacing off in the {marked.Count} CLI(s) open now; CLIs opened later are paced.");
        }
        var changed = settings.Block is not null || settings.Weekly is not null || settings.Warn is not null || settings.WeeklyReset is not null ||
            settings.Pace is not null || settings.Target is not null;
        if (changed)
        {
            store.UpdateSettings(s => s with
            {
                BlockBudget = blockTokens is { } bl ? (bl > 0 ? bl : null) : s.BlockBudget,
                WeeklyBudget = weeklyTokens is { } w ? (w > 0 ? w : null) : s.WeeklyBudget,
                WarnPercent = settings.Warn ?? s.WarnPercent,
                WeeklyReset = settings.WeeklyReset is null ? s.WeeklyReset : reset?.ToString(),
                Pacing = settings.Pace ?? s.Pacing,
                PaceTargetPercent = settings.Target ?? s.PaceTargetPercent,
            });
        }

        // The daemon's published copy where there's a fresh one: building here took 40-50s (M.ORCH-T5681). Built when a budget was
        // just changed above, so it shows at once.
        var aggregator = new StatusAggregator(OrchestratorOptions.Load(), store, new RateLimitStatusWriter(), Ctx.Lease(store));
        var snapshot = (changed ? null : aggregator.LatestPublished(DateTime.UtcNow)) ?? aggregator.Refresh(DateTime.UtcNow);
        var b = snapshot.Budget!;
        AnsiConsole.MarkupLine(Line(b, snapshot.TakenUtc));
        if (b.CurrentBlock is { } block) AnsiConsole.MarkupLine(BlockLine(b, block, snapshot.TakenUtc));
        AnsiConsole.MarkupLine($"  today {Format.Tokens(b.Today.Fresh)} uncached ({Format.Tokens(b.Today.CacheRead)} cache reads)");
        AnsiConsole.MarkupLine($"  {WeekLine(b)}");
        AnsiConsole.MarkupLine($"  limits: {Markup.Escape(SourceLine(b))}");
        foreach (var p in snapshot.ProviderUsage.Where(p => p.Provider != Providers.Claude))
            AnsiConsole.MarkupLine($"  {p.Provider}: {Format.Tokens(p.Today.Fresh)} uncached today, {Format.Tokens(p.Week.Fresh)} this week" +
                string.Concat(p.Limits.OrderBy(l => l.Window).Select(l => $" · {l.Window} {l.UsedPercent:0}% (its own count, resets {l.ResetsUtc.ToLocalTime():ddd h:mm tt})")));
        if (snapshot.Pace is { } pace) AnsiConsole.MarkupLine($"  {PaceLine(pace)}");
        if (settings.Hits) WriteHits(b.Calibration);
        if (settings.Week) WriteWeek(Burndown.Compute(b, snapshot.History, snapshot.TakenUtc, snapshot.Account));
        return 0;
    }

    /// <summary>The block's span and burn rate; a time on another day (a block begun before midnight, a reset or limit after it) names its weekday (M.ORCH-T437).</summary>
    public static string BlockLine(BudgetStatus b, UsageBlock block, DateTime nowUtc) =>
        $"  block {Formatting.ResetTime(block.StartUtc, nowUtc)}–{Formatting.ResetTime(block.EndUtc, nowUtc)} · burning {Format.Tokens((long)b.RecentFreshPerHour)}/h now, {Format.Tokens((long)b.FreshPerHour)}/h this block" +
        (b.ProjectedLimitUtc is { } p ? $" · [red]limit at this pace: {Formatting.ResetTime(p, nowUtc)}[/]" : "");

    public static string PaceLine(Pace pace)
    {
        var color = pace.Mode switch { PaceMode.Open => "green", PaceMode.Throttled => "yellow", PaceMode.Coast or PaceMode.Over => "red", _ => "grey" };
        return $"[{color}]pace: {pace.Key}[/] {Markup.Escape(pace.Note)}" + (pace.Advise ? " [grey](running agents are asked to conserve)[/]" : "");
    }

    public static string SourceLine(BudgetStatus b)
    {
        string Of(LimitSource? source, long? limit, LimitKind kind, bool outdated, long? old) => source switch
        {
            LimitSource.Manual => $"{Format.Tokens(limit ?? 0)} (set)",
            LimitSource.Reported => $"{Format.Tokens(limit ?? 0)} (from Claude's own usage percent)",
            LimitSource.Learned => $"{Format.Tokens(limit ?? 0)} (learned from {b.Calibration?.Basis(kind)} limit hits)",
            _ when kind == LimitKind.Weekly && b.WeeklyLedgerPartial => "Claude's percent alone (the token ledger starts at the account switch, part way through the week)",
            _ when outdated => $"relearning (already past the {Format.Tokens(old ?? 0)} learned earlier, with no wall)",
            _ => "none",
        };
        return $"5h {Of(b.BlockLimitIsPeak ? null : b.BlockLimitSource, b.BlockLimit, LimitKind.Session, b.BlockLimitOutdated, b.Calibration?.Learned5h)} · " +
               $"weekly {Of(b.WeeklyLimitSource, b.WeeklyLimit, LimitKind.Weekly, b.WeeklyLimitOutdated, b.Calibration?.LearnedWeekly)}";
    }

    private static void WriteWeek(Burndown w)
    {
        var max = Math.Max(1, w.Days.Max(d => d.Fresh));
        foreach (var (day, fresh) in w.Days)
            AnsiConsole.MarkupLine($"  {day:ddd MM-dd} {new string('█', (int)Math.Round(30.0 * fresh / max)),-30} {Format.Tokens(fresh)}");
        var pace = $"{Format.Tokens((long)(w.PerHour * 24))}/day";
        AnsiConsole.MarkupLine(w switch
        {
            { Limit: null } => $"  [grey]{Format.Tokens(w.Used)} this week at {pace}; no weekly limit known yet, so no projection[/]",
            { RunsOut: true } => $"  [red]at {pace} the weekly limit ({Format.Tokens(w.Limit!.Value)}) runs out {w.ExhaustedUtc!.Value.ToLocalTime():ddd h:mm tt}, before the {w.ResetUtc!.Value.ToLocalTime():ddd h:mm tt} reset[/]",
            _ => $"  [green]at {pace} the week ends with room to spare[/] ({Format.Tokens(w.Used)} of {Format.Tokens(w.Limit!.Value)})",
        });
    }

    private static void WriteHits(LimitCalibration? calibration)
    {
        if (calibration is null || calibration.Observations.Count == 0) { AnsiConsole.MarkupLine("  [grey]no limit hits recorded yet[/]"); return; }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Limit", "Hit", "Reset", "Uncached used", "");
        foreach (var o in calibration.Observations.OrderByDescending(o => o.HitUtc))
            table.AddRow(o.Kind.ToString(), $"{o.HitUtc.ToLocalTime():ddd MM-dd h:mm tt}", $"{o.ResetUtc.ToLocalTime():ddd MM-dd h:mm tt}",
                Format.Tokens(o.FreshUsed), o.Covered ? "" : "[grey]partial: transcripts start later[/]");
        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine($"  [grey]learned = median of the {LimitCalibration.RecentHits} most recent complete hits of each kind[/]");
    }

    public static string WeekLine(BudgetStatus b)
    {
        var used = $"{Format.Tokens(b.Week.Fresh)} uncached" + (b.WeeklyPercent is { } wp ? $" ({wp:0}% of weekly)" : "");
        return b.WeekResetUtc is { } next
            ? $"this week (since {b.WeekStartUtc.ToLocalTime():ddd h:mm tt}) {used} · resets {next.ToLocalTime():ddd h:mm tt}"
            : $"last 7 days {used} [grey]· rolling: set the real reset with --weekly-reset \"Mon 9:00\"[/]";
    }

    /// <param name="nowUtc">When the times are read: one on another day names its weekday (M.ORCH-T437).</param>
    public static string Line(BudgetStatus b, DateTime nowUtc)
    {
        if (b.CurrentBlock is not { } block) return "[grey]budget: no active 5-hour block[/]";
        var used = $"{Format.Tokens(block.Usage.Fresh)} uncached this block, resets {Formatting.ResetTime(block.EndUtc, nowUtc)}";
        if (b.BlockLimitIsPeak)
            return $"[aqua]this block is at {b.BlockPercent:0}% of your heaviest block in 7 days[/] ({used}) [grey]· no budget set: `orchestrator budget --block <tokens>`[/]";
        var color = b.Level switch { BudgetLevel.Over => "red", BudgetLevel.Warn => "yellow", _ => "green" };
        var what = b.BlockLimitSource switch { LimitSource.Learned => "learned 5h limit", LimitSource.Reported => "5h limit (Claude's count)", _ => "5h budget" };
        var wall = b.AtLimitUntilUtc is { } until ? $" [red]· at the {(b.AtLimitKind == LimitKind.Weekly ? "weekly" : "5-hour")} limit until {Formatting.ResetTime(until, nowUtc)}[/]" : "";
        return $"[{color}]budget: {Formatting.FiveHourPercent(b.BlockPercent)} of your {what}[/] ({Format.Tokens(block.Usage.Fresh)} of {Format.Tokens(b.BlockLimit)}; {used}){wall}";
    }
}

internal static class Format
{
    public static string Tokens(long n) => Formatting.Tokens(n);

    public static string Ago(DateTime? utc, DateTime nowUtc) => Formatting.Ago(utc, nowUtc);

    public static string Sessions(RepoStatus r)
    {
        var parts = new List<string>();
        if (r.Hosts.Count > 0) parts.Add(string.Join(", ", r.Hosts.GroupBy(h => h.Provider).Select(g => $"{g.Count()} {g.Key} tab{(g.Count() == 1 ? "" : "s")}")));
        var recent = r.Sessions.Count(s => s.LastWriteUtc >= DateTime.UtcNow.AddMinutes(-30));
        if (recent > 0) parts.Add($"{recent} recent");
        return string.Join(" · ", parts);
    }
}

/// <summary>Spectre's own help with one line at the top of the root help: sidebar is an alias of orchestrator (M.ORCH-T4974).</summary>
internal sealed class AliasNoteHelpProvider(ICommandAppSettings settings) : Spectre.Console.Cli.Help.HelpProvider(settings)
{
    public override IEnumerable<Spectre.Console.Rendering.IRenderable> GetHeader(Spectre.Console.Cli.Help.ICommandModel model, Spectre.Console.Cli.Help.ICommandInfo? command)
    {
        foreach (var part in base.GetHeader(model, command)) yield return part;
        if (command is null)
            yield return new Markup("[grey]sidebar is an alias of orchestrator: either name runs every command below.[/]\n\n");
    }
}
