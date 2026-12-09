using System.Diagnostics;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;

namespace MindAttic.Orchestrator.Ui;

/// <summary>What the Welcome reads on each recheck (M.ORCH-T4058): Electron's welcome.ts WelcomeStatus.</summary>
/// <param name="MissingTools">The missing tools' names, empty when all are installed.</param>
/// <param name="ClaudeMissing">Whether Claude Code is among them: signing in needs it.</param>
/// <param name="FirstRepo">The first repo's folder: the one made here, else a git repo already in the workspace; null when none.</param>
public sealed record WelcomeStatus(IReadOnlyList<string> MissingTools, bool ClaudeMissing, bool GitHubSignedIn, string WorkspaceRoot,
    bool WorkspaceEmpty, bool ClaudeSignedIn, string? FirstRepo)
{
    /// <summary>Whether a new user still has something to do: no workspace yet, or no Claude account signed in.</summary>
    public bool Needed => WorkspaceEmpty || !ClaudeSignedIn;
}

/// <summary>One thing the workspace build says (M.ORCH-T4058): welcome.ts's BuildEvent, <paramref name="Kind"/> one of
/// <see cref="Line"/>, <see cref="ClonedKind"/>, <see cref="AskAppsKind"/>, <see cref="AppsDoneKind"/> and <see cref="ErrorKind"/>.</summary>
public sealed record WelcomeBuildEvent(string Kind, string? Text = null, int Cloned = 0, int AlreadyThere = 0,
    IReadOnlyList<string>? Failed = null, IReadOnlyList<string>? Retries = null, IReadOnlyList<string>? Apps = null, string? Message = null)
{
    public const string Line = "line", ClonedKind = "cloned", AskAppsKind = "askApps", AppsDoneKind = "appsDone", ErrorKind = "error";
}

/// <summary>What <see cref="WelcomeModel"/> reads and runs on this PC; a test swaps any of them, so it installs, signs in and
/// clones nothing.</summary>
public sealed record WelcomeMachine
{
    public Func<IReadOnlyList<SetupTools.Tool>> Missing { get; init; } = SetupTools.Missing;
    public Func<bool> GitHubSignedIn { get; init; } = SetupTools.GitHubSignedIn;
    public Func<string> WorkspaceRoot { get; init; } = () => OrchestratorOptions.Load(new JsonStore()).WorkspaceRoot;
    public Func<bool> ClaudeSignedIn { get; init; } = () => new AccountDirs().AnySignedIn;
    /// <summary>Whether this machine shows the Welcome at all; a client's setup is its host's.</summary>
    public Func<bool> ShowsWelcome { get; init; } = () => MachineTopology.Current.ShowsWelcome;
    public Func<string, string?> Find { get; init; } = SetupTools.Find;
    public Func<string, IEnumerable<string>, string, Task<(int Code, string Output)>> Run { get; init; } = SetupTools.RunAsync;
    public Func<string, Task<int>> RunVisible { get; init; } = SetupTools.RunVisibleAsync;
    /// <summary>Makes a folder the workspace; why it couldn't be saved, or null.</summary>
    public Func<string, string?> SaveWorkspaceRoot { get; init; } = WelcomeModel.SaveWorkspaceRoot;
    /// <summary>Signs an email's Claude account in; what to say about it.</summary>
    public Func<string, string> SignIn { get; init; } = WelcomeModel.SignInClaude;
    /// <summary>Opens a folder for the user.</summary>
    public Action<string> Reveal { get; init; } = dir => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose();
    public Func<string, IProgress<string>, Task<BootstrapResult>> CloneWorkspace { get; init; } =
        (folder, progress) => WorkspaceBootstrap.BuildAsync(folder, WorkspaceBootstrap.DefaultRootRemote, progress);
    public Func<string, WorkspaceManifest?> Manifest { get; init; } = WorkspaceBootstrap.Load;
    public Func<string, IReadOnlyList<string>> Apps { get; init; } = WorkspaceBootstrap.Apps;
    public Func<string, IProgress<string>, Task<IReadOnlyList<string>>> InstallApps { get; init; } =
        (folder, progress) => WorkspaceBootstrap.InstallAppsAsync(folder, progress);
}

/// <summary>
/// A new user's first run without WPF (M.ORCH-T4058, WPF's WelcomeWindow and BuildWorkspaceWindow): <see cref="RefreshAsync"/>
/// reads the tools, GitHub, the workspace, the Claude sign-in and the first repo into <see cref="Status"/>; each step is one
/// method, one at a time (<see cref="Busy"/>), leaving what happened in <see cref="Note"/> and the status read again;
/// <see cref="BuildAsync"/> clones the workspace, saying each thing as a <see cref="WelcomeBuildEvent"/> and waiting at the apps
/// question for <see cref="AnswerApps"/>. <see cref="Changed"/> fires when the status, the note or busy changes.
/// </summary>
public sealed class WelcomeModel(WelcomeMachine? machine = null)
{
    private readonly WelcomeMachine machine = machine ?? new();
    private TaskCompletionSource<bool>? appsAnswer;
    private int busy;

