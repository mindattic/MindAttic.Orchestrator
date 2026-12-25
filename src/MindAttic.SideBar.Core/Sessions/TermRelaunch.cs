using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// A restart-resume request for a claude.exe pane CliHost hosts itself (M.ORCH-T3325), the Launcher's control-pipe message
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

    /// <summary><see cref="Billing"/> came from a billing-mode switch (a <c>billing</c> request), not a failover (M.ORCH-T3428): kept
    /// with it when a later request of another reason merges in, so a switch back still drops the billing part.</summary>
    public bool BillingSwitch { get; init; }

    /// <summary>The request in the control pipe's JSON, one line.</summary>
    public string ToJson() => JsonSerializer.Serialize(new JsonObject
    {
        ["type"] = "restart-resume", ["reason"] = Reason, ["billing"] = Billing, ["configDir"] = ConfigDir, ["now"] = Now, ["billingSwitch"] = BillingSwitch,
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
            var reason = Text(o, "reason") ?? "restart";
            return new RelaunchRequest(termId, session, pid, reason, at)
            {
                Cwd = Text(o, "cwd"), Billing = BillingModes.Parse(Text(o, "billing")), ConfigDir = Text(o, "configDir"),
                Now = Flag(o, "now"), BillingSwitch = reason == "billing" || Flag(o, "billingSwitch"),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static bool Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>
/// The Launcher's restart gate, moved into the Orchestrator (M.ORCH-T3325): a billing change, a move to another login or a plain
/// restart of a claude.exe pane CliHost hosts is kept as a request beside the pane's registry record (<c>terms\&lt;id&gt;.relaunch</c>, never
/// <c>.json</c>: every <c>.json</c> there is a session), and <see cref="Tick"/> (the daemon's, each refresh) carries it out once the
/// CLI is at its next idle point: its turn ended and no subagent running (<see cref="TermActivity"/>), never mid-turn. It then ends
/// that claude.exe and starts <c>claude.exe --resume &lt;session&gt;</c> under a new CliHost with the same agent, tab look and folder, the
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

    /// <summary>When process <paramref name="pid"/> started (UTC), null when it isn't running (seam): a pid whose start time changed
    /// is a reused one, never killed (M.ORCH-T3428).</summary>
    internal Func<int, DateTime?> StartOf { get; init; } = StartTimeOf;

    /// <summary>Ends claude.exe <paramref name="pid"/> and its tree, waiting up to <see cref="EndWait"/> (seam): true when it's gone.
    /// The second argument is the start time it was seen with: a process with that pid started at another time is left alone.</summary>
    internal Func<int, DateTime?, bool> EndCli { get; init; } = EndProcess;

    /// <summary>The session claude.exe <paramref name="pid"/> is in now (the context gate's newest for it), null when unknown (seam):
    /// after a <c>/clear</c> it is no longer the request's (M.ORCH-T3428).</summary>
    internal Func<int, string?> SessionOf { get; init; } = CurrentSessionOf;

    /// <summary>Starts a host (seam): the real one is <see cref="TermLauncher.Start(TermLaunchSpec, TimeSpan?)"/>.</summary>
    internal Func<TermLaunchSpec, TermSessionRecord> StartHost { get; init; } = spec => TermLauncher.Start(spec);

    /// <summary>The login (email) a config folder is, null for the global one (seam).</summary>
    internal Func<string, string?> LoginOf { get; init; } = dir => dir.Length == 0 ? null : new AccountDirs().Of(dir)?.Email;

    /// <summary>A login's tab look (seam).</summary>
    internal Func<string?, LoginLook> Look { get; init; } = LoginLook.ForConfigDir;

    /// <summary>The real instance.</summary>
    public static TermRelaunch Default { get; } = new();

    private readonly object gate = new();

    /// <summary>Whether <paramref name="host"/> is a claude.exe pane of CliHost's own, which this restarts (the Launcher's tabs have a control pipe).</summary>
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
                // Under the gate, so a request never lands for a CLI Tick is ending (it holds the gate from its last check to the kill).
                if (!CliOf(request.CliPid, record.HostPid)) return Task.FromResult(false);
                // A second request for the same CLI adds to the first (a move after a billing switch keeps both), the newer one winning;
                // an inherited billing keeps whether it was a switch (M.ORCH-T3428).
                if (ReadFile(PathOf(record.Id)) is { } earlier && earlier.CliPid == request.CliPid)
                    request = request with
                    {
                        Billing = request.Billing ?? earlier.Billing, BillingSwitch = request.Billing is not null ? request.BillingSwitch : earlier.BillingSwitch,
                        ConfigDir = request.ConfigDir ?? earlier.ConfigDir, Now = request.Now || earlier.Now,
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

    private static RelaunchRequest? ReadFile(string path) => ReadText(path) is { } text ? ParseFile(path, text) : null;

    private static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static RelaunchRequest? ParseFile(string path, string text)
    {
        try
        {
            var id = Path.GetFileNameWithoutExtension(path);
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
        IReadOnlyList<string> files;
        try { files = System.IO.Directory.Exists(Directory) ? [.. System.IO.Directory.EnumerateFiles(Directory, "*" + Extension)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return lines; }
        if (files.Count == 0) return lines;
        var records = Records();
        IReadOnlyDictionary<string, TermActivityEntry>? activity = null;
        foreach (var path in files)
        {
            // The file's text as read now: every drop deletes it only while it still is this (M.ORCH-T3428), so a request RequestAsync
            // merged in meanwhile is kept for the next tick, never lost.
            string? text = null;
            try
            {
                lock (gate) text = ReadText(path);
                if (text is null) continue;
                // A file that doesn't parse is dropped, not skipped forever.
                if (ParseFile(path, text) is not { } request) { Drop(path, text); continue; }
                lines.AddRange(Handle(path, text, request, records, ref activity, nowUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception)
            {
                if (text is not null) Drop(path, text);
                lines.Add($"couldn't restart the CLI in pane {Path.GetFileNameWithoutExtension(path)}: {ex.Message}");
            }
        }
        return lines;
    }

    /// <summary>Deletes the request at <paramref name="path"/> while it is still <paramref name="text"/>; true when it was (or is gone).</summary>
    private bool Drop(string path, string text)
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(path)) return true;
                if (File.ReadAllText(path) != text) return false;
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private IEnumerable<string> Handle(string path, string text, RelaunchRequest request, IReadOnlyList<TermSessionRecord> records,
        ref IReadOnlyDictionary<string, TermActivityEntry>? activity, DateTime nowUtc)
    {
        var record = records.FirstOrDefault(r => r.Id.Equals(request.TermId, StringComparison.OrdinalIgnoreCase));
        // 1. Only if cliPid is still the CLI this pane runs; its start time is kept, so a reused pid is never taken for it.
        var started = record is null || record.Exited ? null : StartOf(request.CliPid);
        if (record is null || record.Exited || started is null || !CliOf(request.CliPid, record.HostPid))
        {
            Drop(path, text);
            return [];
        }
        if (nowUtc - request.RequestedUtc > GiveUpAfter)
        {
            Drop(path, text);
            return [$"gave up restarting the CLI in {Where(record)} (pid {request.CliPid}): it never reached an idle point in {GiveUpAfter.TotalHours:0} hours"];
        }
        // 3. A billing switch is dropped once the mode was switched back, even when a request of another reason merged in after it
        // (M.ORCH-T3428): then only its billing part goes, and the rest is carried out in the mode in force. A failover's billing is the CLI's own.
        var mode = Mode();
        if (request.BillingSwitch && request.Billing is { } wanted && mode is not null && mode != wanted)
        {
            if (request.Reason == "billing")
            {
                Drop(path, text);
                return [];
            }
            request = request with { Billing = null, BillingSwitch = false };
        }
        // 2. Never mid-turn, never while a subagent runs.
        if (!request.Now)
        {
            activity ??= Activity(nowUtc);
            if (!activity.TryGetValue(request.TermId, out var badge) || badge.Activity != TermActivity.Idle || badge.Subagents > 0 ||
                (badge.CliPid is { } cli && cli != request.CliPid))
                return [];
        }
        // 5. The session the CLI is in now: a /clear since the request started a new one, which is the one to resume.
        var session = SessionOf(request.CliPid) is { Length: > 0 } current ? current : request.Session;
        var oldPane = TermPaneFile.Read(record.Id, Directory) ?? TermPaneFile.FromRecord(record);
        var configDir = request.ConfigDir is null ? oldPane.ConfigDir ?? record.ConfigDir : request.ConfigDir.Length == 0 ? null : request.ConfigDir;
        var login = request.ConfigDir is null ? oldPane.Login ?? record.Login : LoginOf(request.ConfigDir);
        // The mode in force is the global login's (M.ORCH-T677): a per-CLI login bills itself, and the API key's person the key,
        // as ClaudeLaunchEnv starts them.
        var billing = request.Billing ?? (ClaudeLaunchEnv.BillsApiKey(login, null) ? BillingModes.Api : configDir is null ? mode : BillingModes.Team);
        string? key = null;
        if (billing == BillingModes.Api && (key = VaultKey()?.Trim()) is not { Length: > 0 })
        {
            Drop(path, text);
            return [$"couldn't restart the CLI in {Where(record)} (pid {request.CliPid}) onto the API key: there's no Claude key in the MindAttic Vault"];
        }
        var cwd = oldPane.Directory is { Length: > 0 } d && System.IO.Directory.Exists(d) ? d : request.Cwd ?? record.Cwd ?? "";
        var repo = oldPane.Repo ?? record.Repo ?? Path.GetFileName(cwd.TrimEnd('\\', '/'));
        var exe = ClaudeExePath();
        // 4. The pane's --model is kept.
        var launch = new CliLaunchSpec
        {
            ExePath = exe, WorkingDirectory = cwd, RepoFullName = repo, ConfigDir = configDir, ResumeSession = session, Model = ModelOf(oldPane),
        };
        // 1. On the API key the pane sets no login token, which would outrank the key (M.ORCH-T3428, PaneRequest.BillsApiKey).
        var pane = oldPane with { Command = [exe, .. launch.CliArguments()], CommandLine = null, ConfigDir = configDir, Email = AccountDirs.Normalize(login),
            DirectClaude = true, BillsApiKey = billing == BillingModes.Api, Provider = "Claude", Undocked = oldPane.Undocked, AgentId = oldPane.AgentId ?? record.AgentId };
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
        // The gate is held from the last check to the kill (M.ORCH-T3428): a request merged in since is carried out next tick instead,
        // none lands for a CLI being ended, and the pid is checked again (still the pane's CLI, same start time) right before the kill.
        lock (gate)
        {
            if (ReadText(path) != text) return [];
            if (!CliOf(request.CliPid, record.HostPid) || StartOf(request.CliPid) != started)
            {
                Drop(path, text);
                return [];
            }
            if (!EndCli(request.CliPid, started))
            {
                Drop(path, text);
                return [$"couldn't end the CLI in {Where(record)} (pid {request.CliPid}) to restart it; close it and reopen it (claude --resume {session})"];
            }
            Drop(path, text);
        }
        var newId = TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(pane) with { Id = newId };
        // The mode's environment: set on the host's process, never a command line. team: no key at all.
        var environment = new Dictionary<string, string?>(spec.Environment) { ["ANTHROPIC_API_KEY"] = billing == BillingModes.Api ? key : null };
        spec = spec with { Environment = environment };
        TermPaneFile.Write(newId, pane, Directory);
        try { StartHost(spec); }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(newId, Directory);
            return [$"ended the CLI in {Where(record)} (pid {request.CliPid}) but couldn't start it again: {ex.Message}; reopen it with claude --resume {session}"];
        }
        return [$"restarted the CLI in {Where(record)} (pid {request.CliPid}) with claude --resume at its idle point" +
                (billing is null ? "" : $", billing {BillingModes.Name(billing)}") + (request.ConfigDir is null ? "" : $", on {(login ?? AccountMove.GlobalLabel.ToLowerInvariant())}")];
    }

    private static string Where(TermSessionRecord record) => LimitWaker.Where(record.Cwd);

    /// <summary>The <c>--model</c> the pane's CLI was started with (its <see cref="PaneRequest.Command"/>, else its command line), null for none.</summary>
    internal static string? ModelOf(PaneRequest pane)
    {
        var args = pane.Command is { Count: > 0 } command ? command
            : pane.CommandLine is { Length: > 0 } line ? Split(line) : [];
        for (var i = 1; i + 1 < args.Count; i++)
            if (args[i].Equals("--model", StringComparison.OrdinalIgnoreCase) && args[i + 1] is { Length: > 0 } model && !model.StartsWith('-')) return model;
        return null;

        static IReadOnlyList<string> Split(string line)
        {
            try { return HostSessionScanner.SplitCommandLine(line); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
        }
    }

    private static string? CurrentSessionOf(int pid)
    {
        try { return new ContextCycler().LatestSessionOf(pid); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static DateTime? StartTimeOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static bool EndProcess(int pid, DateTime? started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            // Killed through the handle whose start time was checked: a pid reused since is another process, and ours is gone.
            if (started is { } at && process.StartTime.ToUniversalTime() != at) return true;
            process.Kill(entireProcessTree: true);
            return process.WaitForExit(EndWait);
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
