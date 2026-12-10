using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.TermHost;

/// <summary>
/// TermHost's command line (M.ORCH-T924):
/// <code>MindAttic.Orchestrator.TermHost [--launch] [--id &lt;id&gt;] [--cwd &lt;dir&gt;] [--env KEY=VALUE]... [--title &lt;text&gt;]
///     [--linger &lt;seconds&gt;] [--unlisted] [--menu] [-- &lt;command line&gt;]</code>
/// <list type="bullet">
/// <item><c>--launch</c> re-spawns the host detached and prints <c>{"id","pid","pipe"}</c> on one line.</item>
/// <item><c>--id</c> is the session id, which names the pipe and the log; a new 12-hex-character id when not given.</item>
/// <item><c>--env KEY=VALUE</c> sets a variable for the CLI (<c>KEY=</c> removes it); repeatable.</item>
/// <item><c>--login</c> and <c>--repo</c> (M.ORCH-T925) go in the session's registry file for the dashboard: the login (an
/// email) it runs on and what it runs for.</item>
/// <item><c>--linger</c> is how long the host stays after the CLI exits while no viewer has seen the exit (default 600).</item>
/// <item><c>--unlisted</c> (M.ORCH-T930) writes no registry file and announces nothing on the status bus: only a viewer told the
/// pipe can attach, and no dashboard opens a tab for it. For smoke tests beside a running dashboard.</item>
/// <item><c>--menu</c> (M.ORCH-T1256) marks the registry record <see cref="TermSessionRecord.IsMenu"/>: this is the Launcher's
/// own menu pane, not a CLI it opened, so the Team Wall can leave it out per the ExcludeLauncherFromTeamWall setting.</item>
/// <item><c>--peer-sid &lt;SID&gt;</c> and <c>--registry &lt;dir&gt;</c> (hub phase 2b, M.ORCH-T1667) mark a host the gateway started under
/// a member's own Windows account: its pipe is ACL'd to this account and that one peer (the host's user, which runs the daemon and
/// gateway) instead of this user only (<see cref="TermPipeAcl"/>), the peer may query and end this process, the registry file goes
/// in that folder (the member's own, which the host's user reads), nothing is announced on the bus (the peer's bus pipe is its
/// user's alone), and <c>--env</c> values have <c>%VARIABLES%</c> expanded from this account's own environment.</item>
/// <item>After <c>--</c>: the CLI, as arguments, or as one whole command line when it is a single argument with a space in it
/// (a PaneRequest's ProcessCommandLine). With none, <c>pwsh</c>, else <c>powershell.exe</c> when pwsh isn't installed; off Windows
/// the first of <see cref="TermShells"/> (M.ORCH-T4660).</item>
/// </list>
/// </summary>
internal sealed record HostOptions
{
    public const string Usage =
        "usage: MindAttic.Orchestrator.TermHost [--launch] [--id <id>] [--cwd <dir>] [--env KEY=VALUE]... [--title <text>] " +
        "[--login <email>] [--repo <name>] [--linger <seconds>] [--unlisted] [--menu] [--peer-sid <SID> --registry <dir>] [-- <command line>]";

    /// <summary>How long a host stays after its CLI exits when no viewer has seen the exit (spike section 1).</summary>
    public static readonly TimeSpan DefaultLinger = TimeSpan.FromMinutes(10);

    public string Id { get; init; } = "";
    public string? Cwd { get; init; }
    public IReadOnlyList<KeyValuePair<string, string?>> Env { get; init; } = [];
    public string? Title { get; init; }
    public string? Login { get; init; }
    public string? Repo { get; init; }
    public TimeSpan Linger { get; init; } = DefaultLinger;

    /// <summary>How long the keyboard holder must be idle before another viewer's keys take it (M.ORCH-T2558, <c>--input-handoff</c>
    /// seconds; the Vault's InputHandoffSeconds).</summary>
    public TimeSpan InputHandoff { get; init; } = TimeSpan.FromSeconds(TermProtocol.DefaultInputHandoffSeconds);

    /// <summary>How often the host reports its flow totals while they move (M.ORCH-T4116, <c>--flow-sample</c> milliseconds; the
    /// Vault's FlowSampleMs).</summary>
    public TimeSpan FlowSample { get; init; } = TimeSpan.FromMilliseconds(TermProtocol.DefaultFlowSampleMs);
    public bool Launch { get; init; }

    /// <summary>No registry file and no term-session announcement (<c>--unlisted</c>).</summary>
    public bool Unlisted { get; init; }