    /// <summary>This process's one Welcome.</summary>
    public static WelcomeModel Process { get; } = new();

    public event Action? Changed;

    /// <summary>The last read; nothing done until <see cref="RefreshAsync"/>.</summary>
    public WelcomeStatus Status { get; private set; } = new([], false, false, "", true, false, null);

    /// <summary>What the last step said; empty when nothing.</summary>
    public string Note { get; private set; } = "";

    /// <summary>Whether the Welcome is to show here: a new user still has something to do (<see cref="WelcomeStatus.Needed"/>) on a
    /// machine that shows it (M.ORCH-T4301), as WPF's App asks before WelcomeWindow.Needed.</summary>
    public bool NeededHere => machine.ShowsWelcome() && Status.Needed;

    public bool Busy => Volatile.Read(ref busy) == 1;

    /// <summary>The repo made here (M.ORCH-T1559), which the dashboard opens a CLI in once it's up; null when none.</summary>
    public string? CreatedRepo { get; private set; }

    /// <summary>Whether a new user still has something to do here, read now without asking GitHub.</summary>
    public static bool Needed(AccountDirs? dirs = null) =>
        WorkspaceBootstrap.IsEmpty(OrchestratorOptions.Load(new JsonStore()).WorkspaceRoot) || !(dirs ?? new AccountDirs()).AnySignedIn;

    /// <summary>GitHub's own rule for a repo's name: letters, digits, '.', '-', '_', at most 100.</summary>
    public static bool IsRepoName(string name) =>
        name.Length is > 0 and <= 100 && name is not "." and not ".." && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    /// <summary>Reads every step again. <c>gh auth status</c> can take 15 seconds, so it runs off the caller (M.ORCH-T1778).</summary>
    public async Task<WelcomeStatus> RefreshAsync()
    {
        var missing = machine.Missing();
        var gh = missing.All(t => t.Exe != "gh") && await Task.Run(machine.GitHubSignedIn).ConfigureAwait(false);
        var root = machine.WorkspaceRoot();
        var empty = WorkspaceBootstrap.IsEmpty(root);
        var repo = CreatedRepo is { } made ? Path.Combine(root, made) : empty ? null : FirstRepoIn(root);
        Status = new([.. missing.Select(t => t.Name)], missing.Any(t => t.Exe == "claude"), gh, root, empty, machine.ClaudeSignedIn(), repo);
        Changed?.Invoke();
        return Status;
    }

