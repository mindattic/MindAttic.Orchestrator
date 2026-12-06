using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// A restart-resume request for a claude.exe pane TermHost hosts itself (M.ORCH-T3325), the Launcher's control-pipe message
/// (docs/ORCHESTRATION.md, "The Launcher's control pipe") as a value: <see cref="Reason"/> is <c>billing</c>, <c>account</c>,
/// <c>restart</c> or <c>failover</c>; <see cref="Billing"/> is the mode the CLI is to bill (null: the mode in force);
/// <see cref="ConfigDir"/> the login's folder to restart under (<c>""</c> the global login, null: the one it is on).
/// </summary>
public sealed record RelaunchRequest(string TermId, string Session, int CliPid, string Reason, DateTime RequestedUtc)
{
    /// <summary>The claude.exe's folder, for the new one; null keeps the pane's.</summary>
    public string? Cwd { get; init; }

    /// <summary><c>team</c> or <c>api</c>; null bills the mode in force.</summary>
    public string? Billing { get; init; }

    /// <summary>The login folder to restart under; <c>""</c> the global login; null keeps the login it is on.</summary>
    public string? ConfigDir { get; init; }

    /// <summary>Restart at once, not at the next idle point (a failover whose turn already ended at a limit error).</summary>
    public bool Now { get; init; }

    /// <summary>The request in the control pipe's JSON, one line.</summary>
    public string ToJson() => JsonSerializer.Serialize(new JsonObject
    {
        ["type"] = "restart-resume", ["reason"] = Reason, ["billing"] = Billing, ["configDir"] = ConfigDir, ["now"] = Now,
        ["session"] = Session, ["cliPid"] = CliPid, ["cwd"] = Cwd, ["termId"] = TermId,
        ["requestedAt"] = RequestedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
    });

