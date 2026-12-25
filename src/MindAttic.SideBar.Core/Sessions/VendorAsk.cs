using System.Diagnostics;
using System.Text;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// One question put to another vendor's CLI, headless, and its answer read back (M.ORCH-T5639): a Claude CLI asks Codex, a
/// Codex CLI asks Claude. The asked CLI runs in the asker's folder and can read it, but can change nothing: Codex in its
/// read-only sandbox, Claude in plan mode.
/// </summary>
public static class VendorAsk
{
    /// <summary>The answer, or why there isn't one.</summary>
    public sealed record Result(string? Answer, string? Error)
    {
        public bool Ok => Error is null;
    }

    /// <summary>One headless run: <paramref name="CommandLine"/> under <c>cmd /c</c> in <paramref name="Directory"/>, with
    /// <paramref name="Input"/> on stdin and <paramref name="Env"/> set over the asker's environment (a null value removes the
    /// variable). <paramref name="Env"/> can hold a login's token, so <see cref="ToString"/> names the variables only.</summary>
    public sealed record Command(string CommandLine, string Input, string Directory, IReadOnlyDictionary<string, string?> Env, TimeSpan Timeout)
    {
        /// <inheritdoc/>
        public override string ToString() => $"Command {{ CommandLine = {CommandLine}, Directory = {Directory}, Env = [{string.Join(", ", Env.Keys)}] }}";
    }

    /// <summary>How a <see cref="Command"/> ended: its exit code (null when it ran past its timeout and was stopped), and what it wrote.</summary>
    public sealed record Run(int? ExitCode, string Output, string Error);

    /// <summary>The most of a failed run's output an error carries, its end.</summary>
    private const int MaxErrorChars = 2000;

    /// <summary>Where the Codex exe is: this variable, else <c>codex</c> on PATH (as ChatHost's Codex engine finds it).</summary>
    public const string CodexExeEnvVar = "MINDATTIC_CODEX_EXE";

