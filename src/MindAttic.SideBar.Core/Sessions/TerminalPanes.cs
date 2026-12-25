using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Platform.Ipc;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// A CLI to open as a tab of a person's Terminals panel on the dashboard (M.ORCH-T810): a live ConPTY terminal (the Windows
/// Terminal renderer, through EasyWindowsTerminalControl) running <see cref="Command"/> in <see cref="Directory"/>. It goes on
/// the page of the login it runs on (<see cref="Login"/>: the email its <see cref="ConfigDir"/> folder is named for, else
/// <see cref="Email"/>, else the global login), titled and colored as that login's Windows Terminal tab would be.
/// <para>MindAttic.Launcher sends one down <see cref="PaneBroker.PipeName"/> (M.LNCH-T77) instead of opening a standalone
/// Windows Terminal window: the same <c>MindAttic.Launcher host …</c> command its wt tab would run, as JSON on one line.</para>
/// </summary>
/// <param name="Title">The tab's whole title, "RD: Repo [Claude]".</param>
/// <param name="Directory">The folder it runs in.</param>
public sealed record PaneRequest(string Title, string Directory)
{
    /// <summary>The process as its arguments, the executable first (a wt tab's <c>Command</c>): each is passed exactly.</summary>
    public IReadOnlyList<string>? Command { get; init; }

    /// <summary>Or the process as one Windows command line, run as it is, when <see cref="Command"/> isn't given.</summary>
    public string? CommandLine { get; init; }

    /// <summary>What it runs for, the tab's name without its badge and provider; the folder's name when not given.</summary>
    public string? Repo { get; init; }

    /// <summary>Which CLI provider the pane runs (<c>Claude</c>, <c>Codex</c>, <c>Gemini</c> or <c>Kimi</c>); it badges the tab.</summary>
    public string Provider { get; init; } = "Claude";

    /// <summary>The per-CLI login folder (<c>CLAUDE_CONFIG_DIR</c>) its CLI runs on, when known; null for none or the global login.</summary>
    public string? ConfigDir { get; init; }

    /// <summary>The login's email, when known: picks the person's page only where <see cref="ConfigDir"/> doesn't name one
    /// (see <see cref="Login"/>) -- a folder signed in as someone else is filed under the folder, not this.</summary>
    public string? Email { get; init; }

    /// <summary>The login's badge, "RD".</summary>
    public string? Initials { get; init; }

    /// <summary>The signed-in login's own name (M.ORCH-T1071, <see cref="LoginLook.Alias"/>), "Jordan": shown on the tab ahead
    /// of <see cref="Initials"/> when known, so the tab says whose CLI it is, not just its badge's letters. Null when the
    /// login's name isn't known (falls back to <see cref="Initials"/> alone).</summary>
    public string? Alias { get; init; }

    /// <summary>The tab's color, "#RRGGBB"; null for none.</summary>
    public string? TabColor { get; init; }

    /// <summary>This is the Launcher's own menu, not a CLI it opened (M.LNCH-T77): its tab sorts first among a login's
    /// Terminals panel tabs, and it's shown without a provider bracket.</summary>
    public bool IsMenu { get; init; }

    /// <summary>A login's sign-in (M.ORCH-T5057, <see cref="Engine.EngineSignIns"/>), not a CLI to work in: it is never saved with the
    /// open CLIs or reopened, since a restart would open somebody's sign-in page again.</summary>
    public bool IsSignIn { get; init; }

    /// <summary>Undocked (M.ORCH-T1448): its CLI runs on headless and no dashboard gives it a tab (not at start, resync or its
    /// host's own announce) until it's docked again.</summary>
    public bool Undocked { get; init; }

    /// <summary>A hosted CLI started this way registers no file and announces nothing on the status bus (M.ORCH-T1444,
    /// <c>HostOptions.Unlisted</c>): for a caller that deliberately runs a real CliHost beside a live dashboard (a smoke test,
    /// an integration test) and never wants that dashboard to open a tab for it.</summary>
    public bool Unlisted { get; init; }

