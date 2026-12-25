using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator mesh deploy --app &lt;repo&gt;[,&lt;repo&gt;...] [--commit &lt;sha&gt;] [--transport auto|mesh|ssh]</c>
/// (M.ORCH-T2739): brings every other online mesh member to this node's build of each app, the nodes in parallel, one line per
/// node as each finishes. <c>ssh</c> runs <c>node update</c>, which has the node build the commit; <c>mesh</c> ships this node's
/// deployed build over the node's mesh link through this machine's gateway (<c>POST /mesh/deploy</c>, M.ORCH-T3798); <c>auto</c>
/// ships it when there is a link and runs <c>node update</c> otherwise. Under <c>mesh.transport</c> mindattic, <c>auto</c> is the
/// link only: the targets are the online roster members whatever their names, and one with no link fails with that reason instead of
/// going over SSH (M.ORCH-T4520). This node's own deploy is never touched; a node that fails is reported with its log.</summary>
internal sealed class MeshDeployCommand : Command<MeshDeployCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--app <repo>")]
        public string App { get; init; } = "";

        [CommandOption("--commit <sha>")]
        public string Commit { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        [CommandOption("--transport <auto|mesh|ssh>")]
        public string Transport { get; init; } = MeshDeployPlan.Auto;

        public override ValidationResult Validate() =>
            MeshDeployPlan.Validate(this) is { } error ? ValidationResult.Error(error) : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (Environment.GetEnvironmentVariable(MeshDeployPlan.SyncVariable) == "1")
        {
            AnsiConsole.MarkupLine($"This deploy was started by a mesh update ({MeshDeployPlan.SyncVariable}=1); it doesn't fan out again.");
            return 0;
        }
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine("[red]This machine isn't in a mesh.[/]"); return 1; }

        var setup = SetupConfig.Current;
        var options = Ctx.Store().LoadSettings();
        var linkOnly = MeshDeployPlan.LinkOnly(options.Gateway.MeshTransport) || options.Gateway.MeshForbidTailscale;
        var transport = linkOnly && settings.Transport == MeshDeployPlan.Auto ? MeshDeployPlan.Mesh : settings.Transport;
        var overLink = transport != MeshDeployPlan.Ssh;
        var builds = new List<(string App, string Commit, string? Folder)>();
        foreach (var app in MeshDeployPlan.Apps(settings.App))
        {
            var commit = settings.Commit.Length > 0 ? settings.Commit : null;
            if (commit is null)
            {
                var sidecar = Path.Combine(setup.AppDir(MeshBuildReport.InstallFolder(app)), ".publish.json");
                var (published, dirty, error) = MeshDeployPlan.ReadSidecar(sidecar);
                if (error is not null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(error)}[/]"); return 1; }
                if (dirty) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(app)} here was built from a dirty tree ({Markup.Escape(published!)}); no other node can build that. Commit, push and redeploy it first.[/]"); return 1; }
                commit = published!;
            }
            if (OnOrigin(Path.Combine(setup.Workspace, app), commit) is { } notOnOrigin)
            { AnsiConsole.MarkupLine($"[red]{Markup.Escape(notOnOrigin)}[/]"); return 1; }
            // Only the build deployed here can go over a link: its folder holds that commit and no other.
            var folder = overLink && MeshDeployPlan.ReadSidecar(Path.Combine(setup.AppDir(MeshBuildReport.InstallFolder(app)), ".publish.json")) is (string deployed, false, _)
                && MeshDeployPlan.SameCommit(deployed, commit) ? setup.AppDir(MeshBuildReport.InstallFolder(app)) : null;
            if (folder is null && transport == MeshDeployPlan.Mesh)
            {
                var instead = settings.Transport == MeshDeployPlan.Mesh ? "or use --transport auto or ssh" : "mesh.transport is mindattic, so --transport auto doesn't fall back to SSH";
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(app)} {Markup.Escape(MeshDeployPlan.Short(commit))} isn't the clean build deployed here, so it can't be shipped over the mesh links; deploy it here first, {instead}.[/]");
                return 1;
            }
            builds.Add((app, commit, folder));
        }

        var (enrolled, unreadable) = KeptNodes.Read();
        if (unreadable is not null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(unreadable)}[/]"); return 1; }
        var members = MeshMembers.For(options, config)!;
        var roster = members.List();
        var plan = MeshDeployPlan.Build(config.Machine, roster, DateTime.SpecifyKind(members.DbNow(), DateTimeKind.Utc), options.MeshPeerStaleSeconds, linkOnly,
            machine => enrolled?.KeeperOf(machine));
        var rids = MeshDeployPlan.Rids(roster);
        var ownRid = MindAttic.SideBar.Platform.Os.CurrentRuntimeId;
        foreach (var skip in plan.Skipped) AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(skip.Node)}: {Markup.Escape(skip.Reason)}[/]");
        if (enrolled?.Any == true) TellKeepers(setup, [.. builds.Select(b => (b.App, b.Commit))]);
        if (plan.Targets.Count == 0) { AnsiConsole.MarkupLine("No other online node to update."); return 0; }

        var logDir = Path.Combine(setup.TempFolder, "MindAttic", "MeshDeploy");
        Directory.CreateDirectory(logDir);
        var exe = Environment.ProcessPath ?? MindAttic.SideBar.Platform.SideBarNames.Cli;
        var timeout = TimeSpan.FromMinutes(Math.Max(1, options.MeshDeployTimeoutMinutes));
        AnsiConsole.MarkupLine($"Updating {plan.Targets.Count} node(s) to {Markup.Escape(string.Join(", ", builds.Select(b => $"{b.App} {MeshDeployPlan.Short(b.Commit)}")))}, {Math.Max(1, options.MeshDeployParallel)} at a time; logs in {Markup.Escape(logDir)}.");

        var local = overLink ? GatewayClient.LocalRemote() : null;
        using var gateway = local is null ? null : new GatewayClient(local);
        var paths = MeshPaths.Reader(options);
        var failed = 0;
        var gate = new object();
        Parallel.ForEach(plan.Targets, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MeshDeployParallel) }, node =>
        {
            var path = paths(node);
            foreach (var (app, commit, folder) in builds)
            {
                MeshDeployPlan.NodeResult? result = null;
                if (linkOnly && path.Path is null)
                    result = new(false, $"{node}: {app} failed: no mesh link to it");
                else if (folder is not null)
                {
                    var rid = rids.GetValueOrDefault(node);
                    var (ridFolder, missing) = MeshDeployPlan.FolderFor(rid, app, commit, folder, setup.ReleaseFolder, ownRid);
                    if (ridFolder is not null)
                    {
                        var (shipped, error) = Ship(gateway, node, app, commit, ridFolder, rid, timeout);
                        // An unreported or stale RID: the node's refusal names what it runs; ship that build once if one was made.
                        if (shipped is { OverLink: true, Ok: false, Rid: { } told } && !string.Equals(told, rid ?? ownRid, StringComparison.OrdinalIgnoreCase))
                        {
                            (ridFolder, missing) = MeshDeployPlan.FolderFor(told, app, commit, folder, setup.ReleaseFolder, ownRid);
                            if (ridFolder is not null) (shipped, error) = Ship(gateway, node, app, commit, ridFolder, told, timeout);
                        }
                        if (missing is null) result = MeshDeployPlan.LinkResult(node, app, commit, shipped, error, transport);
                    }
                    if (missing is not null)
                    {
                        lock (gate) AnsiConsole.MarkupLine($"[yellow]{Markup.Escape($"{node}: {app} skipped: {missing}")}[/]");
                        continue;
                    }
                }
                if (result is null)
                {
                    var log = Path.Combine(logDir, $"{app}-{node}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                    string[] args = ["node", "update", node, "--app", app, "--commit", commit, .. settings.User is { } u ? new[] { "--user", u } : []];
                    var (exit, timedOut) = RunLogged(exe, args, log, timeout);
                    result = MeshDeployPlan.Result(node, app, commit, exit, timedOut, ReadLog(log), log);
                }
                result = MeshDeployPlan.WithPath(result, path);
                lock (gate)
                {
                    if (!result.Ok) failed++;
                    AnsiConsole.MarkupLine(result.Ok ? $"[green]{Markup.Escape(result.Line)}[/]" : $"[red]{Markup.Escape(result.Line)}[/]");
                }
                if (!result.Ok) break;
            }
        });
        return failed == 0 ? 0 : 4;
    }

    /// <summary>Signs a notice of each build with this machine's issuer, which this machine's gateway passes on, so the keepers of the kept
    /// nodes skipped above are asked (M.ORCH-T5007). The nodes this deploy does update don't need it, so it never fails the deploy.</summary>
    private static void TellKeepers(SetupConfig setup, IReadOnlyList<(string App, string Commit)> builds)
    {
        try
        {
            using var issuer = MindAttic.SideBar.Mesh.Transport.MeshCa.LoadIssuer(MindAttic.SideBar.Mesh.Transport.MeshCa.IssuerKeyFile, MindAttic.SideBar.Mesh.Transport.MeshCa.IssuerCertFile);
            if (issuer is null || MindAttic.SideBar.Mesh.Transport.UpdateNotices.Here() is not { } notices)
            {
                AnsiConsole.MarkupLine("[yellow]This machine can't sign for the mesh, so their keepers aren't asked: run mesh deploy on the machine that issues join codes too.[/]");
                return;
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var (app, commit) in builds)
            {
                var (exit, full) = Git(MeshBuildReport.Checkout(setup.Workspace, app), "rev-parse", "--verify", $"{commit}^{{commit}}");
                if (exit != 0) { AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(app)} {Markup.Escape(commit)} has no full commit here, so the keepers aren't asked about it.[/]"); continue; }
                var dir = setup.AppDir(MeshBuildReport.InstallFolder(app));
                var version = MeshBuildReport.ReadSidecar(dir) is { } here && MeshDeployPlan.SameCommit(here.Commit, commit) ? MeshBuildReport.Label(app, dir, here) : null;
                var notice = new MindAttic.SideBar.Mesh.Transport.UpdateNotice(notices.MeshId, app, version ?? MeshDeployPlan.Short(commit), full.Trim().ToLowerInvariant(), now);
                // Said already, word for word: signing it again would only ask every node to take it again.
                if (notices.For(app, now) is { } held && held.Notice.Commit == notice.Commit && held.Notice.Version == notice.Version) continue;
                var refused = notices.Offer(MindAttic.SideBar.Mesh.Transport.SignedUpdateNotice.Sign(notice, issuer), now);
                AnsiConsole.MarkupLine(refused is null ? $"Their keepers are asked about {Markup.Escape(app)} {Markup.Escape(notice.Version)}."
                    : $"[yellow]Their keepers aren't asked about {Markup.Escape(app)}: {Markup.Escape(refused)}.[/]");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            AnsiConsole.MarkupLine($"[yellow]Their keepers aren't asked: {Markup.Escape(ex.Message)}[/]");
        }
    }

    private static (MindAttic.SideBar.Mesh.Transport.DeployResult? Result, string? Error) Ship(GatewayClient? gateway, string node, string app, string commit,
        string folder, string? rid, TimeSpan timeout) =>
        gateway is null ? (null, "this machine's gateway isn't running")
            : gateway.DeployAsync(node, app, commit, 0, folder, timeout, CancellationToken.None, rid).GetAwaiter().GetResult();

    /// <summary>Why <paramref name="commit"/> can't go to the other nodes (they fast-forward to it from origin/main), or null.</summary>
    private static string? OnOrigin(string checkout, string commit)
    {
        if (!Directory.Exists(Path.Combine(checkout, ".git"))) return $"{checkout} isn't a git checkout, so {commit} can't be checked against origin.";
        if (Git(checkout, "fetch", "-q", "origin").Exit != 0) return $"git fetch origin failed in {checkout}.";
        var (exit, output) = Git(checkout, "branch", "-r", "--contains", commit);
        return exit == 0 && MeshDeployPlan.OnOriginMain(output) ? null : $"{commit} isn't on origin/main of {Path.GetFileName(checkout)}; the other nodes can only fast-forward to a pushed commit.";
    }

    private static (int Exit, string Output) Git(string checkout, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(checkout);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git didn't start.");
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        _ = error.Result;
        return (p.ExitCode, output);
    }

    private static (int Exit, bool TimedOut) RunLogged(string exe, IReadOnlyList<string> args, string log, TimeSpan timeout)
    {
        using var writer = new StreamWriter(log, append: false) { AutoFlush = true };
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        using var p = new Process { StartInfo = psi };
        var stdout = new Clixml();
        var stderr = new Clixml();
        DataReceivedEventHandler Write(Clixml clixml) => (_, e) =>
        {
            lock (writer)
                foreach (var line in e.Data is null ? clixml.Flush() : clixml.Line(e.Data)) writer.WriteLine(line);
        };
        p.OutputDataReceived += Write(stdout);
        p.ErrorDataReceived += Write(stderr);
        p.Start();
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            p.WaitForExit();
            return (-1, true);
        }
        p.WaitForExit();
        return (p.ExitCode, false);
    }

    private static string ReadLog(string log)
    {
        try { return File.ReadAllText(log); }
        catch (IOException) { return ""; }
    }
}

