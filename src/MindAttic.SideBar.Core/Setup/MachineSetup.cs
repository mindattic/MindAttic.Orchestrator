using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Setup;

/// <summary>
/// Moving the Orchestrator to another machine (M.ORCH-T1473): the steps behind <c>orchestrator machine handoff | connect | host |
/// standalone | pull | kit</c>. The work machine (a VM, an HVD) is the <see cref="MachineRoleKind.Host"/>: it runs the daemon,
/// every CLI and the gateway, and is the one writer of the committed databases. The owner's PC becomes a
/// <see cref="MachineRoleKind.Client"/>: it runs none of it, keeps its databases off the git checkout so every pull is clean,
/// and its dashboard is the host's Team Wall, reached through the host's gateway with the host's owner key (tokens are minted
/// as needed, so the link never lapses). See docs/REMOTE_HOST.md.
/// </summary>
public sealed partial class MachineSetup(Action<string> say, string? workspaceRoot = null)
{
    /// <summary>The name of the inbound firewall rule the host opens for its gateway: the engine's, <c>MindAttic Orchestrator Gateway</c>
    /// (M.ORCH-T4971).</summary>
    public const string FirewallRule = MindAttic.SideBar.Platform.SideBarNames.EngineDisplayName + " Gateway";
    /// <summary>The rule an interim SideBar build added, <c>MindAttic SideBar Gateway</c>, deleted when <see cref="FirewallRule"/> is.</summary>
    public const string LegacyFirewallRule = MindAttic.SideBar.Platform.SideBarNames.DisplayName + " Gateway";

    /// <summary>The kit's manifest file.</summary>
    public const string KitManifest = "kit.json";

    /// <summary>The curated dev-environment manifest (in the repo root and the kit) that setup-host installs (M.ORCH-T1489).</summary>
    public const string DevEnvironmentManifest = "dev-environment.json";

    /// <summary>The kit's double-click launcher for setup-host.ps1.</summary>
    public const string SetupLauncher = "Set up this machine.cmd";

    /// <summary>The commit subject the daemon's database sync uses, so a handoff's commit passes the commit-msg hook.</summary>
    public const string OrchestratorDbSyncSubject = "Sync data/orchestrator.db: the orchestrator's settings, state and history (M.ORCH-T524)";

    private static TimeSpan GitTimeout => Sessions.SessionTimings.MachineSetupGitTimeout;

    /// <summary>The folder holding every project's checkout, which setup clones into and scans.</summary>
    public string WorkspaceRoot { get; } = workspaceRoot ?? OrchestratorOptions.Load().WorkspaceRoot;

    /// <summary>This repo's checkout, MindAttic.Orchestrator, or one under an earlier name while this machine's isn't renamed yet (M.ORCH-T5276).</summary>
    private string OrchestratorRepo => MindAttic.SideBar.Platform.SideBarNames.RepoCheckout(WorkspaceRoot);
    private string TicketsRepo => Path.Combine(WorkspaceRoot, "MindAttic.Tickets");

    // ---- the PC: hand off to the host, then watch it ----

    /// <summary>
    /// Makes this machine a client: copies the orchestrator's and the ticket database's data out of SQL Server into the committed
    /// SQLite files and pushes them (unless <paramref name="pushData"/> is false), so the host starts from everything this
    /// machine knew; writes the kit when <paramref name="kitFolder"/> is given; stops the daemon and the gateway; takes the pace
    /// hooks out; points the ticket tools at a machine-local mirror. Returns false when the data couldn't be pushed (nothing
    /// else changed then, so it can simply be run again).
    /// </summary>
    public bool Handoff(string? kitFolder, bool pushData, string orchestratorExe)
    {
        if (pushData && !PushData(orchestratorExe)) return false;
        if (kitFolder is not null) WriteKit(kitFolder);
        var before = MachineRole.Current;
        new MachineRole { Role = MachineRoleKind.Client, Host = before.IsClient ? before.Host : null, GatewayUrl = before.IsClient ? before.GatewayUrl : null }.Save();
        say("This machine is now a client: it runs no daemon, no pace hooks and no gateway.");
        StopLocalOrchestrator();
        if (AgentGateRemoval.Remove() is { } hooks) say("Pace hooks taken out: " + hooks);
        UseTicketsMirror();
        return true;
    }

