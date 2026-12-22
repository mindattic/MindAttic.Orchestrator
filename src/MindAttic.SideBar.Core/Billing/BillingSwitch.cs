using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Sessions;
using MindAttic.Vault.Credentials;

namespace MindAttic.SideBar.Billing;

/// <summary>
/// One open Claude CLI and what it bills, as its context gate recorded (<c>auth</c> and the <c>[Billing]</c> line in its
/// session's state), with the Launcher tab it runs in (null: a plain terminal or an IDE, which only you can restart).
/// </summary>
public sealed record CliBilling(int Pid, string SessionId, string? Cwd, string? Auth, HostSession? Host)
{
    /// <summary>The context gate's <c>[Billing]</c> line from the CLI's start.</summary>
    public string? Line { get; init; }

    /// <summary>The account of its own per-CLI login (the folder's email) when it runs on one; null on the global login, whose
    /// account is the headline's (M.ORCH-T673).</summary>
    public string? Account { get; init; }

    /// <summary>For a CLI billing the other mode: <c>requested</c> (its Launcher tab will restart it), <c>refused</c> (its tab
    /// couldn't be asked), <c>pending</c> (not asked yet) or <c>manual</c> (outside the Launcher); null when it bills the mode.</summary>
    public string? Restart { get; init; }

    /// <summary><see cref="BillingModes.Team"/> or <see cref="BillingModes.Api"/>; null when it bills neither (a cloud provider, a
    /// gateway) or the gate hasn't said yet.</summary>
    [JsonIgnore]
    public string? Bills => Auth switch
    {
        ContextCycler.SubscriptionAuth => BillingModes.Team,
        "api-key" => BillingModes.Api,
        _ => null,
    };

    /// <summary>The folder it runs in, by name.</summary>
    [JsonIgnore]
    public string Where => LimitWaker.Where(Cwd);
}

/// <summary>Who's billed (the mode, and the account or masked key behind it) and every open Claude CLI's own billing.</summary>
public sealed record BillingStatus(string Mode, DateTime? SinceUtc, string Headline, IReadOnlyList<CliBilling> Clis)
{
    /// <summary>Why the mode can't be fully in force (no Vault key, no claude.ai login); null when nothing's wrong.</summary>
    public string? Problem { get; init; }

    /// <summary>Open CLIs billing the other mode.</summary>
    [JsonIgnore]
    public IReadOnlyList<CliBilling> Mismatched => [.. Clis.Where(c => c.Restart is not null)];
}

/// <summary>What a switch did: the status after it and what to say, or why nothing was changed.</summary>
public sealed record BillingSwitchResult(BillingStatus Status, IReadOnlyList<string> Lines, string? Error);

/// <summary>
/// The one billing switch for every CLI (M.ORCH-T436). A switch, from the dashboard's toggle, <c>orchestrator billing
/// team|api</c> or a /login to a claude.ai account (the last sign-in decides), does three things:
/// <list type="number">
/// <item>sets Claude Code's choice of the Vault key (<see cref="ClaudeKeyChoice"/>): approved for the API key, rejected for
/// Claude Team, so a CLI started with it bills what the mode says;</item>
/// <item>writes the mode where the Launcher and the context gate read it (<see cref="BillingModeFile"/>);</item>
/// <item>asks the Launcher to restart each open hosted CLI that bills the other thing with <c>claude --resume</c> at its next
/// idle point, never mid-turn (the control pipe contract in docs/ORCHESTRATION.md); a CLI outside the Launcher is flagged
/// for you to restart.</item>
/// </list>
/// The full key is never written anywhere but where Claude Code keeps its last 20 characters, and never shown but masked.
/// </summary>
public sealed class BillingSwitch
{
    /// <summary>The MindAttic Vault keyring's provider whose key the API mode bills.</summary>
    public const string VaultProvider = "Claude";

    /// <summary>How long before a tab that couldn't be asked is asked again (it may have been updated or reopened since).</summary>
    public static TimeSpan RetryAfter => Settings.ActivityTunables.BillingSwitchRetry;

    /// <summary>A switch over <paramref name="sessionContextDir"/> (<c>~/.claude/session-context</c> by default), with its mode file there.</summary>
    public BillingSwitch(string? sessionContextDir = null)
    {
        SessionContextDir = sessionContextDir ?? Path.Combine(Setup.AgentGate.ClaudeDir, "session-context");
        ModeFile = new BillingModeFile(Path.Combine(SessionContextDir, BillingModeFile.FileName));
    }