/// <summary>The pure parts of <c>mesh deploy</c>: its arguments, which nodes it updates and which it skips and why, and what one node's
/// <c>node update</c> came back with.</summary>
internal static class MeshDeployPlan
{
    internal const string SyncVariable = "MINDATTIC_MESH_SYNC";

    /// <summary><c>--transport</c>'s values: the mesh link when there is one and SSH otherwise, the mesh link only, SSH only.</summary>
    internal const string Auto = "auto", Mesh = "mesh", Ssh = "ssh";

    internal sealed record Skip(string Node, string Reason);

    internal sealed record Plan(IReadOnlyList<string> Targets, IReadOnlyList<Skip> Skipped);

    internal sealed record NodeResult(bool Ok, string Line);

    private static readonly Regex Sha = new("^[0-9A-Fa-f]{7,40}$");
    private static readonly Regex StoppedOn = new(@"\(exit\s+(\d+):\s+([^)]*)\)");
    private static readonly Regex Space = new(@"\s+");

    internal static IReadOnlyList<string> Apps(string apps) =>
        [.. apps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(MeshBuildReport.CoreApp).Distinct(StringComparer.Ordinal)];

    internal static string? Validate(MeshDeployCommand.Settings s)
    {
        var apps = Apps(s.App);
        if (apps.Count == 0) return $"--app names the core app(s) to deploy ({string.Join(", ", NodeUpdate.CoreApps)}).";
        if (apps.FirstOrDefault(a => !NodeUpdate.CoreApps.Contains(a, StringComparer.Ordinal)) is { } bad) return $"--app '{bad}' isn't a core app ({string.Join(", ", NodeUpdate.CoreApps)}).";
        if (s.Commit.Length > 0 && !Sha.IsMatch(s.Commit)) return $"--commit '{s.Commit}' isn't a commit hash (7 to 40 hex digits).";
        if (s.Commit.Length > 0 && apps.Count > 1) return "--commit names one app's commit; give one --app with it, or leave it out to use each app's deployed commit here.";
        if (s.User is { } u && NodeInstall.ValidateUser(u) is { } badUser) return badUser;
        if (s.Transport is not (Auto or Mesh or Ssh)) return $"--transport '{s.Transport}' isn't {Auto}, {Mesh} or {Ssh}.";
        return null;
    }