    /// <summary>
    /// Points this client's dashboard at its host: the host's gateway (<paramref name="host"/>[:port]) pinned to
    /// <paramref name="pin"/>, with its <paramref name="ownerKey"/> sealed for this Windows user, as the Team Wall remote
    /// <see cref="MachineRole.HostRemoteName"/>. Makes this machine a client first if it isn't one. Returns whether the host
    /// answered.
    /// </summary>
    public Task<bool> ConnectAsync(string host, string pin, string ownerKey, string orchestratorExe) =>
        ConnectCoreAsync(host, pin, ownerKey, null, null, orchestratorExe);

    /// <summary>
    /// Connects an org member's own PC to the central host (hub phase 1, M.ORCH-T1640): as <see cref="ConnectAsync"/>, but with the
    /// <paramref name="memberKey"/> the host's <c>orchestrator machine invite</c> minted for <paramref name="member"/>, so every token
    /// this PC mints is the member's own and the host's ACL decides what it sees (their org's shared sessions, watch only) and which
    /// tickets commands it may run. A PC that isn't a client yet becomes one without pushing its data: it was never the host's
    /// predecessor, so its databases are not the org's. Returns whether the host answered.
    /// </summary>
    public Task<bool> ConnectMemberAsync(string host, string pin, string memberKey, string member, string orchestratorExe) =>
        ConnectCoreAsync(host, pin, null, memberKey, member, orchestratorExe);

    private async Task<bool> ConnectCoreAsync(string host, string pin, string? ownerKey, string? memberKey, string? member, string orchestratorExe)
    {
        var url = GatewayRemotes.NormalizeUrl(host) ?? throw new ArgumentException($"\"{host}\" isn't a host name, address or https URL.");
        var normalizedPin = GatewayRemotes.NormalizePin(pin) ?? throw new ArgumentException("The pin is the gateway certificate's SHA-256: 64 hex characters.");
        var asMember = memberKey is not null;
        var memberEmail = asMember ? Sessions.AccountDirs.Normalize(member) ?? throw new ArgumentException($"\"{member}\" isn't the member's email.") : null;
        if (asMember && !memberKey!.Trim().StartsWith(TermMemberKeys.Prefix, StringComparison.Ordinal))
            throw new ArgumentException($"That isn't a member key (it starts with {TermMemberKeys.Prefix}): run the line the host's orchestrator machine invite printed.");
        if (!MachineTopology.Current.IsClient)
        {
            say(asMember ? "Not a client yet: becoming one first (daemon stopped, hooks out; this PC's data stays its own)."
                : "Not a client yet: handing off first (data pushed, daemon stopped, hooks out).");
            if (!Handoff(null, pushData: !asMember, orchestratorExe)) return false;
        }
        var hostName = new Uri(url).Host;
        new MachineRole { Role = MachineRoleKind.Client, Host = hostName, GatewayUrl = url, Member = memberEmail }.Save();

        // The client's own store now: never the checkout's copy (OrchestratorDb.StatePath).
        var store = new JsonStore();
        var remote = new GatewayRemote
        {
            Name = MachineRole.HostRemoteName,
            Person = $"Host ({hostName})",
            Url = url,
            CertSha256 = normalizedPin,
            SealedOwnerKey = ownerKey is null ? null : GatewayRemotes.Seal(ownerKey),
            SealedMemberKey = memberKey is null ? null : GatewayRemotes.Seal(memberKey),
            Member = memberEmail,
        };
        Mesh.MeshJoin.Keep(store, remote);
        say($"The dashboard now opens {hostName}'s Team Wall ({url}).");
        InstallTicketsShim(orchestratorExe);

        using var client = new Sessions.GatewayClient(remote);
        var listing = await client.ListAsync(CancellationToken.None).ConfigureAwait(false);
        if (listing.Online && asMember) say($"Connected as {memberEmail}: you can watch {listing.Sessions.Count} shared CLI session(s) of your org on {hostName}.");
        else if (listing.Online) say($"Connected: {hostName} has {listing.Sessions.Count} CLI session(s) running.");
        else say($"Saved, but {hostName} didn't answer: {listing.Problem}. Check the VM is on, that its daemon runs (orchestrator machine there) and that port {new Uri(url).Port} is open.");
        return listing.Online;
    }