    /// <summary>Variables a Codex run never inherits: the Claude login's credentials.</summary>
    internal static readonly string[] ClaudeOnly = ["CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

    /// <summary>Variables a Claude run never inherits: OpenAI's key, and the asking CLI's process id, so a hook never takes
    /// the run for that CLI (as <see cref="Scheduling.DiffReview.RunClaude"/> drops it).</summary>
    internal static readonly string[] CodexOnly = ["OPENAI_API_KEY", "MINDATTIC_CLI_PID"];

    /// <summary>
    /// Asks <paramref name="vendor"/> (<see cref="Providers.Codex"/> or <see cref="Providers.Claude"/>, in any case)
    /// <paramref name="question"/> from <paramref name="directory"/>, on <paramref name="model"/> when one is named, and
    /// returns its answer. A run past <paramref name="timeout"/>, or cancelled, is stopped with every process it started.
    /// </summary>
    public static async Task<Result> AskAsync(string vendor, string question, string directory, string? model, TimeSpan timeout,
        CancellationToken ct = default, Func<Command, CancellationToken, Task<Run>>? run = null)
    {
        run ??= RunAsync;
        if (string.IsNullOrWhiteSpace(question)) return new(null, "there is no question to ask");
        if (!Directory.Exists(directory)) return new(null, $"{directory} isn't a folder");
        model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        var codex = vendor.Trim().Equals(Providers.Codex, StringComparison.OrdinalIgnoreCase);
        if (!codex && !vendor.Trim().Equals(Providers.Claude, StringComparison.OrdinalIgnoreCase))
            return new(null, $"\"{vendor}\" isn't a vendor to ask: {Providers.Codex.ToLowerInvariant()} or {Providers.Claude.ToLowerInvariant()}");
        var name = codex ? Providers.Codex : Providers.Claude;

        var answerPath = Path.Combine(Path.GetTempPath(), $"orchestrator-ask-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
        using var tracked = codex ? Activity.LedgerTemp.Track(answerPath) : null;
        try
        {
            var command = codex
                ? new Command(CodexCommandLine(directory, model, answerPath), question, directory, ClaudeOnly.ToDictionary(v => v, _ => (string?)null), timeout)
                : new Command(ClaudeCommandLine(model), question, directory, ClaudeEnv(), timeout);
            var ran = await run(command, ct).ConfigureAwait(false);
            if (ran.ExitCode is not { } code) return new(null, $"{name} ran past {timeout.TotalSeconds:0} seconds and was stopped");
            var said = codex ? (File.Exists(answerPath) ? File.ReadAllText(answerPath).Trim() : "") : ran.Output.Trim();
            if (code == 0 && said.Length > 0) return new(said, null);
            var why = ran.Error.Trim() is { Length: > 0 } error ? error : ran.Output.Trim();
            // Codex writes its whole session to stderr; why it failed is at the end.
            if (why.Length > MaxErrorChars) why = "..." + why[^MaxErrorChars..];
            return new(null, why.Length > 0 ? $"{name} exited {code}: {why}" : $"{name} exited {code} without an answer");
        }
        catch (OperationCanceledException)
        {
            return new(null, $"asking {name} was cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(null, ex.Message);
        }
        finally
        {
            try { File.Delete(answerPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The Codex run: <c>exec</c> in its read-only sandbox, the question on stdin, its last message written to
    /// <paramref name="answerPath"/>. On Windows <c>codex</c> is an npm <c>.cmd</c> shim, so every word is quoted for cmd.</summary>
    internal static string CodexCommandLine(string directory, string? model, string answerPath, string? exe = null)
    {
        exe ??= Environment.GetEnvironmentVariable(CodexExeEnvVar) is { Length: > 0 } set ? set : "codex";
        string[] args = ["exec", "-s", "read-only", "--skip-git-repo-check", "-C", Path.TrimEndingDirectorySeparator(directory),
            .. model is null ? Array.Empty<string>() : ["-m", model], "--output-last-message", answerPath, "-"];
        return string.Join(' ', args.Prepend(exe).Select(CmdQuote));
    }

    /// <summary>The Claude run: <c>-p</c> with the question on stdin, in plan mode (it reads the folder, edits nothing), no MCP servers.</summary>
    internal static string ClaudeCommandLine(string? model) =>
        $"claude --permission-mode plan --strict-mcp-config{(model is null ? "" : $" --model {CmdQuote(model)}")} -p";

    /// <summary>One argument quoted for cmd.exe, as ChatHost's <c>cmdQuote</c>: an embedded quote doubled.</summary>
    internal static string CmdQuote(string arg) => $"\"{arg.Replace("\"", "\"\"")}\"";

    /// <summary>
    /// What a Claude run's environment changes: <see cref="CodexOnly"/> removed, and its login's credentials set as
    /// <see cref="ClaudeLaunchEnv"/> sets a pane's. claude.exe hides its token from the shells it starts, so an agent's
    /// <c>orchestrator ask</c> inherits only the login folder, whose own sign-in may have run out. The login is the asker's
    /// (its <c>CLAUDE_CONFIG_DIR</c>); an asker without one, as a Codex CLI is, asks on the signed-in login with the most room.
    /// </summary>
    private static Dictionary<string, string?> ClaudeEnv()
    {
        var env = CodexOnly.ToDictionary(v => v, _ => (string?)null);
        var login = Environment.GetEnvironmentVariable(AccountDirs.EnvVar) is { Length: > 0 } configDir
            ? PaneRequest.LoginOf(configDir)
            : Scheduling.DiffReview.PickLogin(DateTime.UtcNow, null).Account?.Email;
        foreach (var (variable, value) in ClaudeLaunchEnv.Default.For(login, null, null).Env) env[variable] = value;
        return env;
    }

    private static async Task<Run> RunAsync(Command command, CancellationToken ct)
    {
        // cmd's own quoting, as BackgroundAgent runs claude: /s strips the outer pair and keeps the inner ones as written.
        var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command.CommandLine}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = command.Directory,
        };
        foreach (var (variable, value) in command.Env)
        {
            if (value is null) psi.Environment.Remove(variable);
            else psi.Environment[variable] = value;
        }
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("couldn't start cmd.exe");
        var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(command.Timeout);
        try
        {
            // A run that exits before reading its stdin breaks the pipe; its exit code and stderr say why.
            try
            {
                await p.StandardInput.WriteAsync(command.Input.AsMemory(), limit.Token).ConfigureAwait(false);
                p.StandardInput.Close();
            }
            catch (IOException) { }
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            return new(null, "", "");
        }
        // A grandchild that outlives the run can hold the pipes open: what arrived within 10s is what it said.
        await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None)).ConfigureAwait(false);
        return new(p.ExitCode, output.IsCompletedSuccessfully ? output.Result : "", error.IsCompletedSuccessfully ? error.Result : "");
    }
}