    /// <summary>Whether two hashes name one commit, either of them possibly abbreviated.</summary>
    internal static bool SameCommit(string a, string b) =>
        a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="result"/> with the path its node is reached over and its latency on its line (M.ORCH-T3892).</summary>
    internal static NodeResult WithPath(NodeResult result, MindAttic.SideBar.Mesh.MeshPaths.PeerPath path) => result with { Line = $"{result.Line} ({path.Over})" };

    /// <summary>One node's line from what this machine's gateway answered to shipping the build over the node's mesh link; null
    /// when nothing was shipped and <paramref name="transport"/> lets <c>node update</c> over SSH take it instead.</summary>
    internal static NodeResult? LinkResult(string node, string app, string commit, MindAttic.SideBar.Mesh.Transport.DeployResult? shipped, string? error, string transport)
    {
        if (shipped is { OverLink: true })
            return shipped.Ok ? new(true, $"{node}: {app} ok over the mesh link, now at {Short(commit)}")
                : new(false, $"{node}: {app} failed over the mesh link: {shipped.Reason ?? $"exit {shipped.Exit}"}");
        return transport == Mesh ? new(false, $"{node}: {app} failed: {error ?? "no mesh link to it"} (--transport mesh)") : null;
    }

    /// <summary>Whether <paramref name="meshTransport"/> (<c>mesh.transport</c>) reaches peers over MindAttic links alone, so a deploy
    /// goes only over a node's link and never falls back to <c>node update</c> over SSH (M.ORCH-T4520).</summary>
    internal static bool LinkOnly(string? meshTransport) => MeshTransportChoice.Normalize(meshTransport) == MeshTransportChoice.MindAttic;