    /// <summary>Its CLI needs to run elevated (M.ORCH-T1656, M.LNCH-T125 — MindAttic.Launcher's "Open Command Prompt (Admin)"
    /// and "Open PowerShell (Admin)"): the dashboard must run this under a CliHost started with a UAC prompt rather than its
    /// own in-process terminal, which can't elevate itself. <c>TerminalsViewModel.Open</c> refuses it when no CliHost is
    /// available rather than silently running it unelevated.</summary>
    public bool Elevated { get; init; }

    /// <summary>Where this tab sat among its login's tabs when it was first opened (M.ORCH-T1170): ticks, so later tabs sort
    /// after earlier ones. Saved in the session's <see cref="TermPaneFile"/> sidecar alongside everything else, so a session
    /// still live after a dashboard crash reattaches to the same spot in the tab strip instead of wherever reattachment order
    /// happens to put it. Null for a tab opened before this existed, or built straight from a record with no sidecar
    /// (<see cref="TermPaneFile.FromRecord"/>): it sorts after every tab that has one.</summary>
    public long? Order { get; init; }

    /// <summary>The name the person gave this tab by renaming it in place (M.ORCH-T1432); null keeps the name built from
    /// <see cref="Repo"/> and <see cref="Provider"/>. A display name only: the session's id is unchanged, and since it rides in
    /// the request, it is kept wherever the request is (the session's <see cref="TermPaneFile"/>, the session-restore file),
    /// so a renamed CLI keeps its name across a pop-out window, reattach and a dashboard restart.</summary>
    public string? CustomName { get; init; }

    /// <summary>The agent its CLI runs as (M.ORCH-T1743, <see cref="Term.AgentIds"/>): set as <see cref="Term.AgentIds.EnvVar"/> by
    /// <see cref="ProcessCommandLine"/> and on a CliHost's environment (<see cref="TermLaunchSpec.From"/>), so the id outlives
    /// the CLI's pid, a <c>/clear</c> and a restart, and its session's record carries it. Kept with the request (its sidecar),
    /// so a reattached tab keeps it too. Null for a pane that isn't an agent (a shell, the Launcher's menu).</summary>
    public string? AgentId { get; init; }

    /// <summary><see cref="CustomName"/> was given by the dashboard for what the CLI is doing (M.ORCH-T1817,
    /// <see cref="AutoTabName"/>), not typed by the person: such a name is reconsidered on the next pass, and a rename by hand
    /// clears this for good. Rides in the request with the name, so the difference survives a reattach and a restart.</summary>
    public bool AutoNamed { get; init; }

    /// <summary><see cref="Command"/> is vanilla claude.exe itself, not a Launcher <c>host</c> command (M.ORCH-T3321): there is no
    /// host to take <c>--config-dir</c> or the login's long-lived token, so <see cref="ProcessCommandLine"/> sets
    /// <c>CLAUDE_CONFIG_DIR</c> and that token on the CLI's own environment first.</summary>
    public bool DirectClaude { get; init; }

    /// <summary>A <see cref="DirectClaude"/> pane restarted onto the API key (M.ORCH-T3428, <see cref="TermRelaunch"/>): the key is on the
    /// CliHost's environment, so <see cref="DirectClaudeSetup"/> sets no login token (which would remove the key and bill the login)
    /// and only clears one it would inherit. Never saved: a reopened pane has no key on its environment, so it takes its login's token.</summary>
    [JsonIgnore]
    public bool BillsApiKey { get; init; }

    /// <summary>This direct claude.exe pane bills the Vault key (M.ORCH-T3431): restarted onto it (<see cref="BillsApiKey"/>), or
    /// opened on the API key's person, whose every CLI does, a reopened one included.</summary>
    [JsonIgnore]
    public bool UsesApiKey => DirectClaude && ClaudeLaunchEnv.BillsApiKey(Login, BillsApiKey ? ClaudeLaunchEnv.Api : null);

    /// <summary><see cref="Command"/> is a non-Claude provider's own exe (Codex, Gemini or Kimi, M.ORCH-T3322,
    /// <see cref="ProviderCommands"/>), not a Launcher <c>host</c> command: its key reaches it on the CliHost's environment
    /// (<see cref="TermLaunchSpec.From"/>) or in Kimi's config.toml, and a reopen drops its seed prompt.</summary>
    public bool DirectProvider { get; init; }

