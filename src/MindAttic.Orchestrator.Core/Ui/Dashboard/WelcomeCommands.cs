namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Reads every step of the Welcome again.</summary>
public sealed record WelcomeRecheckCommand
{
    public const string Name = "cmd.welcome.recheck";
}

/// <summary>Installs the missing tools in a window the person watches.</summary>
public sealed record WelcomeInstallToolsCommand
{
    public const string Name = "cmd.welcome.tools.install";
}

/// <summary>Signs GitHub in through gh.</summary>
public sealed record WelcomeConnectGitHubCommand
{
    public const string Name = "cmd.welcome.github.connect";
}

/// <summary>Signs the Claude account <paramref name="Email"/> in.</summary>
public sealed record WelcomeSignInClaudeCommand(string Email)
{
    public const string Name = "cmd.welcome.claude.signIn";
}

/// <summary>Makes the empty <paramref name="Folder"/> the workspace.</summary>
public sealed record WelcomeStartEmptyWorkspaceCommand(string Folder)
{
    public const string Name = "cmd.welcome.workspace.startEmpty";
}

/// <summary>Makes <paramref name="Folder"/>, which already holds repos, the workspace.</summary>
public sealed record WelcomeUseWorkspaceCommand(string Folder)
{
    public const string Name = "cmd.welcome.workspace.use";
}

/// <summary>Creates the first repo <paramref name="Name"/> on GitHub and clones it into the workspace.</summary>
public sealed record WelcomeCreateRepoCommand(string Name, bool IsPrivate, string? Description)
{
    public const string CommandName = "cmd.welcome.repo.create";
}

/// <summary>Starts building MindAttic's workspace in <paramref name="Folder"/>, said as <see cref="WelcomeCommands.BuildEvent"/> events.</summary>
public sealed record WelcomeBuildCommand(string Folder)
{
    public const string Name = "cmd.welcome.build";
}

/// <summary>Answers the build's apps question.</summary>
public sealed record WelcomeAnswerAppsCommand(bool Yes)
{
    public const string Name = "cmd.welcome.build.answer";
}

/// <summary>The welcome slice (M.ORCH-T4199): what <see cref="WelcomeModel"/> read last, whether a new user still has something to
/// do, what the last step said, whether a step or the build runs, and the repo the Welcome created.</summary>
public sealed record WelcomeSlice(WelcomeStatus Status, bool Needed, string Note, bool Busy, string? CreatedRepo)
{
    public static WelcomeSlice Of(WelcomeModel welcome) => new(welcome.Status, welcome.Status.Needed, welcome.Note, welcome.Busy, welcome.CreatedRepo);
}