    /// <summary>Every member but <paramref name="self"/> whose heartbeat is within <paramref name="staleSeconds"/> of
    /// <paramref name="nowUtc"/> (the database's clock), by its tailnet name; the offline ones, and any whose name can't be an SSH
    /// target, are skipped with the reason. With <paramref name="linkOnly"/> no node is reached over SSH, so its name isn't checked.</summary>
    /// <param name="keeperOf">The member who keeps the machine of that name (<see cref="KeptNodes.KeeperOf"/>), null for the owner's own. A kept node is never a
    /// target, online or not: it takes no deploy from another machine, and its keeper updates it (M.ORCH-T5007).</param>
    internal static Plan Build(string self, IEnumerable<MeshMembers.Member> members, DateTime nowUtc, int staleSeconds, bool linkOnly = false,
        Func<string, string?>? keeperOf = null)
    {
        var targets = new List<string>();
        var skipped = new List<Skip>();
        foreach (var m in members.OrderBy(m => m.Machine, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(m.Machine, self, StringComparison.OrdinalIgnoreCase)) continue;
            var name = string.IsNullOrWhiteSpace(m.DisplayName) ? m.Machine : m.DisplayName.Trim();
            if ((keeperOf?.Invoke(m.Machine) ?? keeperOf?.Invoke(name)) is { } keeper) skipped.Add(new(name, $"skipped, waiting for its keeper ({keeper}) to update it"));
            else if (MeshCompat.IsStale(DateTime.SpecifyKind(m.LastSeen, DateTimeKind.Utc), nowUtc, staleSeconds)) skipped.Add(new(name, "offline, catches up when it returns"));
            else if (!linkOnly && NodeInstall.ValidateName(name) is not null) skipped.Add(new(name, "its name isn't a tailnet machine name, so it can't be reached over SSH"));
            else targets.Add(name);
        }
        return new(targets, skipped);
    }