    /// <summary>The colour the person chose for this one tab with Change Color (M.ORCH-T1594), "#RRGGBB"; null follows its
    /// login's <see cref="TabColor"/>. Rides in the request like <see cref="CustomName"/>, so it's kept across reattach, a
    /// pop-out window and a dashboard restart.</summary>
    public string? CustomColor { get; init; }

    /// <summary>The colour the tab is drawn in: <see cref="CustomColor"/>, else its login's <see cref="TabColor"/>.</summary>
    [JsonIgnore]
    public string? EffectiveColor => CustomColor is { Length: > 0 } custom ? custom : TabColor;

    /// <summary>This request with its login's name and badge as <paramref name="look"/> has them now (M.ORCH-T1440): a login
    /// renamed, or given a new Prefix, in User Settings after its CLI opened. <see cref="Initials"/> and <see cref="Alias"/> take
    /// the new ones, and <see cref="Title"/>'s badge ("RD: Repo") the new badge; everything else, <see cref="CustomName"/> and
    /// the session it runs included, is kept. The same instance when nothing changes, or when it had no badge to begin with (a
    /// tab opened without a login's look, another provider's).
    /// <para>A tab opened in its login's colour takes the login's new one too (M.ORCH-T1594, Change Color on the person's tab);
    /// one opened with no colour isn't given one, and a <see cref="CustomColor"/> still wins where it's drawn.</para></summary>
    public PaneRequest WithLook(LoginLook look)
    {
        var color = TabColor is { Length: > 0 } && !string.Equals(TabColor, look.TabColor, StringComparison.OrdinalIgnoreCase) ? look.TabColor : TabColor;
        if (Initials is not { Length: > 0 } was) return color == TabColor ? this : this with { TabColor = color };
        var title = Rebadged(Title, [was], look.Initials);
        if (title == Title && look.Initials == Initials && look.Alias == Alias && color == TabColor) return this;
        return this with { Title = title, Initials = look.Initials, Alias = look.Alias, TabColor = color };
    }

    /// <summary><paramref name="title"/> with a leading badge from <paramref name="stale"/> ("RD: Repo") swapped for
    /// <paramref name="now"/> ("JR: Repo"), M.ORCH-T1440; as it is when it starts with none of them, or <paramref name="now"/>
    /// is blank.</summary>
    public static string Rebadged(string title, IEnumerable<string?> stale, string? now)
    {
        if (now is not { Length: > 0 } || title.StartsWith(now + ":", StringComparison.Ordinal)) return title;
        foreach (var old in stale)
            if (old is { Length: > 0 } && title.StartsWith(old + ":", StringComparison.Ordinal)) return now + title[old.Length..];
        return title;
    }