    /// <summary>Back to everything on this machine: role standalone, the ticket tools on the checkout again, the daemon started
    /// (which puts the hooks back).</summary>
    public void Standalone(Installer installer)
    {
        new MachineRole { Role = MachineRoleKind.Standalone }.Save();
        if (Environment.GetEnvironmentVariable(TicketsDbVar, EnvironmentVariableTarget.User) is { Length: > 0 })
        {
            Environment.SetEnvironmentVariable(TicketsDbVar, null, EnvironmentVariableTarget.User);
            say($"{TicketsDbVar} cleared: the ticket tools use the checkout's database again (new terminals).");
        }
        RemoveTicketsShim();
        StartDaemon(installer);
        say("This machine is standalone again. Run orchestrator db migrate to go back to SQL Server, if it used one.");
    }

    // ---- the VM: become the host ----

    /// <summary>
    /// Makes this machine the host: role host, the gateway on and listening on <paramref name="bind"/> with a certificate naming
    /// this machine, the firewall opened for it (when elevated), the daemon started, and the line to run on the PC returned.
    /// </summary>
    public async Task<string?> HostAsync(Installer installer, string bind, int? port)
    {
        new MachineRole { Role = MachineRoleKind.Host }.Save();
        var store = new JsonStore();
        var machineNames = MachineNames();
        GatewaySettings gateway = new();
        store.UpdateSettings(s =>
        {
            var names = s.Gateway.DevCertNames.Concat(machineNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            gateway = s.Gateway with { Enabled = true, Bind = bind, Port = port ?? s.Gateway.Port, DevCertNames = names };
            return s with { Gateway = gateway };
        });
        say($"Gateway on: https://{bind}:{gateway.Port}, certificate for {string.Join(", ", gateway.DevCertNames)}.");
        OpenFirewall(gateway.Port);
        // The gateway lists only shared sessions; on the owner's own host every CLI is the owner's to watch from the PC.
        if (TermBroadcast.Update(b => b with { ShareAll = true }) is null) say("Couldn't turn on sharing every session (orchestrator broadcast share all).");
        else say("Every CLI on this host is shared with your PC's Team Wall.");
        StartDaemon(installer);

        say("Waiting for the daemon to start the gateway…");
        TermGatewayStatus? running = null;
        for (var i = 0; i < 90 && (running = TermGateway.Running()) is null; i++) await Task.Delay(1000).ConfigureAwait(false);
        if (running is null)
        {
            say("The gateway isn't up yet. Once it is, orchestrator machine prints the line for your PC.");
            return null;
        }
        return ConnectLine(running);
    }

    /// <summary>The command the PC runs to watch this host, or null when this machine's gateway isn't running.</summary>
    public static string? ConnectLine(TermGatewayStatus? running = null)
    {
        running ??= TermGateway.Running();
        if (running is null) return null;
        var key = TermGatewayTokens.Base64Url(TermGatewayTokens.LoadOrCreateKey(TermGateway.DefaultDirectory, TermGatewayTokens.OwnerKeyFile));
        var host = Environment.MachineName.ToLowerInvariant();
        var hostPort = running.Port == TermGateway.DefaultPort ? host : $"{host}:{running.Port}";
        return $"orchestrator machine connect {hostPort} --pin {running.CertSha256} --owner-key {key}";
    }

    /// <summary>The command an org member runs on their own PC to connect to this host with <paramref name="memberKey"/> (hub
    /// phase 1, M.ORCH-T1640), or null when this machine's gateway isn't running.</summary>
    public static string? MemberConnectLine(string member, string memberKey, TermGatewayStatus? running = null)
    {
        running ??= TermGateway.Running();
        if (running is null) return null;
        var host = Environment.MachineName.ToLowerInvariant();
        var hostPort = running.Port == TermGateway.DefaultPort ? host : $"{host}:{running.Port}";
        return $"orchestrator machine connect {hostPort} --pin {running.CertSha256} --member {member} --member-key {memberKey}";
    }

    /// <summary>This machine's names and addresses for the gateway's certificate: its name, its DNS name, and every IPv4 address
    /// of an interface that's up.</summary>
    public static IEnumerable<string> MachineNames()
    {
        yield return Environment.MachineName.ToLowerInvariant();
        string? fqdn = null;
        try { fqdn = Dns.GetHostEntry(Environment.MachineName).HostName; }
        catch (SocketException ex) { OrchestratorLog.For("MachineSetup").Debug(ex, "The DNS lookup of this machine's FQDN failed; only the short name is used"); }
        if (fqdn is { Length: > 0 } && !fqdn.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) yield return fqdn.ToLowerInvariant();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)) yield return a.Address.ToString();
        }
    }

    // ---- either: pull, kit ----

    /// <summary>
    /// <c>git pull --ff-only</c> in the workspace root and every repo under it, a few at once; a repo with local changes in the way
    /// or off <c>main</c> is skipped and named. On a client the ticket mirror is then refreshed from the pulled database. Returns
    /// the number of repos that failed or were skipped.
    /// </summary>
    public async Task<int> PullAsync(int parallel = 6)
    {
        var repos = new[] { WorkspaceRoot }
            .Concat(Directory.Exists(WorkspaceRoot) ? Directory.EnumerateDirectories(WorkspaceRoot) : [])
            .Where(d => Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git")))
            .ToList();
        var problems = 0;
        var gate = new SemaphoreSlim(parallel);
        var tasks = repos.Select(async repo =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var r = await Task.Run(() => Run("git", ["-C", repo, "pull", "--ff-only", "-q"], GitTimeout)).ConfigureAwait(false);
                var name = repo == WorkspaceRoot ? "(workspace root)" : Path.GetFileName(repo);
                if (r.Code != 0)
                {
                    Interlocked.Increment(ref problems);
                    say($"  {name}: not pulled: {FirstLine(r.Output)}");
                }
                else if (!string.IsNullOrWhiteSpace(r.Output)) say($"  {name}: {FirstLine(r.Output)}");
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        say($"Pulled {repos.Count - problems} of {repos.Count} repos.");
        if (!MachineTopology.Current.UsesLocalTicketsDb) RefreshTicketsMirror();
        return problems;
    }

    /// <summary>
    /// Writes the host kit to <paramref name="folder"/>: <c>C:\LocalNuGet</c> (the packages only this machine has, which every
    /// MindAttic app restores from), the app-level settings with no secrets (Vault Global and the Orchestrator's Vault tab),
    /// <c>setup-host.ps1</c> with <see cref="DevEnvironmentManifest"/> and its double-click <see cref="SetupLauncher"/>, and
    /// <see cref="KitManifest"/> (where it came from, the workspace, the git identity).
    /// </summary>
    public void WriteKit(string folder)
    {
        Directory.CreateDirectory(folder);
        var feed = @"C:\LocalNuGet";
        if (Directory.Exists(feed))
        {
            var copied = CopyNewer(feed, Path.Combine(folder, "LocalNuGet"), "*.nupkg");
            say($"Kit: {copied} package(s) copied from {feed}.");
        }
        else say($"Kit: no {feed} here; the host will have only what nuget.org has.");

        var settings = Path.Combine(folder, "settings");
        Directory.CreateDirectory(settings);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        CopyIfExists(Path.Combine(roaming, "MindAttic", "Global", "settings.json"), Path.Combine(settings, "Global.settings.json"));
        CopyIfExists(Path.Combine(local, "MindAttic", "Orchestrator", "settings.json"), Path.Combine(settings, "Orchestrator.settings.json"));

        var script = Path.Combine(OrchestratorRepo, "setup-host.ps1");
        CopyIfExists(script, Path.Combine(folder, "setup-host.ps1"));
        CopyIfExists(Path.Combine(OrchestratorRepo, "setup-common.ps1"), Path.Combine(folder, "setup-common.ps1"));
        // The dev environment setup-host installs (M.ORCH-T1489), and the one file to double-click on the new machine.
        CopyIfExists(Path.Combine(OrchestratorRepo, DevEnvironmentManifest), Path.Combine(folder, DevEnvironmentManifest));
        File.WriteAllText(Path.Combine(folder, SetupLauncher),
            "@echo off\r\nrem Sets this machine up as the MindAttic dev environment and Orchestrator host (M.ORCH-T1489). Double-click it; don't run it as administrator.\r\n" +
            "powershell.exe -NoProfile -NoExit -ExecutionPolicy Bypass -File \"%~dp0setup-host.ps1\" -Kit \"%~dp0.\"\r\n",
            new UTF8Encoding(false));

        var manifest = new
        {
            Kind = "MindAttic.Orchestrator host kit",
            SourceMachine = Environment.MachineName,
            CreatedUtc = DateTime.UtcNow,
            WorkspaceRoot,
            RootRemote = WorkspaceBootstrap.Load(WorkspaceRoot)?.Root,
            GitUserName = GitConfig("user.name"),
            GitUserEmail = GitConfig("user.email"),
        };
        File.WriteAllText(Path.Combine(folder, KitManifest), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        say($"Kit written to {folder}. Copy the folder to the new machine and double-click {SetupLauncher} there (as a normal user, not administrator); or, from a normal PowerShell: powershell -ExecutionPolicy Bypass -File \"<kit>\\setup-host.ps1\" -Kit \"<kit>\"");
    }

    // ---- the pieces ----

    /// <summary>The folder of the client's <c>tickets</c> shim, first on the user PATH.</summary>
    public static string ShimDirectory => Path.Combine(MachineRole.Directory, "client", "bin");

    /// <summary>
    /// Puts a <c>tickets</c> shim first on the user PATH (M.ORCH-T1479): <c>tickets.cmd</c> for cmd and PowerShell, and an
    /// extensionless script for Git Bash (which Claude Code's Bash tool runs), both handing the arguments to
    /// <c>orchestrator machine tickets --</c>, which runs them on the host. So every tickets command on this PC, an agent's
    /// included, reads and writes the host's tickets.
    /// </summary>
    private void InstallTicketsShim(string orchestratorExe)
    {
        var installed = Term.SetupConfig.Current.OrchestratorCli;
        var exe = File.Exists(installed) ? installed : orchestratorExe;
        Directory.CreateDirectory(ShimDirectory);
        File.WriteAllText(Path.Combine(ShimDirectory, "tickets.cmd"), $"@\"{exe.Replace("%", "%%")}\" machine tickets -- %*\r\n@exit /b %ERRORLEVEL%\r\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(ShimDirectory, "tickets"), $"#!/bin/sh\nexec '{exe.Replace('\\', '/').Replace("'", "'\\''")}' machine tickets -- \"$@\"\n", new UTF8Encoding(false));
        var parts = ReadUserPath().Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.TrimEnd('\\').Equals(ShimDirectory, StringComparison.OrdinalIgnoreCase));
        WriteUserPath(string.Join(';', new[] { ShimDirectory }.Concat(parts)));
        say($"tickets on this PC now runs on the host (shim in {ShimDirectory}, first on your PATH; new terminals pick it up).");
    }

    private void RemoveTicketsShim()
    {
        var parts = ReadUserPath().Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.RemoveAll(p => p.TrimEnd('\\').Equals(ShimDirectory, StringComparison.OrdinalIgnoreCase)) > 0)
            WriteUserPath(string.Join(';', parts));
        try { if (Directory.Exists(ShimDirectory)) Directory.Delete(ShimDirectory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { OrchestratorLog.For("MachineSetup").Warning(ex, "Removing the tickets shim directory failed; contained"); }
        say("tickets runs on this machine again.");
    }

    // The raw REG_EXPAND_SZ value: Environment's User Path is expanded and written back as REG_SZ, freezing %VARS% (M.ORCH-T2297).
    private static string ReadUserPath()
    {
        if (!OperatingSystem.IsWindows()) return "";
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
    }

    private static void WriteUserPath(string value)
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var key = Registry.CurrentUser.CreateSubKey("Environment"))
            key.SetValue("Path", value, RegistryValueKind.ExpandString);
        SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment", SmtoAbortIfHung, 5000, out _);
    }

    private static readonly IntPtr HwndBroadcast = new(0xffff);
    private const uint WmSettingChange = 0x001A, SmtoAbortIfHung = 0x0002;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeoutMs, out IntPtr result);

    /// <summary>A client of the host's gateway (hub phase 2, M.ORCH-T1641: starting, stopping and consenting from a member's PC), or
    /// null when this machine isn't a client connected to a host. The caller disposes it.</summary>
    public static Sessions.GatewayClient? HostClient()
    {
        if (!MachineTopology.Current.IsClient) return null;
        return GatewayRemotes.Find(new JsonStore().LoadSettings().Gateway, MachineRole.HostRemoteName) is { } remote ? new Sessions.GatewayClient(remote) : null;
    }

    /// <summary>
    /// Runs a tickets command on the host (M.ORCH-T1479), in the workspace folder <paramref name="currentDirectory"/> is in.
    /// A <c>--description-file</c> is read here and sent as <c>--description</c>, since the host can't see this machine's files.
    /// </summary>
    public async Task<(int ExitCode, string Output)> RunTicketsOnHostAsync(IReadOnlyList<string> args, string currentDirectory, CancellationToken ct)
    {
        var store = new JsonStore();
        if (!MachineTopology.Current.UsesTicketsShim || GatewayRemotes.Find(store.LoadSettings().Gateway, MachineRole.HostRemoteName) is not { } remote)
            return (1, "This machine isn't connected to a host (orchestrator machine connect).");
        var sent = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--description-file" && i + 1 < args.Count)
            {
                var file = Path.GetFullPath(args[++i], currentDirectory);
                if (!File.Exists(file)) return (1, $"No such file: {file}");
                sent.Add("--description");
                sent.Add(File.ReadAllText(file));
                continue;
            }
            sent.Add(args[i]);
        }
        string? relative = null;
        var root = Path.GetFullPath(WorkspaceRoot);
        var here = Path.GetFullPath(currentDirectory);
        // Inside the workspace only: a sibling sharing its name's start (D:\Projects\MindAttic.worktrees) isn't in it.
        var trimmed = root.TrimEnd(Path.DirectorySeparatorChar);
        if (here.Equals(trimmed, StringComparison.OrdinalIgnoreCase) || here.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            relative = Path.GetRelativePath(root, here);
        using var client = new Sessions.GatewayClient(remote);
        return await client.RunTicketsAsync(sent, relative == "." ? null : relative, ct).ConfigureAwait(false);
    }


    private const string TicketsDbVar = "MINDATTIC_TICKETS_DB";

    /// <summary>Copies SQL Server's data back into the committed SQLite files and pushes them, for both databases.</summary>
    private bool PushData(string orchestratorExe)
    {
        say("Copying the orchestrator's data into data/orchestrator.db (orchestrator db back)…");
        var back = Run(orchestratorExe, ["db", "back"], Sessions.SessionTimings.MachineSetupDbBackTimeout);
        say("  " + FirstLine(back.Output));
        if (back.Code != 0) { say("orchestrator db back failed; nothing was changed. Fix it and run this again."); return false; }
        if (!CommitAndPush(OrchestratorDb.RepoOf(OrchestratorDb.DefaultPath(WorkspaceRoot)) ?? OrchestratorRepo, [OrchestratorDb.RelativePath, OrchestratorDb.DumpRelativePath], OrchestratorDbSyncSubject)) return false;

        say("Copying the ticket data into data/Tickets.db (tickets db server back), then tickets db sync…");
        var tickets = Run("tickets", ["db", "server", "back"], Sessions.SessionTimings.MachineSetupDbBackTimeout);
        say("  " + FirstLine(tickets.Output));
        var sync = Run("tickets", ["db", "sync"], Sessions.SessionTimings.MachineSetupDbSyncTimeout);
        say("  " + FirstLine(sync.Output));
        if (sync.Code != 0) { say("tickets db sync didn't push; run it again (tickets db sync) before setting up the host."); return false; }
        return true;
    }

    private bool CommitAndPush(string repo, string[] files, string subject)
    {
        if (!Directory.Exists(repo)) { say($"No {repo}; nothing to push."); return true; }
        // Agents keep uncommitted edits in this checkout: the commit goes onto origin/main without a merge, reset or checkout here (M.ORCH-T2856).
        var outcome = GitPlumbingCommit.CommitFilesTo(ProcessRunner.Default, repo, "main", files, subject, GitTimeout, out var message);
        if (outcome == GitPlumbingOutcome.Failed) { say($"Couldn't push {string.Join(", ", files)} from {Path.GetFileName(repo)}: {FirstLine(message)}"); return false; }
        say(outcome == GitPlumbingOutcome.Pushed ? $"Pushed {string.Join(" and ", files)} from {Path.GetFileName(repo)}." : $"{string.Join(" and ", files)} already on origin/main.");
        return true;
    }

    /// <summary>Stops this machine's daemon, dashboard and gateway. Its hosted CLIs (CliHost) keep running.</summary>
    private void StopLocalOrchestrator()
    {
        new Installer().StopInstalledCopies();
        foreach (var p in MindAttic.SideBar.Platform.SideBarNames.Both(Path.GetFileNameWithoutExtension(TermGateway.ExeName)).SelectMany(Process.GetProcessesByName))
        {
            try { p.Kill(); p.WaitForExit(3000); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
        TermGateway.DeleteStatus();
        say("Stopped this machine's daemon, dashboard and gateway (CLIs already running keep going).");
    }

    private void StartDaemon(Installer installer)
    {
        if (!File.Exists(installer.InstalledDaemonExe)) { say($"No installed {installer.InstalledDaemonExe} yet: run.ps1 installs it."); return; }
        try { say(installer.EnsureDaemon(installer.InstalledDaemonExe) ?? "The daemon is running."); }
        catch (InvalidOperationException ex) { say(ex.Message); }
    }

    private void OpenFirewall(int port)
    {
        foreach (var name in new[] { FirewallRule, LegacyFirewallRule })
        {
            var rule = Run("netsh", ["advfirewall", "firewall", "show", "rule", $"name={name}"], Sessions.SessionTimings.MachineSetupNetshTimeout);
            if (rule.Code == 0 && rule.Output.Contains(name, StringComparison.OrdinalIgnoreCase))
                Run("netsh", ["advfirewall", "firewall", "delete", "rule", $"name={name}"], Sessions.SessionTimings.MachineSetupNetshTimeout);
        }
        var add = Run("netsh", ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=in", "action=allow", "protocol=TCP", $"localport={port}"], Sessions.SessionTimings.MachineSetupNetshTimeout);
        say(add.Code == 0 ? $"Firewall: inbound TCP {port} allowed." : $"Firewall: couldn't open TCP {port} (run as administrator, or setup-host.ps1 does it): {FirstLine(add.Output)}");
    }

    /// <summary>Points the ticket tools (MindAttic.Tickets reads <c>MINDATTIC_TICKETS_DB</c>) at a machine-local mirror of the
    /// host's ticket database, so they never write the checkout's copy, which the host commits.</summary>
    private void UseTicketsMirror()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MachineRole.ClientTicketsDb)!);
        RefreshTicketsMirror();
        Environment.SetEnvironmentVariable(TicketsDbVar, MachineRole.ClientTicketsDb, EnvironmentVariableTarget.User);
        say($"Ticket tools read {MachineRole.ClientTicketsDb}, refreshed from the host's commits on every orchestrator machine pull (new terminals pick it up).");
    }

    /// <summary>Copies the pulled <c>data/Tickets.db</c> over the mirror. A mirror changed here since the last copy (a ticket
    /// written on this machine) is kept beside it first, and said: the host's database is the one that counts.
    /// <paramref name="mirror"/> defaults to <see cref="MachineRole.ClientTicketsDb"/>.</summary>
    internal void RefreshTicketsMirror(string? mirror = null)
    {
        var source = Path.Combine(TicketsRepo, "data", "Tickets.db");
        mirror ??= MachineRole.ClientTicketsDb;
        var stamp = mirror + ".copied";
        if (!File.Exists(source)) return;
        try
        {
            // A missing stamp can't say "unchanged": it means either there's nothing to back up yet (mirror doesn't exist
            // either) or this machine has never successfully copied before (e.g. local writes made in Standalone mode,
            // about to be overwritten for the first time as a client) - back it up in that case too, not just a confirmed
            // change, so those writes are never silently lost.
            // Writes still only in the WAL haven't moved the main file's mtime (M.ORCH-T2297), so it is checkpointed first. SQLite
            // keeps the WAL file while anything holds the mirror open, so its length says nothing about what is left in it.
            var pending = HasPendingWal(mirror);
            if (File.Exists(mirror) && (!File.Exists(stamp) || pending || File.GetLastWriteTimeUtc(mirror).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) != File.ReadAllText(stamp).Trim()))
            {
                var kept = Path.ChangeExtension(mirror, $".local-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                File.Copy(mirror, kept, overwrite: true);
                if (File.Exists(mirror + "-wal")) File.Copy(mirror + "-wal", kept + "-wal", overwrite: true);
                say($"Tickets written on this machine since the last pull were kept in {kept}; the host's tickets replace them. File them on the host.");
            }
            // Copied beside it first, so a copy that fails partway leaves the old mirror and its WAL whole.
            var fresh = mirror + ".tmp";
            File.Copy(source, fresh, overwrite: true);
            // The old mirror's WAL and shared-memory index would otherwise be replayed over the fresh copy and corrupt it.
            try
            {
                foreach (var sidecar in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(mirror + sidecar)) File.Delete(mirror + sidecar);
                File.Move(fresh, mirror, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && IsSqlite(mirror) && IsSqlite(fresh))
            {
                // Held open by a ticket tool: SQLite writes the new content through its own locks instead.
                using (var from = OpenMirror(fresh))
                using (var to = OpenMirror(mirror))
                    from.BackupDatabase(to);
                HasPendingWal(mirror);
                File.Delete(fresh);
            }
            File.WriteAllText(stamp, File.GetLastWriteTimeUtc(mirror).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { say($"The ticket mirror couldn't be refreshed (in use?): {ex.Message}"); }
    }

    /// <summary>Checkpoints the mirror's WAL into its main file and says whether writes are left that only the WAL holds.
    /// A WAL that can't be checkpointed counts as holding them.</summary>
    private static bool HasPendingWal(string mirror)
    {
        var wal = new FileInfo(mirror + "-wal");
        if (!wal.Exists || wal.Length == 0) return false;
        if (!IsSqlite(mirror)) return true;
        try
        {
            using var connection = OpenMirror(mirror);
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            using var row = command.ExecuteReader();
            // busy, frames in the WAL, frames moved into the main file
            return !row.Read() || row.GetInt64(1) > row.GetInt64(2) || (row.GetInt64(0) != 0 && row.GetInt64(1) < 0);
        }
        catch (SqliteException) { return true; }
    }

    private static SqliteConnection OpenMirror(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>Whether the file starts with SQLite's header; opening anything else could discard the sidecars beside it.</summary>
    private static bool IsSqlite(string path)
    {
        if (!File.Exists(path)) return false;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[15];
        return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && header.AsSpan().SequenceEqual("SQLite format 3"u8);
    }

    private static int CopyNewer(string from, string to, string pattern)
    {
        Directory.CreateDirectory(to);
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(from, pattern, SearchOption.TopDirectoryOnly))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) continue;
            File.Copy(file, target, overwrite: true);
            copied++;
        }
        return copied;
    }

    private static void CopyIfExists(string from, string to)
    {
        if (File.Exists(from)) File.Copy(from, to, overwrite: true);
    }

    private static string? GitConfig(string key) => Run("git", ["config", "--global", key], TimeSpan.FromSeconds(10)) is { Code: 0 } r ? r.Output.Trim() : null;

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

    private static bool pyodbcChecked;

    /// <summary>Installs pyodbc into the user's Python (<c>pip install --user pyodbc</c>) once per process when it is missing,
    /// so the hooks reach the SQL Server store (M.ORCH-T5096). Returns what it did, or null when it was in place or there is no
    /// Python; a failed install is said and the hooks keep running on their files.</summary>
    public static string? EnsurePyodbc()
    {
        if (pyodbcChecked) return null;
        pyodbcChecked = true;
        var probe = Run("python", ["-c", "import pyodbc"], TimeSpan.FromSeconds(30));
        if (probe.Code is 0 or -1) return null; // in place, or no Python to run the hooks

        var install = Run("python", ["-m", "pip", "install", "--user", "--quiet", "--disable-pip-version-check", "pyodbc"], TimeSpan.FromMinutes(5));
        return install.Code == 0 ? "installed pyodbc for the hooks' SQL Server store"
            : "pyodbc couldn't be installed (pip install --user pyodbc), so the hooks run on their files: " + FirstLine(install.Output);
    }

    internal static (int Code, string Output) Run(string file, string[] args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception) { }
                return (-1, $"{file} timed out after {timeout.TotalMinutes:0} min");
            }
            // It exited, but a child that inherited its pipes (a git credential helper) can hold them open: the output is waited
            // for briefly, as ProcessRunner does, never without a limit (machine handoff/connect/pull hung on it).
            if (!Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(10)))
                return (p.ExitCode, ((stdout.IsCompletedSuccessfully ? stdout.Result : "") + (stderr.IsCompletedSuccessfully ? stderr.Result : "")).Trim());
            return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, $"{file}: {ex.Message}"); }
    }
}