    /// <summary>Where the context gate keeps each session's state, and where the mode is written.</summary>
    public string SessionContextDir { get; }

    /// <summary>The mode file in <see cref="SessionContextDir"/> the mode is read from and written to.</summary>
    public BillingModeFile ModeFile { get; }

    /// <summary>Claude Code's own config (<c>~/.claude.json</c>); replaceable for tests, which never touch the real one.</summary>
    public string ConfigPath { get; init; } = ClaudeKeyChoice.DefaultConfigPath;

    /// <summary>Where the context gate records when it set a key aside, so a CLI started on it still reads as billing it.</summary>
    internal string SetAsidePath => Path.Combine(SessionContextDir, Setup.AgentGate.ApiKeySetAsideName);

    /// <summary>The Claude key in the MindAttic Vault (seam): the Orchestrator's assigned shared named key, else the keyring's
    /// Claude key as before (LAMP, M.ORCH-T1308, <see cref="OrchestratorKeys"/>).</summary>
    internal Func<string?> VaultKey { get; init; } = () => OrchestratorKeys.ForCurrentUser().ClaudeKey();

    /// <summary>Whether a CLI process is still running (seam).</summary>
    internal Func<int, bool> IsAlive { get; init; } = ContextCycler.IsClaude;

    /// <summary>The Launcher tab a CLI runs in, if any (seam).</summary>
    internal Func<int, IReadOnlyList<HostSession>, HostSession?> HostOf { get; init; } =
        (pid, hosts) => hosts.FirstOrDefault(h => ProcessTree.IsAncestor(h.ProcessId, pid));

    /// <summary>Sends a restart-resume request to a Launcher tab (seam): true when its control pipe took it.</summary>
    internal Func<HostSession, string, Task<bool>> Send { get; init; } =
        SessionControl.SendRestartAsync;

    /// <summary>The CLIs moved onto the API key on their own (M.ORCH-T664's emergency failover): each bills the key while the
    /// mode stays as it is, so it's never asked to restart onto the mode, and while one runs on the global login the key's choice
    /// in <see cref="ConfigPath"/> isn't put back to rejected under it. Set by the daemon; none by default.</summary>
    public Func<IReadOnlyCollection<Sessions.ApiFailover>> FailedOver { get; set; } = () => [];