    /// <summary>This is the Launcher's own menu, not a CLI it opened (<c>--menu</c>, M.ORCH-T1256).</summary>
    public bool IsMenu { get; init; }

    /// <summary>The one other account allowed on this host's pipe (<c>--peer-sid</c>, hub phase 2b): set only on a host started under a
    /// member's own Windows account, for the host's user. Null for every ordinary host.</summary>
    public string? PeerSid { get; init; }

    /// <summary>The registry folder (<c>--registry</c>), else <see cref="TermSessions.DefaultDirectory"/>.</summary>
    public string? RegistryDir { get; init; }

    /// <summary>Whether this host runs for a peer under a member's account (<see cref="PeerSid"/>).</summary>
    public bool IsMemberHost => PeerSid is not null;

    /// <summary>Set on the host <c>--launch</c> starts: the launching process already applied <see cref="Env"/>, and the
    /// host inherits it, so no variable (a token) is ever on the long-lived host's command line.</summary>
    public bool EnvPrepared { get; init; }

    public IReadOnlyList<string> Command { get; init; } = [];

    public string PipeName => TermProtocol.PipeName(Id);

    /// <summary>The options in <paramref name="args"/>, or null with <paramref name="error"/> set.</summary>
    public static HostOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        string? id = null, cwd = null, title = null, login = null, repo = null, peerSid = null, registry = null;
        var env = new List<KeyValuePair<string, string?>>();
        var linger = DefaultLinger;
        var handoff = TimeSpan.FromSeconds(TermProtocol.DefaultInputHandoffSeconds);
        var flowSample = TimeSpan.FromMilliseconds(TermProtocol.DefaultFlowSampleMs);
        bool launch = false, prepared = false, unlisted = false, isMenu = false;
        var command = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var hasValue = i + 1 < args.Count;
            switch (arg)
            {
                case "--":
                    command.AddRange(args.Skip(i + 1));
                    i = args.Count;
                    break;
                case "--launch": launch = true; break;
                case "--env-prepared": prepared = true; break;
                case "--unlisted": unlisted = true; break;
                case "--menu": isMenu = true; break;
                case "--id" when hasValue: id = args[++i]; break;
                case "--cwd" when hasValue: cwd = args[++i]; break;
                case "--title" when hasValue: title = args[++i]; break;
                case "--login" when hasValue: login = args[++i]; break;
                case "--repo" when hasValue: repo = args[++i]; break;
                case "--peer-sid" when hasValue:
                    // An account's SID only: never a group (Everyone, Users...) that would open the pipe to many.
                    if (!OperatingSystem.IsWindows()) { error = TermPipeAcl.Unsupported; return null; }
                    if (TermPipeAcl.ParseSid(args[++i]) is not { } sid) { error = $"--peer-sid wants an account's SID, not '{args[i]}'."; return null; }
                    peerSid = sid.Value;
                    break;
                case "--registry" when hasValue:
                    registry = args[++i];
                    if (!Path.IsPathFullyQualified(registry)) { error = $"--registry wants a full path, not '{registry}'."; return null; }
                    break;
                case "--env" when hasValue:
                    var pair = args[++i];
                    var eq = pair.IndexOf('=');
                    if (eq <= 0) { error = $"--env wants KEY=VALUE, not '{pair}'."; return null; }
                    env.Add(new(pair[..eq], eq == pair.Length - 1 ? null : pair[(eq + 1)..]));
                    break;
                case "--input-handoff" when hasValue:
                    if (!int.TryParse(args[++i], out var handoffSeconds) || handoffSeconds < 0 || handoffSeconds > 3600) { error = $"--input-handoff wants seconds (0 to 3600), not '{args[i]}'."; return null; }
                    handoff = TimeSpan.FromSeconds(handoffSeconds);
                    break;
                case "--flow-sample" when hasValue:
                    if (!int.TryParse(args[++i], out var sampleMs) || sampleMs < 100 || sampleMs > 60000) { error = $"--flow-sample wants milliseconds (100 to 60000), not '{args[i]}'."; return null; }
                    flowSample = TimeSpan.FromMilliseconds(sampleMs);
                    break;
                case "--linger" when hasValue:
                    if (!int.TryParse(args[++i], out var seconds) || seconds < 0) { error = $"--linger wants seconds, not '{args[i]}'."; return null; }
                    // Capped below a wait's own limit (int.MaxValue ms, about 24.8 days): past it the wait threw and the host left
                    // as soon as the CLI did, the opposite of lingering.
                    linger = TimeSpan.FromSeconds(Math.Min(seconds, int.MaxValue / 1000));
                    break;
                default:
                    error = $"Unknown or incomplete argument '{arg}'.";
                    return null;
            }
        }
        // Checked directly, not through Sanitize (M.ORCH-T1423): Sanitize's hash suffix is never all dashes, so it could no
        // longer stand in for "this id has no letter or digit at all".
        if (id is not null && !id.Any(char.IsAsciiLetterOrDigit)) { error = $"--id '{id}' has no letter or digit."; return null; }
        // A member's host is always both: its registry file has to land where the peer reads it, never in this account's own folder.
        if ((peerSid is null) != (registry is null)) { error = "--peer-sid and --registry go together."; return null; }
        return new HostOptions
        {
            Id = id ?? TermProtocol.NewSessionId(), Cwd = cwd, Env = env, Title = title, Login = login, Repo = repo, Linger = linger, InputHandoff = handoff, FlowSample = flowSample, Launch = launch,
            EnvPrepared = prepared, Unlisted = unlisted, IsMenu = isMenu, Command = command, PeerSid = peerSid, RegistryDir = registry,
        };
    }

    /// <summary>The arguments the detached host is started with by <c>--launch</c>: these options without <c>--launch</c>
    /// and without <c>--env</c> (applied to the launching process's environment instead, which the host inherits).</summary>
    public IReadOnlyList<string> DetachedArguments()
    {
        var args = new List<string> { "--id", Id, "--env-prepared", "--linger", ((int)Linger.TotalSeconds).ToString(), "--input-handoff", ((int)InputHandoff.TotalSeconds).ToString(), "--flow-sample", ((int)FlowSample.TotalMilliseconds).ToString() };
        if (Cwd is not null) args.AddRange(["--cwd", Cwd]);
        if (Title is not null) args.AddRange(["--title", Title]);
        if (Login is not null) args.AddRange(["--login", Login]);
        if (Repo is not null) args.AddRange(["--repo", Repo]);
        if (Unlisted) args.Add("--unlisted");
        if (IsMenu) args.Add("--menu");
        if (PeerSid is not null) args.AddRange(["--peer-sid", PeerSid]);
        if (RegistryDir is not null) args.AddRange(["--registry", RegistryDir]);
        if (Command.Count > 0) { args.Add("--"); args.AddRange(Command); }
        return args;
    }

    /// <summary>The CLI's command line for CreateProcess. <paramref name="findOnPath"/> finds a bare program name on PATH
    /// (with .exe, .com, .cmd or .bat), returning its extension, or null. Throws <see cref="ArgumentException"/> when an
    /// argument for a .cmd or .bat can't be passed through cmd.exe safely (<see cref="Native.CmdQuote"/>).</summary>
    public string CommandLine(Func<string, string?> findOnPath)
    {
        if (Command.Count == 0)
            return OperatingSystem.IsWindows() ? findOnPath("pwsh") is not null ? "pwsh" : "powershell.exe" : TermShells.UnixDefault(TermShells.Current);
        // One argument with a space in it that names no file is a whole command line, run as it is.
        if (Command.Count == 1 && Command[0].IndexOfAny([' ', '\t']) >= 0 && !File.Exists(Command[0])) return Command[0];
        var line = string.Join(' ', Command.Select(Native.Quote));
        var first = Command[0];
        if (first.IndexOfAny(['\\', '/', ':']) >= 0 || Path.HasExtension(first)) return line;
        // CreateProcess runs only .exe files by bare name: a .cmd or .bat on PATH (npm's claude.cmd) goes through cmd, with
        // cmd's metacharacters made literal (M.ORCH-T996), or an argument with & | ^ % would run more than the CLI.
        return findOnPath(first) is ".cmd" or ".bat" ? "cmd.exe /d /c " + string.Join(' ', Command.Select(Native.CmdQuote)) : line;
    }

    /// <summary>The extension <paramref name="name"/> has on PATH (.exe, .com, .cmd or .bat, in that order), or null.</summary>
    public static string? FindOnPath(string name)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var dir in dirs)
            foreach (var ext in new[] { ".exe", ".com", ".cmd", ".bat" })
            {
                try { if (File.Exists(Path.Combine(dir, name + ext))) return ext; }
                catch (ArgumentException) { }
            }
        return null;
    }
}
