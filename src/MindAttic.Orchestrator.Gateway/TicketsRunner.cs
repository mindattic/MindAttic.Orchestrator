using System.Diagnostics;
using System.Text;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// Runs the tickets CLI on the host for a client (M.ORCH-T1479): the owner's commands, or a member's allowlisted ones, as an
/// argument array, never a command line, in the workspace folder the client typed it in (relative, so it can't leave the
/// workspace), with a time limit. Also the orchestrator CLI's <c>branches</c> listing and report for the owner
/// (<see cref="RunBranchesAsync"/>) and <c>start</c> for a member (<see cref="RunStartAsync"/>).
/// </summary>
internal static class TicketsRunner
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    /// <summary>The workspace on this machine: <c>MINDATTIC_WORKSPACE</c>, else the setup's (<see cref="Term.SetupConfig"/>).</summary>
    public static string WorkspaceRoot =>
        Environment.GetEnvironmentVariable(Term.SetupConfig.WorkspaceVariable) is { Length: > 0 } w ? w : Term.SetupConfig.Current.Workspace;

    /// <summary>The tickets executable: the first <c>tickets.exe</c> on PATH, else the .NET tools folder's.</summary>
    public static string? Exe()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "tickets.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        var tools = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "tickets.exe");
        return File.Exists(tools) ? tools : null;
    }

    /// <summary>The folder under the workspace <paramref name="relative"/> names, or the workspace root when it's empty, rooted,
    /// climbs out, or doesn't exist here.</summary>
    public static string Folder(string? relative)
    {
        var root = Path.GetFullPath(WorkspaceRoot);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return root;
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var inside = full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            return inside && Directory.Exists(full) ? full : root;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return root; }
    }

    /// <summary>The orchestrator CLI here (M.ORCH-T1635): <c>MINDATTIC_ORCHESTRATOR</c>, else the installed one, else the first
    /// <c>orchestrator.exe</c> on PATH.</summary>
    public static string? OrchestratorExe()
    {
        if (Environment.GetEnvironmentVariable("MINDATTIC_ORCHESTRATOR") is { Length: > 0 } set && File.Exists(set)) return set;
        var installed = Term.SetupConfig.Current.OrchestratorCli;
        if (File.Exists(installed)) return installed;
        return OnPath("orchestrator.exe");
    }

    private static string? OnPath(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="args"/> is an <c>orchestrator branches</c> command the owner's client may run here (M.ORCH-T1635):
    /// the host's work-branch queue (<c>branches</c> with options only, such as <c>--ready --json</c>) or a local test run's
    /// report (<c>branches report ...</c>). Nothing else of the orchestrator CLI is reachable through the gateway.
    /// </summary>
    public static bool BranchesAllowed(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] == "branches"
        && (args.Count == 1 || args[1] == "report" || args.Skip(1).All(a => a is "--ready" or "--returned" or "--json"));

    public static async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> args, string? relativeDirectory, CancellationToken ct)
    {
        if (Exe() is not { } exe) return (127, "The tickets CLI isn't installed on the host (MindAttic.Tickets' run.ps1 installs it).");
        return await RunExeAsync(exe, "tickets", args, relativeDirectory, ct).ConfigureAwait(false);
    }

    /// <summary>Runs an allowed <c>orchestrator branches</c> command here (<see cref="BranchesAllowed"/>, M.ORCH-T1635).</summary>
    public static async Task<(int ExitCode, string Output)> RunBranchesAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!BranchesAllowed(args)) return (2, "Only orchestrator branches (its listing, or report) runs on the host through the gateway.");
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed on the host (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", args, null, ct).ConfigureAwait(false);
    }

    /// <summary>Starts a CLI here for a member's client (hub phase 2, M.ORCH-T1641): <c>orchestrator start &lt;repo&gt; --account
    /// &lt;login&gt;</c>, nothing else of the orchestrator CLI. The caller checked the repo's shape and that the login is theirs.
    /// A mesh peer's start (M.ORCH-T2616) adds <c>--peer &lt;machine&gt;</c>, and an opening prompt (M.ORCH-T2715) <c>--prompt=&lt;text&gt;</c>
    /// (one argument, so a prompt starting with a dash is never read as an option).</summary>
    public static async Task<(int ExitCode, string Output)> RunStartAsync(string repo, string login, CancellationToken ct, string? peer = null, string? prompt = null)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed on the host (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", StartArguments(repo, login, peer, prompt), null, ct).ConfigureAwait(false);
    }

    /// <summary><see cref="RunStartAsync"/>'s arguments.</summary>
    internal static IReadOnlyList<string> StartArguments(string repo, string login, string? peer, string? prompt)
    {
        var args = new List<string> { "start", repo, "--account", login };
        if (peer is not null) args.AddRange(["--peer", peer]);
        if (prompt is not null) args.Add("--prompt=" + prompt);
        return args;
    }

    /// <summary>Restarts a running CLI here where it is (M.ORCH-T2842): <c>orchestrator restart &lt;target&gt;</c>, the target a
    /// session id, a pid, or the repo folder it runs in.</summary>
    public static async Task<(int ExitCode, string Output)> RunRestartAsync(string target, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed on the host (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", RestartArguments(target), null, ct).ConfigureAwait(false);
    }

    /// <summary>Moves a running CLI here to another login (M.ORCH-T2842): <c>orchestrator move &lt;target&gt; --account &lt;login&gt;</c>.</summary>
    public static async Task<(int ExitCode, string Output)> RunMoveAsync(string target, string login, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed on the host (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", MoveArguments(target, login), null, ct).ConfigureAwait(false);
    }

    /// <summary><see cref="RunRestartAsync"/>'s arguments.</summary>
    internal static IReadOnlyList<string> RestartArguments(string target) => ["restart", target];

    /// <summary><see cref="RunMoveAsync"/>'s arguments.</summary>
    internal static IReadOnlyList<string> MoveArguments(string target, string login) => ["move", target, "--account", login];

    /// <summary>Runs <c>orchestrator mesh admit &lt;machine&gt; --nonce &lt;nonce&gt;</c> here (M.ORCH-T2589), the joiner's peer key on its
    /// standard input so it never shows on a command line.</summary>
    public static async Task<(int ExitCode, string Output)> RunMeshAdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "admit", machine, "--nonce", nonce], null, ct, peerKeyForYou).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator mesh enrol &lt;step&gt; --from &lt;address&gt; --chain &lt;hash&gt;</c> here (M.ORCH-T3780), the body on
    /// its standard input so the join code never shows on a command line.</summary>
    public static async Task<(int ExitCode, string Output)> RunMeshEnrolAsync(string step, string from, string chainHash, string body, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "enrol", step, "--from", from, "--chain", chainHash], null, ct, body).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator mesh db receive --from &lt;machine&gt;</c> here (M.ORCH-T2718), the credential's JSON on its standard
    /// input so the password never shows on a command line.</summary>
    public static async Task<(int ExitCode, string Output)> RunMeshDbReceiveAsync(string machine, string credentialJson, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "db", "receive", "--from", machine], null, ct, credentialJson).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator mesh capture --out &lt;file&gt;</c> here (M.ORCH-T2792): the dashboard renders itself to that file,
    /// waiting up to this machine's <c>MeshCaptureTimeoutSeconds</c>.</summary>
    public static async Task<(int ExitCode, string Output)> RunMeshCaptureAsync(string file, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "capture", "--out", file], null, ct).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator ui dump --json</c> here (M.ORCH-T2997): this machine's shared UI state, caught up first.</summary>
    public static async Task<(int ExitCode, string Output)> RunUiDumpAsync(CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["ui", "dump", "--json"], null, ct).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator mesh replica --json</c> here (M.ORCH-T3042): the shared UI replica the running dashboard holds.</summary>
    public static async Task<(int ExitCode, string Output)> RunUiReplicaAsync(CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "replica", "--json"], null, ct).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator mesh mirror-check &lt;peer&gt; --json</c> here (M.ORCH-T3106): the mirror check back against a peer's gateway.</summary>
    public static async Task<(int ExitCode, string Output)> RunMirrorCheckAsync(string peer, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["mesh", "mirror-check", peer, "--json"], null, ct).ConfigureAwait(false);
    }

    /// <summary>The only arguments <c>POST /mesh/store-cutover</c> runs (M.ORCH-T3299): this node's store moves to mindattic-01.</summary>
    internal static IReadOnlyList<string> StoreCutoverArguments => ["db", "cutover", "--yes"];

    /// <summary>The only arguments <c>GET /mesh/store-status</c> runs (M.ORCH-T3299): bare <c>orchestrator db</c>, read-only.</summary>
    internal static IReadOnlyList<string> StoreStatusArguments => ["db"];

    /// <summary>Runs <c>orchestrator db cutover --yes</c> here for a mesh peer (M.ORCH-T3299), allowed <paramref name="timeout"/>
    /// (the caller's <c>MeshStoreCutoverTimeoutSeconds</c>) rather than <see cref="Timeout"/>: the migrate can take minutes.</summary>
    public static async Task<(int ExitCode, string Output)> RunStoreCutoverAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", StoreCutoverArguments, null, ct, timeout: timeout).ConfigureAwait(false);
    }

    /// <summary>Runs bare <c>orchestrator db</c> here for a mesh peer (M.ORCH-T3299): where this node's data is, each table's rows.</summary>
    public static async Task<(int ExitCode, string Output)> RunStoreStatusAsync(CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", StoreStatusArguments, null, ct).ConfigureAwait(false);
    }

    /// <summary>Runs <c>orchestrator gateway remote remove &lt;machine&gt;</c> here (M.ORCH-T2591): a removed mesh peer's remote goes.</summary>
    public static async Task<(int ExitCode, string Output)> RunRemoteRemoveAsync(string machine, CancellationToken ct)
    {
        if (OrchestratorExe() is not { } exe) return (127, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");
        return await RunExeAsync(exe, "orchestrator", ["gateway", "remote", "remove", machine], null, ct).ConfigureAwait(false);
    }

    private static async Task<(int ExitCode, string Output)> RunExeAsync(string exe, string name, IReadOnlyList<string> args, string? relativeDirectory, CancellationToken ct,
        string? input = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Folder(relativeDirectory),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{name} didn't start");
        if (input is not null) await p.StandardInput.WriteLineAsync(input).ConfigureAwait(false);
        p.StandardInput.Close();
        // The limit covers reading the output too: a child of tickets still holding its stdout kept the reads (and the
        // request) waiting past it.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var allowed = timeout ?? Timeout;
        limit.CancelAfter(allowed);
        // Read into buffers rather than ReadToEndAsync so what was read survives giving up on the reads (M.ORCH-T1966).
        using var reads = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var outText = new StringBuilder();
        var errText = new StringBuilder();
        var stdout = DrainAsync(p.StandardOutput, outText, reads.Token);
        var stderr = DrainAsync(p.StandardError, errText, reads.Token);
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            // Once it has exited, a grandchild still holding stdout mustn't turn a finished command into a timeout
            // (M.ORCH-T1966): give the reads a moment, then answer with the real exit code and whatever was read.
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); }
            catch (TimeoutException) { reads.Cancel(); }
            return (p.ExitCode, Snapshot(outText) + Snapshot(errText));
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (ct.IsCancellationRequested) return (130, $"The request was cancelled before {name} finished."); // the client went away: not a timeout
            return (124, $"{name} timed out on the host after {allowed.TotalMinutes:0} minutes.");
        }
    }

    private static async Task DrainAsync(StreamReader reader, StringBuilder into, CancellationToken ct)
    {
        var buffer = new char[4096];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                lock (into) into.Append(buffer, 0, n);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private static string Snapshot(StringBuilder text)
    {
        lock (text) return text.ToString();
    }
}