    /// <summary>A git repo already in the workspace, or null.</summary>
    private static string? FirstRepoIn(string root)
    {
        try { return Directory.EnumerateDirectories(root).FirstOrDefault(d => Directory.Exists(Path.Combine(d, ".git"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Installs whatever is missing in a PowerShell window the user can watch. False when a step is already running.</summary>
    public Task<bool> InstallToolsAsync() => StepAsync(async () =>
    {
        var missing = machine.Missing();
        if (missing.Count == 0) return;
        Say("Installing in the PowerShell window that opened; it closes when done.");
        var code = await machine.RunVisible(string.Join("\n", missing.Select(t => t.Install))).ConfigureAwait(false);
        Say(code == 0 ? "Tools installed." : $"The installer ended with exit code {code}: see its window, then Recheck.");
    });

    public Task<bool> ConnectGitHubAsync() => StepAsync(async () =>
    {
        Say("Signing in to GitHub in the window that opened: follow its browser prompt.");
        var code = await machine.RunVisible("gh auth login --hostname github.com --git-protocol https --web\nif ($LASTEXITCODE -eq 0) { gh auth setup-git }").ConfigureAwait(false);
        Say(code == 0 ? "GitHub connected." : "GitHub isn't connected yet: try again, or run gh auth login yourself.");
    });

    public Task<bool> SignInClaudeAsync(string email) => StepAsync(async () =>
    {
        if (AccountDirs.Normalize(email) is not { } address) { Say("Type your Claude account's whole email first."); return; }
        Say($"Opening {address}'s sign-in in a private browser window: sign in there as {address}…");
        Say(await Task.Run(() => machine.SignIn(address)).ConfigureAwait(false));
    });

    /// <summary>A workspace of your own (M.ORCH-T1557): <paramref name="folder"/>, given a README when it holds nothing.</summary>
    public Task<bool> StartEmptyWorkspaceAsync(string folder) => StepAsync(() =>
    {
        Directory.CreateDirectory(folder);
        if (WorkspaceBootstrap.IsEmpty(folder))
            File.WriteAllText(Path.Combine(folder, "README.md"),
                "# Workspace\n\nEach folder here is one repo the Orchestrator can run Claude CLIs in. Clone yours in:\n\n" +
                "    git clone https://github.com/<you>/<repo>.git\n\nthen refresh the dashboard (F5).\n");
        Say(machine.SaveWorkspaceRoot(folder) is { } error ? $"Couldn't save the workspace folder: {error}"
            : $"Workspace: {folder}. Clone your repos into it, then refresh the dashboard.");
        return Task.CompletedTask;
    });

    /// <summary>Points at a workspace folder already on this PC.</summary>
    public Task<bool> UseWorkspaceAsync(string folder) => StepAsync(() =>
    {
        Say(WorkspaceBootstrap.IsEmpty(folder) ? $"{folder} holds nothing: start an empty workspace there, or build MindAttic's into it."
            : machine.SaveWorkspaceRoot(folder) is { } error ? $"Couldn't save the workspace folder: {error}" : $"Workspace: {folder}");
        return Task.CompletedTask;
    });

    /// <summary>
    /// The first repo (M.ORCH-T1559): made on the signed-in GitHub account (<c>gh repo create --clone</c>, in the workspace), with
    /// a Hello World first commit (README.md and an empty .gitignore) pushed to main, then opened for the user's code. A PC with
    /// no git identity gets the GitHub account's name and its no-reply address, so the commit can be made.
    /// </summary>
    public Task<bool> CreateFirstRepoAsync(string name, bool isPrivate, string? description) => StepAsync(async () =>
    {
        name = name.Trim();
        if (!IsRepoName(name)) { Say("A repo name is letters, digits, '.', '-' or '_' (no spaces)."); return; }
        var root = machine.WorkspaceRoot();
        var dir = Path.Combine(root, name);
        if (Directory.Exists(dir)) { Say($"{dir} already exists: pick another name."); return; }
        if (machine.Find("gh") is not { } gh || machine.Find("git") is not { } git) { Say("git and the GitHub CLI are needed first (step 1)."); return; }
        Say($"Creating {name} on your GitHub…");
        var create = new List<string> { "repo", "create", name, isPrivate ? "--private" : "--public", "--clone" };
        if (description?.Trim() is { Length: > 0 } text) { create.Add("--description"); create.Add(text); }
        if (await machine.Run(gh, create, root).ConfigureAwait(false) is { Code: not 0 } made) { Say($"GitHub didn't create it: {made.Output.Trim()}"); return; }
        if ((await machine.Run(git, ["config", "--global", "user.email"], root).ConfigureAwait(false)).Output.Trim().Length == 0)
        {
            var login = (await machine.Run(gh, ["api", "user", "-q", ".login"], root).ConfigureAwait(false)).Output.Trim();
            var id = (await machine.Run(gh, ["api", "user", "-q", ".id"], root).ConfigureAwait(false)).Output.Trim();
            var fullName = (await machine.Run(gh, ["api", "user", "-q", ".name // .login"], root).ConfigureAwait(false)).Output.Trim();
            await machine.Run(git, ["config", "--global", "user.name", fullName.Length > 0 ? fullName : login], root).ConfigureAwait(false);
            await machine.Run(git, ["config", "--global", "user.email", $"{id}+{login}@users.noreply.github.com"], root).ConfigureAwait(false);
        }
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "README.md"), $"# {name}\n\nHello World\n");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "");
        foreach (var step in new[] { new[] { "checkout", "-B", "main" }, ["add", "-A"], ["commit", "-m", "Hello World"], ["push", "-u", "origin", "main"] })
            if (await machine.Run(git, step, dir).ConfigureAwait(false) is { Code: not 0 } failed)
            {
                Say($"git {step[0]} failed: {failed.Output.Trim()}");
                return;
            }
        CreatedRepo = name;
        OrchestratorLog.For("Welcome").Information("Welcome created the first repo {Repo:l}", dir);
        machine.Reveal(dir);
        Say($"{name} is on your GitHub and in {dir}, which just opened: drag your code into it. Then Open the dashboard, where a CLI starts in it: type /commit there.");
    });

    /// <summary>
    /// Clones MindAttic's workspace into <paramref name="folder"/> and makes it the workspace (WPF's BuildWorkspaceWindow): each
    /// line, then the clone's result with one <c>git clone</c> retry line per repo that failed, then the apps question when any
    /// repo has a deploy script, which waits for <see cref="AnswerApps"/>. True when the workspace is there to use, whatever is
    /// answered about the apps; false when a step is already running or the build failed (said as an error event).
    /// </summary>
    public async Task<bool> BuildAsync(string folder, Action<WelcomeBuildEvent> on)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return false;
        Changed?.Invoke();
        var log = OrchestratorLog.For("Welcome");
        var lines = new InlineProgress(line => on(new(WelcomeBuildEvent.Line, Text: line)));
        try
        {
            var r = await machine.CloneWorkspace(folder, lines).ConfigureAwait(false);
            on(new(WelcomeBuildEvent.ClonedKind, Cloned: r.Cloned, AlreadyThere: r.AlreadyThere, Failed: r.Failed, Retries: Retries(folder, r.Failed)));
            log.Information("Built the workspace in {Folder:l}: cloned {Cloned}, failed {Failed}", folder, r.Cloned, r.Failed.Count);
            if (machine.SaveWorkspaceRoot(folder) is { } error)
            {
                on(new(WelcomeBuildEvent.ErrorKind, Message: $"Couldn't save the workspace folder: {error}"));
                return false;
            }
            var apps = machine.Apps(folder);
            if (apps.Count > 0)
            {
                var answer = appsAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
                on(new(WelcomeBuildEvent.AskAppsKind, Apps: apps));
                if (await answer.Task.ConfigureAwait(false))
                {
                    var appsFailed = await machine.InstallApps(folder, lines).ConfigureAwait(false);
                    on(new(WelcomeBuildEvent.AppsDoneKind, Failed: appsFailed));
                    log.Information("Installed {Count} apps, {Failed} failed", apps.Count, appsFailed.Count);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            log.Error(ex, "Building the workspace in {Folder:l} failed", folder);
            on(new(WelcomeBuildEvent.ErrorKind, Message: ex.Message));
            return false;
        }
        finally
        {
            appsAnswer = null;
            Volatile.Write(ref busy, 0);
            await RefreshAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Answers the build's apps question; false when it isn't asking.</summary>
    public bool AnswerApps(bool yes) => appsAnswer?.TrySetResult(yes) ?? false;

    /// <summary>The retry that works anywhere, one <c>git clone</c> line per repo that failed (each failure starts "name:").</summary>
    private IReadOnlyList<string> Retries(string folder, IReadOnlyList<string> failed) =>
        failed.Count == 0 || machine.Manifest(folder) is not { } manifest ? []
            : [.. manifest.Repos.Where(m => failed.Any(f => f.StartsWith(m.Name + ":", StringComparison.Ordinal)))
                .Select(repo => $"git clone {repo.Remote} \"{Path.Combine(folder, repo.Name)}\"")];

    /// <summary>Makes <paramref name="folder"/> the workspace, as the orchestrator's own override of Vault Global's workspace root
    /// (M.ORCH-T1328), with the worktree root beside it unless one was chosen (M.ORCH-T1558); why it couldn't be saved, or null.
    /// Not LoadSettings: a settings.json that can't be read would be saved over with defaults (M.ORCH-T337).</summary>
    public static string? SaveWorkspaceRoot(string folder)
    {
        var store = new JsonStore();
        var log = OrchestratorLog.For("Welcome");
        try
        {
            var global = store.LoadGlobal();
            store.UpdateSettings(current =>
            {
                var settings = OrchestratorVaultSettings.WithWorkspaceRoot(current, folder, global);
                if (string.Equals(settings.WorktreeRoot, new OrchestratorSettings().WorktreeRoot, StringComparison.OrdinalIgnoreCase))
                    settings = settings with { WorktreeRoot = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) + ".worktrees") };
                return settings;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Error(ex, "Couldn't save the workspace folder");
            return ex.Message;
        }
        log.Information("Workspace set to {Root:l}", folder);
        return null;
    }

    /// <summary>Signs <paramref name="address"/>'s Claude account in on this PC and mints its token; what to say about it (never the token).</summary>
    public static string SignInClaude(string address)
    {
        var result = OwnLogins.SignIn(new AccountDirs(), address, sso: false, minting: new TokenMinting(LoginTokens.Default));
        OrchestratorLog.For("Welcome").Information("Welcome sign-in for {Email:l}: {Outcome}", address, result.Outcome);
        return result.Token is { } token ? $"{result.Message} {token.Message}" : result.Message;
    }

    private void Say(string text)
    {
        Note = text;
        Changed?.Invoke();
    }

    /// <summary>Runs one step: false when another is running; a failure is said in <see cref="Note"/>, and the status is read again.</summary>
    private async Task<bool> StepAsync(Func<Task> work)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return false;
        Changed?.Invoke();
        try { await work().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Welcome").Error(ex, "A welcome step failed");
            Say($"That didn't finish: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref busy, 0);
            await RefreshAsync().ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>Reports on the caller's thread, so a build's lines keep their order (Progress posts each to the pool).</summary>
    private sealed class InlineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