    private IReadOnlyCollection<Sessions.ApiFailover> SafeFailedOver()
    {
        try { return FailedOver(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return []; }
    }

    /// <summary>Whether the MindAttic Vault holds a Claude key to bill.</summary>
    public bool HasKey => SafeKey() is not null;

    /// <summary>The last four characters of the Vault's Claude key, to tell which key is billed (M.ORCH-T1816); null with no
    /// key. Never more than four, and nothing of a key too short for four to be a small part of it.</summary>
    public string? KeyTail => SafeKey() is { } key ? key.Length >= 16 ? key[^4..] : "" : null;

    /// <summary>
    /// Approves (<paramref name="approve"/>) or rejects the Vault key in one login's Claude Code config (<paramref name="configPath"/>:
    /// a per-CLI login's <c>.claude.json</c>, or <see cref="ConfigPath"/>), for one CLI moved onto or off the key on its own while the
    /// mode stays; the mode file is left alone. Null when done (or nothing to change), else why not.
    /// </summary>
    public string? SetKeyChoice(string configPath, bool approve)
    {
        if (SafeKey() is not { } key) return $"There's no {VaultProvider} key in the MindAttic Vault keyring.";
        try { ClaudeKeyChoice.Set(configPath, ClaudeKeyChoice.Tail(key), approve); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"Couldn't set Claude Code's choice of the Vault key in {configPath}: {ex.Message}";
        }
    }

    private readonly Dictionary<string, DateTime> asked = new(StringComparer.Ordinal);
    private readonly HashSet<string> told = new(StringComparer.Ordinal);

    /// <summary>Guards <see cref="asked"/>, <see cref="told"/>, <see cref="noted"/>, <see cref="enforcedUtc"/> and
    /// <see cref="config"/>: the dashboard's billing toggle and a refresh can call into the same instance from different
    /// threads at once (bughunt 2026-10-28). Held only around the field reads/writes themselves, never across a file,
    /// network or <c>Task.WaitAll</c> wait, so it can't hold up or deadlock against that work.</summary>
    private readonly object gate = new();

    /// <summary>The mode in force: the one written, else the one Claude Code's config amounts to (the Vault key approved is
    /// the API key, anything else Claude Team).</summary>
    public string Mode(out BillingState? state)
    {
        state = ModeFile.Read();
        if (state is not null) return state.Mode;
        return SafeKey() is { } key && Config(ClaudeKeyChoice.Tail(key)).Choice == KeyChoice.Approved ? BillingModes.Api : BillingModes.Team;
    }

    /// <summary>Who's billed and what each open Claude CLI bills; reads only, never asks or changes anything.</summary>
    public BillingStatus Status(IReadOnlyList<HostSession> hosts, DateTime nowUtc)
    {
        var mode = Mode(out var state);
        var key = SafeKey();
        var (login, _) = Config(key is null ? null : ClaudeKeyChoice.Tail(key));
        var (headline, problem) = mode == BillingModes.Api
            ? key is null
                ? ("API KEY: none in the MindAttic Vault", $"There's no {VaultProvider} key in the MindAttic Vault keyring: add one there, or switch back to Claude Team.")
                : ($"API KEY: {ClaudeKeyChoice.Mask(key)}", (string?)null)
            : login is null
                ? ("Claude Team: not signed in", "No claude.ai account is signed in: run /login in a Claude CLI.")
                : (login.Describe(), null);
        // Until a switch writes a mode, nothing is enforced (Tick asks no Launcher tab), so no CLI is said to be restarting or
        // to need restarting for a mode only read from Claude Code's config (M.ORCH-T453).
        var failedOver = SafeFailedOver().Select(f => f.SessionId).ToHashSet(StringComparer.Ordinal);
        var clis = LiveClis(hosts, nowUtc).Select(c => state is not null && c.Account is null && c.Bills is { } bills && bills != mode && !failedOver.Contains(c.SessionId)
            ? c with { Restart = c.Host is null ? "manual"
                : state.Requested.Contains(c.SessionId) ? "requested" : state.Refused.Contains(c.SessionId) ? "refused" : "pending" }
            : c).ToList();
        return new BillingStatus(mode, state?.SinceUtc, headline, clis) { Problem = problem };
    }

    /// <summary>Switches every CLI to <paramref name="mode"/> (by <paramref name="by"/>: "dashboard", "cli", "login"). Nothing is
    /// changed when the API key is asked for and the Vault has none, or Claude Code's config can't be changed.</summary>
    public BillingSwitchResult Switch(string mode, string by, IReadOnlyList<HostSession> hosts, DateTime nowUtc)
    {
        if (BillingModes.Parse(mode) is not { } to) return new(Status(hosts, nowUtc), [], $"\"{mode}\" isn't a billing mode: use team or api.");
        var key = SafeKey();
        if (to == BillingModes.Api && key is null)
            return new(Status(hosts, nowUtc), [], $"There's no {VaultProvider} key in the MindAttic Vault keyring, so nothing can bill the API key; billing is left as it was.");
        lock (gate) noted = null;
        var lines = new List<string>();
        var (login, _) = Config(null);
        var approvedNow = false;
        if (key is not null)
        {
            try
            {
                // Dated first, as the context gate does: a CLI started on the key reads as still on it the moment the file changes.
                // Only a key approved now is set aside: one already rejected, or never answered, was never what a CLI billed, and
                // dating it would make every CLI started before now with it in its environment read as on the key (M.ORCH-T450).
                if (to == BillingModes.Team && ClaudeKeyChoice.Read(ConfigPath, ClaudeKeyChoice.Tail(key)).Choice == KeyChoice.Approved)
                    MarkSetAside(key, nowUtc);
                var changed = ClaudeKeyChoice.Set(ConfigPath, ClaudeKeyChoice.Tail(key), approve: to == BillingModes.Api);
                approvedNow = changed && to == BillingModes.Api;
                lines.Add(to == BillingModes.Api
                    ? $"Claude Code {(changed ? "now uses" : "already used")} the Vault key ({ClaudeKeyChoice.Mask(key)}) in a CLI started with it."
                    : $"Claude Code {(changed ? "now sets aside" : "already set aside")} the Vault key ({ClaudeKeyChoice.Mask(key)}), so the claude.ai login bills.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return new(Status(hosts, nowUtc), [], $"Couldn't set Claude Code's choice of the Vault key in {ConfigPath}: {ex.Message} Billing is left as it was.");
            }
        }
        if (to == BillingModes.Team && login is null) lines.Add("No claude.ai account is signed in: run /login in a Claude CLI so it bills Claude Team.");

        // Switching to the mode already in force keeps its date and the restarts already asked for.
        var was = ModeFile.Read();
        var state = was is { } w && w.Mode == to ? w with { Login = login?.Identity ?? w.Login } : new BillingState(to, nowUtc, login?.Identity, by);
        if (approvedNow) state = state with { KeyApprovedUtc = nowUtc };
        try { ModeFile.Write(state); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(Status(hosts, nowUtc), lines, $"Couldn't write {ModeFile.Path}: {ex.Message}");
        }
        lines.Insert(0, $"Billing is {BillingModes.Name(to)}{(was?.Mode == to ? " (it already was)" : "")}.");
        lines.AddRange(RequestRestarts(hosts, nowUtc));
        return new(Status(hosts, nowUtc), lines, null);
    }

    /// <summary>
    /// The daemon's part, each refresh: a /login to another claude.ai account while the API key bills is noted, never switched back (M.ORCH-T676); each open hosted CLI billing the other mode is
    /// asked to restart (once, again after <see cref="RetryAfter"/> if its tab couldn't be asked), and each outside the
    /// Launcher is said once. Nothing happens until a mode has been written: no switch, nothing to enforce.
    /// </summary>
    public IReadOnlyList<string> Tick(IReadOnlyList<HostSession> hosts, DateTime nowUtc)
    {
        if (ModeFile.Read() is not { } state) return [];
        // A /login to another claude.ai account while the API key is billing is only noted: the key is the user's standing choice
        // (the fallback for CLIs with no account), and only an explicit switch (orchestrator login <account>, the dashboard's
        // toggle, orchestrator billing team) moves billing back to Claude Team (M.ORCH-T676).
        List<string> seen = [];
        if (Config(null).Login?.Identity == state.Login) lock (gate) noted = null;
        if (state.Mode == BillingModes.Api && Config(null).Login is { } login && login.Identity != state.Login)
        {
            // Checked and set as one step: two threads seeing the warning not said yet must never both say it.
            var sayIt = false;
            lock (gate)
                if (noted != login.Identity) { noted = login.Identity; sayIt = true; }
            if (sayIt)
                seen.Add($"a /login to {login.Describe()} was seen on the global login; API-key billing stays on until you switch it back (orchestrator login <account>, or the dashboard's toggle)");
        }
        // Claude Code's choice of the Vault key follows the mode: a "yes" or "no" answered in a CLI's prompt since, or a mode
        // the context gate switched on its own (a /login it saw first), is put back in line.
        // A CLI failed over to the key on the global login needs it approved there, whatever the mode (M.ORCH-T664).
        var globalFailover = state.Mode == BillingModes.Team && SafeFailedOver().Any(f => f.ConfigDir.Length == 0);
        DateTime? lastEnforced;
        lock (gate) lastEnforced = enforcedUtc;
        if (!globalFailover && File.Exists(ConfigPath) && SafeKey() is { } key && (lastEnforced is not { } at || nowUtc - at >= RetryAfter) &&
            Config(ClaudeKeyChoice.Tail(key)).Choice != (state.Mode == BillingModes.Api ? KeyChoice.Approved : KeyChoice.Rejected))
        {
            lock (gate) enforcedUtc = nowUtc;
            var result = Switch(state.Mode, state.By, hosts, nowUtc);
            return [.. seen, .. (result.Error is { } error ? [error] : result.Lines.Skip(1))];
        }
        return [.. seen, .. RequestRestarts(hosts, nowUtc)];
    }

    private DateTime? enforcedUtc;
    private string? noted;

    /// <summary>Whether a line <see cref="Tick"/> said needs you: a CLI only you can restart, a tab that couldn't be asked, or a
    /// switch that couldn't be made ("Couldn't set...", "Couldn't write...", "There's no ... key"), which leaves billing as it was
    /// (M.ORCH-T459).</summary>
    public static bool NeedsYou(string line) =>
        line.StartsWith("the CLI in ", StringComparison.Ordinal) ||
        line.StartsWith("couldn't ", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("There's no ", StringComparison.Ordinal);

    /// <summary>Asks the Launcher to restart each hosted CLI billing the other mode, and says each one outside it once.</summary>
    private List<string> RequestRestarts(IReadOnlyList<HostSession> hosts, DateTime nowUtc)
    {
        var lines = new List<string>();
        if (ModeFile.Read() is not { } state) return lines;
        var name = BillingModes.Name(state.Mode);
        var stamp = state.SinceUtc.ToString("O", CultureInfo.InvariantCulture);
        var due = new List<CliBilling>();
        var failedOver = SafeFailedOver().Select(f => f.SessionId).ToHashSet(StringComparer.Ordinal);
        // The mode is the global login's (the fallback's): a CLI on its own per-CLI login bills that account (M.ORCH-T677).
        foreach (var c in LiveClis(hosts, nowUtc).Where(c => c.Account is null && c.Bills is { } b && b != state.Mode && !failedOver.Contains(c.SessionId)))
        {
            if (c.Host is null)
            {
                bool first;
                lock (gate) first = told.Add(c.SessionId + "@" + stamp);
                if (first)
                    lines.Add($"the CLI in {c.Where} (pid {c.Pid}) bills {BillingModes.Name(c.Bills!)} and isn't in a Launcher tab: close it and reopen it " +
                              $"(claude --resume {c.SessionId}) to bill {name}" + (state.Mode == BillingModes.Api ? " with ANTHROPIC_API_KEY set to the Vault key" : ""));
                continue;
            }
            if (state.Requested.Contains(c.SessionId)) continue;
            bool recentlyAsked;
            lock (gate) recentlyAsked = asked.TryGetValue(c.SessionId + "@" + stamp, out var at) && nowUtc - at < RetryAfter;
            if (recentlyAsked) continue;
            due.Add(c);
        }
        if (due.Count == 0) return lines;
        var sends = due.Select(c => (Cli: c, Sent: SafeSend(c.Host!, RestartResumeMessage(c, state.Mode, nowUtc)))).ToList();
        // Not held across this wait (it can take seconds of network/pipe I/O): the lock only ever guards the field access itself.
        Task.WaitAll([.. sends.Select(s => s.Sent)]);
        var requested = new List<string>();
        var refused = state.Refused.ToList();
        var newlyRefused = new List<string>();
        foreach (var (c, sent) in sends)
        {
            lock (gate) asked[c.SessionId + "@" + stamp] = nowUtc;
            if (sent.Result)
            {
                requested.Add(c.SessionId);
                refused.Remove(c.SessionId);
                lines.Add($"asked the Launcher to restart the CLI in {c.Where} (pid {c.Pid}) with claude --resume at its next idle point, so it bills {name}");
            }
            else if (!refused.Contains(c.SessionId))
            {
                refused.Add(c.SessionId);
                newlyRefused.Add(c.SessionId);
                lines.Add($"couldn't ask the Launcher tab running the CLI in {c.Where} (pid {c.Pid}) to restart it (no control pipe: a Launcher from before " +
                          $"M.LNCH-T38?): close it and reopen it (claude --resume {c.SessionId}) to bill {name}");
            }
        }
        // Sending can take seconds: re-read the mode file and record only onto the same switch. One made meanwhile (the context
        // gate's, after a /login) is never overwritten with this pass's older mode, and what it recorded is kept (M.ORCH-T454).
        if (ModeFile.Read() is not { } current || current.Mode != state.Mode || current.SinceUtc != state.SinceUtc) return lines;
        try
        {
            ModeFile.Write(current with
            {
                Requested = [.. current.Requested.Union(requested, StringComparer.Ordinal)],
                Refused = [.. current.Refused.Union(newlyRefused, StringComparer.Ordinal).Except(requested, StringComparer.Ordinal)],
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return lines;
    }

    /// <summary>The restart-resume request a Launcher tab's control pipe takes (docs/ORCHESTRATION.md, "Billing"): one JSON
    /// object on one line.</summary>
    public static string RestartResumeMessage(CliBilling cli, string mode, DateTime nowUtc) => JsonSerializer.Serialize(new JsonObject
    {
        ["type"] = "restart-resume",
        ["reason"] = "billing",
        ["billing"] = mode,
        ["session"] = cli.SessionId,
        ["cliPid"] = cli.Pid,
        ["cwd"] = cli.Cwd,
        ["requestedAt"] = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
    });

    private async Task<bool> SafeSend(HostSession host, string message)
    {
        try { return await Send(host, message).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException) { return false; }
    }

    /// <summary>The per-CLI logins' folders, to tell which account a CLI's own config folder is (seam).</summary>
    internal AccountDirs Accounts { get; init; } = new();

    /// <summary>
    /// The newest session of every running Claude CLI, from the context gate's state files written in the last day, with what
    /// it bills and the Launcher tab it's in.
    /// </summary>
    internal IReadOnlyList<CliBilling> LiveClis(IReadOnlyList<HostSession> hosts, DateTime nowUtc)
    {
        if (!Directory.Exists(SessionContextDir)) return [];
        var newest = new Dictionary<int, (DateTime At, CliBilling Cli)>();
        // One listing and unchanged files not opened again: this ran every refresh over 500+ state files (M.ORCH-T5531).
        foreach (var info in Sessions.ContextCycler.ListStates(SessionContextDir))
        {
            try
            {
                var written = info.LastWriteTimeUtc;
                if (nowUtc - written > TimeSpan.FromDays(1)) continue;
                if (JsonNode.Parse(Sessions.ContextCycler.ReadListed(info)) is not JsonObject o) continue;
                if (o["pid"] is not JsonValue p || !p.TryGetValue<int>(out var pid)) continue;
                var session = info.Name[..^".state.json".Length];
                string? Text(string n) => o[n] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                var cli = new CliBilling(pid, session, Text("cwd"), Text("auth"), null) { Line = Text("billing"),
                    Account = Accounts.Of(Text("config_dir"))?.Email };
                if (!newest.TryGetValue(pid, out var seen) || written > seen.At) newest[pid] = (written, cli);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        }
        return [.. newest.Values.Select(v => v.Cli).Where(c => IsAlive(c.Pid))
            .Select(c => hosts.Count == 0 ? c : c with { Host = HostOf(c.Pid, hosts) })
            .OrderBy(c => c.Cwd, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Pid)];
    }

    /// <summary>Records when the key was set aside, as the context gate does: by a hash of its last 20 characters, never the key.</summary>
    private void MarkSetAside(string key, DateTime nowUtc)
    {
        // An empty or torn file starts over rather than failing the switch with a JsonException (M.ORCH-T1967).
        JsonObject marks;
        try { marks = File.Exists(SetAsidePath) && JsonNode.Parse(File.ReadAllText(SetAsidePath)) is JsonObject o ? o : new JsonObject(); }
        catch (JsonException) { marks = new JsonObject(); }
        marks[KeyMark(key)] = (nowUtc - DateTime.UnixEpoch).TotalSeconds;
        Directory.CreateDirectory(SessionContextDir);
        var tmp = $"{SetAsidePath}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, marks.ToJsonString());
        File.Move(tmp, SetAsidePath, overwrite: true);
    }

    /// <summary>The context gate's <c>key_mark</c>: the first 16 hex digits of the SHA-256 of the key's last 20 characters.</summary>
    internal static string KeyMark(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ClaudeKeyChoice.Tail(key))))[..16];

    private string? SafeKey()
    {
        try { return VaultKey() is { Length: > 0 } k ? k.Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    private (string Path, DateTime Stamp, string? Tail, ClaudeLogin? Login, KeyChoice Choice)? config;

    /// <summary>The config's login and key choice, read again only when the file changed (it's large and rewritten often).
    /// The file read happens outside <see cref="gate"/> (two callers racing just redo it); only the cache's own read and
    /// write are guarded, so a reader on another thread can never see a torn (half-updated) tuple.</summary>
    private (ClaudeLogin? Login, KeyChoice Choice) Config(string? tail)
    {
        var stamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : default;
        lock (gate)
        {
            if (config is { } c && c.Path == ConfigPath && c.Stamp == stamp && (tail is null || c.Tail == tail))
                return (c.Login, tail is null ? KeyChoice.None : c.Choice);
        }
        var (login, choice) = ClaudeKeyChoice.Read(ConfigPath, tail);
        lock (gate)
        {
            config = (ConfigPath, stamp, tail, login, choice);
        }
        return (login, choice);
    }
}