/// <summary>
/// The Welcome over the contract (M.ORCH-T4199): <see cref="WelcomeModel"/>'s status as the welcome slice, published again on each
/// of its changes, its steps as <c>cmd.welcome.*</c>, each answering false when a step is already running, and the workspace
/// build's <see cref="WelcomeBuildEvent"/>s as <see cref="BuildEvent"/> events a host forwards from <see cref="Published"/>.
/// </summary>
public sealed class WelcomeCommands
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, WelcomeCommands> Owned = [];

    /// <summary>The event each thing the workspace build says is published as.</summary>
    public const string BuildEvent = "welcome.build";

    private readonly WelcomeModel welcome;

    /// <summary><paramref name="welcome"/> over the contract; its slice follows it from now on.</summary>
    public WelcomeCommands(WelcomeModel welcome)
    {
        this.welcome = welcome;
        Source = new(Contract.OrchestratorStatePaths.Welcome, WelcomeSlice.Of(welcome));
        welcome.Changed += () => Source.Set(WelcomeSlice.Of(welcome));
    }

    /// <summary><paramref name="model"/>'s one, over the process's Welcome (<see cref="WelcomeModel.Process"/>), which is read
    /// once off the caller when it is made.</summary>
    public static WelcomeCommands For(DashboardModel model) => Owned.GetValue(model, owner =>
    {
        var made = new WelcomeCommands(WelcomeModel.Process);
        _ = Task.Run(made.RecheckAsync);
        return made;
    });

    /// <summary>The welcome slice.</summary>
    public UiSliceValue<WelcomeSlice> Source { get; }

    /// <summary>Raised with <see cref="BuildEvent"/> and each <see cref="WelcomeBuildEvent"/> of a build <c>cmd.welcome.build</c> started.</summary>
    public event Action<string, object>? Published;

    /// <summary>Reads every step again; false when a step is already running, or it couldn't be read. Never throws.</summary>
    public async Task<bool> RecheckAsync()
    {
        if (welcome.Busy) return false;
        try
        {
            await welcome.RefreshAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Welcome").Warning(ex, "The Welcome's status couldn't be read");
            return false;
        }
    }

    /// <summary>Starts the build of <paramref name="folder"/> off the caller; false when a step is already running.</summary>
    public bool StartBuild(string folder)
    {
        if (welcome.Busy) return false;
        _ = Task.Run(async () =>
        {
            try { await welcome.BuildAsync(folder, e => Published?.Invoke(BuildEvent, e)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OrchestratorLog.For("Welcome").Error(ex, "Building the workspace in {Folder:l} failed; contained", folder);
                Published?.Invoke(BuildEvent, new WelcomeBuildEvent(WelcomeBuildEvent.ErrorKind, Message: ex.Message));
            }
        });
        return true;
    }

    /// <summary>Declares and handles every <c>cmd.welcome.*</c> on <paramref name="commands"/> over <paramref name="model"/>'s Welcome.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        WelcomeModel Welcome() => For(model).welcome;
        commands.Declare<WelcomeRecheckCommand, bool>(WelcomeRecheckCommand.Name, "the Welcome's Check again (WelcomeWindow)");
        commands.Handle<WelcomeRecheckCommand, bool>(WelcomeRecheckCommand.Name, (_, _) => For(model).RecheckAsync());
        commands.Declare<WelcomeInstallToolsCommand, bool>(WelcomeInstallToolsCommand.Name, "the Welcome's Install tools (WelcomeWindow)");
        commands.Handle<WelcomeInstallToolsCommand, bool>(WelcomeInstallToolsCommand.Name, (_, _) => Welcome().InstallToolsAsync());
        commands.Declare<WelcomeConnectGitHubCommand, bool>(WelcomeConnectGitHubCommand.Name, "the Welcome's Connect GitHub (WelcomeWindow)");
        commands.Handle<WelcomeConnectGitHubCommand, bool>(WelcomeConnectGitHubCommand.Name, (_, _) => Welcome().ConnectGitHubAsync());
        commands.Declare<WelcomeSignInClaudeCommand, bool>(WelcomeSignInClaudeCommand.Name, "the Welcome's Sign in (WelcomeWindow)", p => Blank(p.Email, "email"));
        commands.Handle<WelcomeSignInClaudeCommand, bool>(WelcomeSignInClaudeCommand.Name, (p, _) => Welcome().SignInClaudeAsync(p.Email.Trim()));
        commands.Declare<WelcomeStartEmptyWorkspaceCommand, bool>(WelcomeStartEmptyWorkspaceCommand.Name, "the Welcome's Start empty (WelcomeWindow)", p => Blank(p.Folder, "folder"));
        commands.Handle<WelcomeStartEmptyWorkspaceCommand, bool>(WelcomeStartEmptyWorkspaceCommand.Name, (p, _) => Welcome().StartEmptyWorkspaceAsync(p.Folder));
        commands.Declare<WelcomeUseWorkspaceCommand, bool>(WelcomeUseWorkspaceCommand.Name, "the Welcome's I already have my repos (WelcomeWindow)", p => Blank(p.Folder, "folder"));
        commands.Handle<WelcomeUseWorkspaceCommand, bool>(WelcomeUseWorkspaceCommand.Name, (p, _) => Welcome().UseWorkspaceAsync(p.Folder));
        commands.Declare<WelcomeCreateRepoCommand, bool>(WelcomeCreateRepoCommand.CommandName, "the Welcome's Create repo (WelcomeWindow)",
            p => WelcomeModel.IsRepoName(p.Name ?? "") ? [] : ["That isn't a repo name."]);
        commands.Handle<WelcomeCreateRepoCommand, bool>(WelcomeCreateRepoCommand.CommandName, (p, _) => Welcome().CreateFirstRepoAsync(p.Name, p.IsPrivate, p.Description));
        commands.Declare<WelcomeBuildCommand, bool>(WelcomeBuildCommand.Name, "Build MindAttic's workspace (BuildWorkspaceWindow)", p => Blank(p.Folder, "folder"));
        commands.Handle<WelcomeBuildCommand, bool>(WelcomeBuildCommand.Name, p => For(model).StartBuild(p.Folder));
        commands.Declare<WelcomeAnswerAppsCommand, bool>(WelcomeAnswerAppsCommand.Name, "the build's apps question (BuildWorkspaceWindow)");
        commands.Handle<WelcomeAnswerAppsCommand, bool>(WelcomeAnswerAppsCommand.Name, p => Welcome().AnswerApps(p.Yes));
    }

    private static IEnumerable<string> Blank(string? value, string what) => string.IsNullOrWhiteSpace(value) ? [$"The {what} is blank."] : [];
}