    /// <summary>Its login's look as it is now, read from the login's own <see cref="LoginLook.FileName"/> (M.ORCH-T1440): its
    /// <see cref="ConfigDir"/>'s, else its <see cref="Email"/>'s per-CLI login folder, else the global login's when it has
    /// neither. Null when that isn't known (an email with no login folder here) or the file can't be read. Reads files.</summary>
    public LoginLook? CurrentLook(AccountDirs? dirs = null)
    {
        try
        {
            if (ConfigDir is { Length: > 0 } dir) return LoginLook.ForConfigDir(dir);
            if (AccountDirs.Normalize(Email) is not { } email) return LoginLook.ForConfigDir(null);
            var own = (dirs ?? new AccountDirs()).For(email).Directory;
            return System.IO.Directory.Exists(own) ? LoginLook.For(own, email) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>The person whose page the tab goes on: the login folder it was started with (its <see cref="ConfigDir"/>, the
    /// CLAUDE_CONFIG_DIR the dashboard launched it on), else its email, or null for the global login's. The folder wins
    /// (M.ORCH-T1949): <see cref="Email"/> is the login look's, which can be the account the folder is OAuth-signed in as, and
    /// a folder signed in as someone else (honey's as ryandebraal) filed its CLIs under that other person's tree node.</summary>
    [JsonIgnore]
    public string? Login => LoginOf(ConfigDir) ?? AccountDirs.Normalize(Email);

    /// <summary>The name its tab shows: <see cref="Repo"/>, else its folder's name.</summary>
    [JsonIgnore]
    public string Name => Repo is { Length: > 0 } repo ? repo
        : Path.GetFileName(Path.TrimEndingDirectorySeparator(Directory ?? "")) is { Length: > 0 } folder ? folder : Title;

    /// <summary>The login a <c>CLAUDE_CONFIG_DIR</c> folder is: its folder's name when that's an email (a per-CLI login under
    /// <c>~/.claude-accounts</c>); null for none, or for the global login's <c>~/.claude</c>.</summary>
    public static string? LoginOf(string? configDir) =>
        string.IsNullOrWhiteSpace(configDir) ? null : AccountDirs.Normalize(Path.GetFileName(Path.TrimEndingDirectorySeparator(configDir.Trim())));

    /// <summary>A repo's CLI (not a menu or a plain command): the pane ensures its checkout first (M.ORCH-T3346).</summary>
    public bool IsRepoPane => !IsMenu && !string.IsNullOrWhiteSpace(Repo);

    /// <summary>Why it can't be opened, or null when it can.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Title)) return "No title.";
        // A repo pane's folder may not be cloned yet: the pane clones it before its CLI starts (M.ORCH-T3346, RepoCheckout), and ends
        // with a plain message when it can't.
        if (string.IsNullOrWhiteSpace(Directory) || (!System.IO.Directory.Exists(Directory) && !IsRepoPane)) return $"Folder not found: {Directory}";
        if (Command is { Count: > 0 } command) return string.IsNullOrWhiteSpace(command[0]) ? "No program to run." : null;
        return string.IsNullOrWhiteSpace(CommandLine) ? "No command to run." : null;
    }

    /// <summary>
    /// The command line the terminal starts: <see cref="Command"/> run by a PowerShell that first clears a stale
    /// <c>NO_COLOR</c> (which would strip every color from the CLI), sets <c>COLORTERM=truecolor</c> (the terminal renders
    /// 24-bit color) and <see cref="PaneBroker.InsideVariable"/> (so a Launcher inside it knows it runs in the Orchestrator's
    /// panel and sends its new CLIs here too, M.LNCH-T77). Encoded, so no quote, space or ';' in an argument is parsed on the
    /// way. A bare <see cref="CommandLine"/> is run by <c>cmd /d /c</c> after the same settings.
    /// </summary>
    public string ProcessCommandLine(string? pipeName = null)
    {
        if (!OperatingSystem.IsWindows()) return UnixCommandLine(pipeName);
        var setup = $"Remove-Item Env:NO_COLOR -ErrorAction SilentlyContinue; $env:COLORTERM = 'truecolor'; " +
                    $"$env:{PaneBroker.InsideVariable} = {AccountDirs.Ps(pipeName ?? PaneBroker.PipeName)}; " + ApiKeySetup() + DirectClaudeSetup() +
                    (Term.AgentIds.Normalize(AgentId) is { } agent ? $"$env:{Term.AgentIds.EnvVar} = {AccountDirs.Ps(agent)}; " : "");
        var run = Command is { Count: > 0 } command
            ? "& " + string.Join(' ', command.Select(AccountDirs.Ps))
            : $"& cmd.exe /d /c {AccountDirs.Ps(CommandLine ?? "")}";
        return JoinCommandLine(["powershell.exe", "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(setup + run + "; exit $LASTEXITCODE"))]);
    }

    /// <summary>
    /// Off Windows (M.ORCH-T4768): the same settings as <see cref="ProcessCommandLine"/> as an sh script, which the Unix pseudo-terminal
    /// runs under <c>/bin/sh -c</c>; then <see cref="Command"/>, each argument single-quoted, replaces the shell (<c>exec</c>), or a
    /// bare <see cref="CommandLine"/> runs as sh reads it. A login's token is never in it: CliHost's environment carries it
    /// (<see cref="ClaudeLaunchEnv.HostEnvironment"/>, M.ORCH-T4764).
    /// </summary>
    internal string UnixCommandLine(string? pipeName = null)
    {
        var setup = $"unset NO_COLOR; export COLORTERM=truecolor; " +
                    $"export {PaneBroker.InsideVariable}={Platform.Scripts.UnixScripts.Sh(pipeName ?? PaneBroker.PipeName)}; " + ApiKeySetup() + DirectClaudeSetup() +
                    (Term.AgentIds.Normalize(AgentId) is { } agent ? $"export {Term.AgentIds.EnvVar}={Platform.Scripts.UnixScripts.Sh(agent)}; " : "");
        return setup + (Command is { Count: > 0 } command
            ? "exec " + string.Join(' ', command.Select(Platform.Scripts.UnixScripts.Sh))
            : CommandLine ?? "");
    }

    /// <summary>What a <see cref="DirectClaude"/> pane sets before claude.exe starts (M.ORCH-T3321): its login's folder as
    /// <c>CLAUDE_CONFIG_DIR</c>, and the long-lived token (<see cref="LoginTokens.TabEnv"/>) a Launcher tab would have set. Then
    /// <see cref="BillingVariable"/> says which of them it started on (M.ORCH-T3553): <c>api</c> with the Vault key on its
    /// environment, <c>token</c> with the login's token, else <c>login</c>, so the context gate can name it though Claude Code
    /// hides those credentials from hooks. Empty otherwise. The rules are <see cref="ClaudeLaunchEnv"/>'s, which a chat shares (M.ORCH-T3652).</summary>
    internal string DirectClaudeSetup() => !DirectClaude ? "" : ClaudeLaunchEnv.Default.PaneSetup(ConfigDir, UsesApiKey);

    /// <summary>The variable a pane on the API key's person carries (M.ORCH-T906): <c>api</c>, so a process in it can tell it bills
    /// API credits. The key itself is never set here: MindAttic.Launcher reads it from the Vault at each CLI's launch.</summary>
    public const string BillingVariable = "MINDATTIC_CLAUDE_BILLING";

    /// <summary>
    /// The API key's person's own pane environment (M.ORCH-T906): its login folder as <c>CLAUDE_CONFIG_DIR</c>, and nothing
    /// inherited from the dashboard that would bill a Claude seat instead (<c>CLAUDE_CODE_OAUTH_TOKEN</c>) or a gateway
    /// (<c>ANTHROPIC_AUTH_TOKEN</c>); its Launcher and every CLI it hosts bill the Vault key. Empty for any other pane.
    /// </summary>
    internal string ApiKeySetup()
    {
        if (!Billing.ApiKeyPerson.Is(Login)) return "";
        var folder = ConfigDir is { Length: > 0 } dir ? dir : Billing.ApiKeyPerson.Dir(new AccountDirs()).Directory;
        if (!OperatingSystem.IsWindows())
            return $"export {AccountDirs.EnvVar}={Platform.Scripts.UnixScripts.Sh(folder)}; unset {LoginTokens.EnvVar} ANTHROPIC_AUTH_TOKEN; " +
                   $"export {BillingVariable}=api; ";
        return $"$env:{AccountDirs.EnvVar} = {AccountDirs.Ps(folder)}; " +
               $"Remove-Item Env:{LoginTokens.EnvVar} -ErrorAction SilentlyContinue; Remove-Item Env:ANTHROPIC_AUTH_TOKEN -ErrorAction SilentlyContinue; " +
               $"$env:{BillingVariable} = 'api'; ";
    }

    /// <summary>Arguments joined into one command line that <c>CommandLineToArgvW</c> splits back into the same arguments.</summary>
    internal static string JoinCommandLine(IEnumerable<string> args) => string.Join(' ', args.Select(QuoteArgument));

    internal static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            // Backslashes before a quote are doubled, and the quote escaped; anywhere else they stand as they are.
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        // Before the closing quote they're doubled too, or the last one would escape it.
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }
}

/// <summary>
/// The hosting entry point of the dashboard's Terminals panels (M.ORCH-T810): hands a <see cref="PaneRequest"/> to the open
/// dashboard, which opens it as a new tab on its person's page. The dashboard listens on <see cref="PipeName"/>, a pipe only
/// this Windows user can open; a client (MindAttic.Launcher, M.LNCH-T77) writes the request as one line of JSON and reads back
/// one line: empty when the tab opened, else why not. Nobody listening means no dashboard is open, and the caller opens its
/// CLI its own way (a Windows Terminal window).
/// </summary>
public static class PaneBroker
{
    /// <summary>The dashboard's pipe; one per Windows user, since each has their own dashboard.</summary>
    public static string PipeName { get; } = "mindattic-orchestrator-terminals-" +
        new string(Environment.UserName.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());

    /// <summary>Set inside every terminal of the panel to <see cref="PipeName"/>: a process that sees it runs inside the
    /// Orchestrator's panel, and opens its own new CLIs there too.</summary>
    public const string InsideVariable = "MINDATTIC_ORCHESTRATOR_TERMINALS";

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>The request as the one line the pipe carries.</summary>
    public static string Serialize(PaneRequest request) => JsonSerializer.Serialize(request, Json);

    /// <summary>A line off the pipe as a request; null when it isn't one.</summary>
    public static PaneRequest? Deserialize(string line) => JsonSerializer.Deserialize<PaneRequest>(line, Json);

    /// <summary>Sends <paramref name="request"/> to the dashboard; false when none is listening (none is open), so the caller
    /// opens it some other way. True with <paramref name="error"/> set when the dashboard took it but couldn't open it.</summary>
    public static bool TrySend(PaneRequest request, out string? error, string? pipeName = null, int connectMs = 1000)
    {
        error = null;
        using var pipe = new NamedPipeClientStream(".", IpcPipes.Name(pipeName ?? PipeName), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        try { pipe.Connect(connectMs); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
        try
        {
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
            // The write itself failing means the request never reached the dashboard: false, so the caller opens it another way (M.ORCH-T1969).
            try { writer.WriteLine(Serialize(request)); }
            catch (IOException) { return false; }
            var reply = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            error = string.IsNullOrEmpty(reply) ? null : reply;
        }
        // Taken but not answered: the dashboard has it, and may still open it, so it isn't opened a second time elsewhere.
        catch (Exception ex) when (ex is TimeoutException or IOException) { error = $"The dashboard took the terminal but didn't answer: {ex.Message}"; }
        return true;
    }

    /// <summary>Takes requests on <paramref name="pipeName"/> until <paramref name="ct"/> ends, opening each with
    /// <paramref name="open"/> (which answers with an error or null).</summary>
    public static async Task ServeAsync(Func<PaneRequest, Task<string?>> open, CancellationToken ct, string? pipeName = null)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(IpcPipes.Name(pipeName ?? PipeName), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); return; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pipe?.Dispose();
                OrchestratorLog.For("Terminals").Error(ex, "The terminals pipe couldn't listen; retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await AnswerAsync(pipe, open, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { OrchestratorLog.For("Terminals").Error(ex, "Answering a terminals-pipe request failed; contained"); }
            }); // not Task.Run(..., ct): a canceled ct would skip the body and leak the connected pipe (M.ORCH-T1969)
        }
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe, Func<PaneRequest, Task<string?>> open, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                string? error;
                try
                {
                    error = line is null ? "No request." : Deserialize(line) is { } request
                        ? request.Problem() ?? await open(request).ConfigureAwait(false) : "No request.";
                }
                catch (JsonException ex) { error = $"Unreadable request: {ex.Message}"; }
                catch (Exception ex) when (ex is not (IOException or OperationCanceledException or ObjectDisposedException))
                {
                    // Anything else open() throws still gets an answer, so the caller falls back to its own window at once.
                    OrchestratorLog.For("Terminals").Error(ex, "Opening a terminal tab failed");
                    error = $"The dashboard couldn't open the terminal: {ex.Message}";
                }
                await writer.WriteLineAsync((error ?? "").ReplaceLineEndings(" ")).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }
}