    /// <summary>The request a control-pipe <paramref name="message"/> says for pane <paramref name="termId"/>; null when it isn't a
    /// <c>restart-resume</c> naming a session and a claude.exe.</summary>
    public static RelaunchRequest? Parse(string termId, string message, DateTime fallbackUtc)
    {
        try
        {
            if (JsonNode.Parse(message) is not JsonObject o || Text(o, "type") != "restart-resume") return null;
            var session = Text(o, "session");
            if (string.IsNullOrWhiteSpace(session) || o["cliPid"] is not JsonValue p || !p.TryGetValue<int>(out var pid)) return null;
            var at = DateTime.TryParse(Text(o, "requestedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : fallbackUtc;
            return new RelaunchRequest(termId, session, pid, Text(o, "reason") ?? "restart", at)
            {
                Cwd = Text(o, "cwd"), Billing = BillingModes.Parse(Text(o, "billing")), ConfigDir = Text(o, "configDir"),
                Now = o["now"] is JsonValue n && n.TryGetValue<bool>(out var now) && now,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>
/// The Launcher's restart gate, moved into the Orchestrator (M.ORCH-T3325): a billing change, a move to another login or a plain
/// restart of a claude.exe pane TermHost hosts is kept as a request beside the pane's registry record (<c>terms\&lt;id&gt;.relaunch</c>, never
/// <c>.json</c>: every <c>.json</c> there is a session), and <see cref="Tick"/> (the daemon's, each refresh) carries it out once the
/// CLI is at its next idle point: its turn ended and no subagent running (<see cref="TermActivity"/>), never mid-turn. It then ends
/// that claude.exe and starts <c>claude.exe --resume &lt;session&gt;</c> under a new TermHost with the same agent, tab look and folder, the
/// login of the request, and the environment of the mode (<c>team</c>: no <c>ANTHROPIC_API_KEY</c>; <c>api</c>: the Vault key, on the
/// environment only, never a command line), so the session continues. A request whose CLI is gone, or whose billing mode was switched
/// back meanwhile (not a failover), is dropped.
/// </summary>
public sealed class TermRelaunch
{
    /// <summary>A request's file extension.</summary>
    public const string Extension = ".relaunch";

    /// <summary>A request older than this is dropped: its CLI never reached an idle point.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(6);

    /// <summary>How long ending the old claude.exe is waited for before the new one starts.</summary>
    public static readonly TimeSpan EndWait = TimeSpan.FromSeconds(20);

    /// <summary>The registry folder the requests live in; tests set their own.</summary>
    internal string Directory { get; init; } = TermSessions.DefaultDirectory;

    /// <summary>The live sessions (seam).</summary>
    internal Func<IReadOnlyList<TermSessionRecord>> Records { get; init; } = () => TermSessions.Enumerate();

    /// <summary>Each hosted CLI's badge (seam).</summary>
    internal Func<DateTime, IReadOnlyDictionary<string, TermActivityEntry>> Activity { get; init; } = now => TermActivity.Read(now);

    /// <summary>Whether claude.exe <paramref name="pid"/> is running and runs under host <paramref name="hostPid"/> (seam).</summary>
    internal Func<int, int, bool> CliOf { get; init; } = (pid, hostPid) => ContextCycler.IsClaude(pid) && (pid == hostPid || ProcessTree.IsAncestor(hostPid, pid));

    /// <summary>The billing mode in force, null when none was written (seam).</summary>
    internal Func<string?> Mode { get; init; } = () => new BillingModeFile().Read()?.Mode;

    /// <summary>The Vault's Claude key, null when there's none (seam).</summary>
    internal Func<string?> VaultKey { get; init; } = () => OrchestratorKeys.ForCurrentUser().ClaudeKey();

    /// <summary>claude.exe's path (seam).</summary>
    internal Func<string> ClaudeExePath { get; init; } = () => ClaudeExe.Resolve().Path ?? ClaudeExe.FileName;

    /// <summary>Ends claude.exe <paramref name="pid"/> and its tree, waiting up to <see cref="EndWait"/> (seam): true when it's gone.</summary>
    internal Func<int, bool> EndCli { get; init; } = EndProcess;

    /// <summary>Starts a host (seam): the real one is <see cref="TermLauncher.Start(TermLaunchSpec, TimeSpan?)"/>.</summary>
    internal Func<TermLaunchSpec, TermSessionRecord> StartHost { get; init; } = spec => TermLauncher.Start(spec);

    /// <summary>The login (email) a config folder is, null for the global one (seam).</summary>
    internal Func<string, string?> LoginOf { get; init; } = dir => dir.Length == 0 ? null : new AccountDirs().Of(dir)?.Email;

    /// <summary>A login's tab look (seam).</summary>
    internal Func<string?, LoginLook> Look { get; init; } = LoginLook.ForConfigDir;

    /// <summary>The real instance.</summary>
    public static TermRelaunch Default { get; } = new();

    private readonly object gate = new();

    /// <summary>Whether <paramref name="host"/> is a claude.exe pane of TermHost's own, which this restarts (the Launcher's tabs have a control pipe).</summary>
    public static bool Hosts(HostSession host) => SessionControl.IsTermPipe(host.PipeName);

    private string PathOf(string termId) => Path.Combine(Directory, TermProtocol.Sanitize(termId) + Extension);

    /// <summary>Takes <paramref name="message"/> (the control pipe's restart-resume) for the pane <paramref name="host"/> is: true when it
    /// was kept to carry out at the CLI's next idle point, false when it isn't a request or the pane isn't there.</summary>
    public Task<bool> RequestAsync(HostSession host, string message, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var record = Records().FirstOrDefault(r => !r.Exited && PipeOf(r).Equals(host.PipeName, StringComparison.OrdinalIgnoreCase));
        if (record is null || RelaunchRequest.Parse(record.Id, message, now) is not { } request) return Task.FromResult(false);
        try
        {
            lock (gate)
            {
                // A second request for the same CLI adds to the first (a move after a billing switch keeps both), the newer one winning.
                if (ReadFile(PathOf(record.Id)) is { } earlier && earlier.CliPid == request.CliPid)
                    request = request with
                    {
                        Billing = request.Billing ?? earlier.Billing, ConfigDir = request.ConfigDir ?? earlier.ConfigDir, Now = request.Now || earlier.Now,
                    };
                System.IO.Directory.CreateDirectory(Directory);
                var path = PathOf(record.Id);
                var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(temp, request.ToJson(), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult(false); }
    }

    private static string PipeOf(TermSessionRecord r) => string.IsNullOrWhiteSpace(r.Pipe) ? TermProtocol.PipeName(r.Id) : r.Pipe;

    private static RelaunchRequest? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var id = Path.GetFileNameWithoutExtension(path);
            var text = File.ReadAllText(path);
            return RelaunchRequest.Parse(JsonNode.Parse(text) is JsonObject o && o["termId"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : id, text, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The pending requests' pane ids.</summary>
    public IReadOnlyList<string> Pending()
    {
        try
        {
            return System.IO.Directory.Exists(Directory)
                ? [.. System.IO.Directory.EnumerateFiles(Directory, "*" + Extension).Select(f => ReadFile(f)?.TermId).OfType<string>()]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Carries out each pending request whose CLI is at an idle point; says what it did, or dropped. Never throws.</summary>
    public IReadOnlyList<string> Tick(DateTime nowUtc)
    {
        var lines = new List<string>();
        var pending = Pending();
        if (pending.Count == 0) return lines;
        var records = Records();
        IReadOnlyDictionary<string, TermActivityEntry>? activity = null;
        foreach (var id in pending)
        {
            try
            {
                if (ReadFile(PathOf(id)) is not { } request) { Drop(id); continue; }
                lines.AddRange(Handle(request, records, ref activity, nowUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception)
            {
                Drop(id);
                lines.Add($"couldn't restart the CLI in pane {id}: {ex.Message}");
            }
        }
        return lines;
    }

    private void Drop(string termId)
    {
        try { File.Delete(PathOf(termId)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private IEnumerable<string> Handle(RelaunchRequest request, IReadOnlyList<TermSessionRecord> records,
        ref IReadOnlyDictionary<string, TermActivityEntry>? activity, DateTime nowUtc)
    {
        var record = records.FirstOrDefault(r => r.Id.Equals(request.TermId, StringComparison.OrdinalIgnoreCase));
        // 1. Only if cliPid is still the CLI this pane runs.
        if (record is null || record.Exited || !CliOf(request.CliPid, record.HostPid))
        {
            Drop(request.TermId);
            return [];
        }
        if (nowUtc - request.RequestedUtc > GiveUpAfter)
        {
            Drop(request.TermId);
            return [$"gave up restarting the CLI in {Where(record)} (pid {request.CliPid}): it never reached an idle point in {GiveUpAfter.TotalHours:0} hours"];
        }
        // 3. A billing request is dropped once the mode was switched back; a failover's billing is the CLI's own.
        var mode = Mode();
        if (request.Reason == "billing" && request.Billing is { } wanted && mode is not null && mode != wanted)
        {
            Drop(request.TermId);
            return [];
        }
        // 2. Never mid-turn, never while a subagent runs.
        if (!request.Now)
        {
            activity ??= Activity(nowUtc);
            if (!activity.TryGetValue(request.TermId, out var badge) || badge.Activity != TermActivity.Idle || badge.Subagents > 0 ||
                (badge.CliPid is { } cli && cli != request.CliPid))
                return [];
        }
        var billing = request.Billing ?? mode;
        string? key = null;
        if (billing == BillingModes.Api && (key = VaultKey()?.Trim()) is not { Length: > 0 })
        {
            Drop(request.TermId);
            return [$"couldn't restart the CLI in {Where(record)} (pid {request.CliPid}) onto the API key: there's no Claude key in the MindAttic Vault"];
        }
        var oldPane = TermPaneFile.Read(record.Id, Directory) ?? TermPaneFile.FromRecord(record);
        var configDir = request.ConfigDir is null ? oldPane.ConfigDir ?? record.ConfigDir : request.ConfigDir.Length == 0 ? null : request.ConfigDir;
        var login = request.ConfigDir is null ? oldPane.Email ?? record.Login : LoginOf(request.ConfigDir);
        var cwd = oldPane.Directory is { Length: > 0 } d && System.IO.Directory.Exists(d) ? d : request.Cwd ?? record.Cwd ?? "";
        var repo = oldPane.Repo ?? record.Repo ?? Path.GetFileName(cwd.TrimEnd('\\', '/'));
        var exe = ClaudeExePath();
        var launch = new CliLaunchSpec { ExePath = exe, WorkingDirectory = cwd, RepoFullName = repo, ConfigDir = configDir, ResumeSession = request.Session };
        var pane = oldPane with { Command = [exe, .. launch.CliArguments()], CommandLine = null, ConfigDir = configDir, Email = AccountDirs.Normalize(login),
            DirectClaude = true, Provider = "Claude", Undocked = oldPane.Undocked, AgentId = oldPane.AgentId ?? record.AgentId };
        if (request.ConfigDir is not null)
        {
            var look = Look(configDir);
            pane = pane with
            {
                Initials = look.Initials, Alias = look.Alias, TabColor = look.TabColor,
                Title = SessionControl.TabTitle(repo, "Claude", look, () => SessionControl.KnownRepoNames),
            };
        }

        // End the old claude.exe, then start the new: two on one session would fight over its transcript.
        if (!EndCli(request.CliPid))
        {
            Drop(request.TermId);
            return [$"couldn't end the CLI in {Where(record)} (pid {request.CliPid}) to restart it; close it and reopen it (claude --resume {request.Session})"];
        }
        var newId = TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(pane) with { Id = newId };
        // The mode's environment: set on the host's process, never a command line. team: no key at all.
        var environment = new Dictionary<string, string?>(spec.Environment) { ["ANTHROPIC_API_KEY"] = billing == BillingModes.Api ? key : null };
        spec = spec with { Environment = environment };
        Drop(request.TermId);
        TermPaneFile.Write(newId, pane, Directory);
        try { StartHost(spec); }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(newId, Directory);
            return [$"ended the CLI in {Where(record)} (pid {request.CliPid}) but couldn't start it again: {ex.Message}; reopen it with claude --resume {request.Session}"];
        }
        return [$"restarted the CLI in {Where(record)} (pid {request.CliPid}) with claude --resume at its idle point" +
                (billing is null ? "" : $", billing {BillingModes.Name(billing)}") + (request.ConfigDir is null ? "" : $", on {(login ?? AccountMove.GlobalLabel.ToLowerInvariant())}")];
    }

    private static string Where(TermSessionRecord record) => LimitWaker.Where(record.Cwd);

    private static bool EndProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
            return process.WaitForExit(EndWait);
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