    /// <summary>Each member's runtime identifier as its heartbeat reports it (M.ORCH-T4751), by the name <see cref="Build"/> targets it
    /// by; null for a node or schema older than that.</summary>
    internal static IReadOnlyDictionary<string, string?> Rids(IEnumerable<MeshMembers.Member> members)
    {
        var rids = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in members) rids[string.IsNullOrWhiteSpace(m.DisplayName) ? m.Machine : m.DisplayName.Trim()] = string.IsNullOrWhiteSpace(m.RuntimeId) ? null : m.RuntimeId.Trim();
        return rids;
    }

    /// <summary>
    /// The folder holding <paramref name="app"/>'s build of <paramref name="commit"/> for a node that runs <paramref name="rid"/>
    /// (M.ORCH-T4752, docs/electron/cross-platform.md "Mesh deploy"): the build deployed here, <paramref name="deployed"/>, for this
    /// machine's own runtime identifier <paramref name="ownRid"/> or an unknown one (as before runtime identifiers were reported);
    /// otherwise <c>&lt;release folder&gt;\&lt;rid&gt;\&lt;app&gt;</c>, when its <c>.publish.json</c> names that commit, built clean. Null
    /// with why when no such build was made.
    /// </summary>
    internal static (string? Folder, string? Missing) FolderFor(string? rid, string app, string commit, string deployed, string releaseFolder, string ownRid)
    {
        if (string.IsNullOrWhiteSpace(rid) || string.Equals(rid, ownRid, StringComparison.OrdinalIgnoreCase)) return (deployed, null);
        if (!MindAttic.SideBar.Mesh.Transport.DeployChannel.IsRid(rid)) return (null, "the runtime identifier it reports isn't one");
        var folder = Path.Combine(releaseFolder, rid, MeshBuildReport.InstallFolder(app));
        return ReadSidecar(Path.Combine(folder, ".publish.json")) is (string built, false, _) && SameCommit(built, commit)
            ? (folder, null)
            : (null, $"it runs {rid} and no clean {rid} build of {Short(commit)} was made ({folder})");
    }

    /// <summary>The app's deployed commit and whether it was built dirty, from its <c>.publish.json</c>; or why it can't be read.</summary>
    internal static (string? Commit, bool Dirty, string? Error) ReadSidecar(string path)
    {
        if (!File.Exists(path)) return (null, false, $"{path} doesn't exist: deploy the app here first, or give --commit.");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var commit = root.TryGetProperty("commit", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var dirty = root.TryGetProperty("dirty", out var d) && d.ValueKind == JsonValueKind.True;
            return string.IsNullOrWhiteSpace(commit) || !Sha.IsMatch(commit)
                ? (null, dirty, $"{path} names no commit; give --commit.")
                : (commit, dirty, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, false, $"{path} can't be read ({ex.Message}); give --commit.");
        }
    }

    /// <summary>Whether <c>git branch -r --contains</c>'s output lists origin/main.</summary>
    internal static bool OnOriginMain(string branchOutput) =>
        branchOutput.Split('\n').Select(l => l.Trim()).Any(l => l == "origin/main");

    internal static string Short(string commit) => commit.Length > 8 ? commit[..8] : commit;

    /// <summary>One node's line from what its <c>node update</c> came back with: its exit code (<see cref="NodeUpdateCommand"/>'s), whether
    /// it ran past the timeout, and its log, whose "(exit N: step)" names the step update-node-app.ps1 stopped on.</summary>
    internal static NodeResult Result(string node, string app, string commit, int exit, bool timedOut, string log, string logPath)
    {
        if (timedOut) return new(false, $"{node}: {app} failed over SSH: timed out (MeshDeployTimeoutMinutes); log {logPath}");
        if (exit == 0) return new(true, $"{node}: {app} ok over SSH, now at {Short(commit)}");
        var step = exit switch
        {
            1 => "no mesh install key here, or bad arguments",
            2 => "the SSH check failed",
            3 => "couldn't copy the setup scripts",
            4 when StoppedOn.Matches(log) is { Count: > 0 } found => $"exit {found[^1].Groups[1].Value}, {Space.Replace(found[^1].Groups[2].Value, " ").Trim()}",
            4 => "update-node-app.ps1 failed",
            _ => $"exit {exit}",
        };
        return new(false, $"{node}: {app} failed over SSH: {step}; log {logPath}");
    }
}
