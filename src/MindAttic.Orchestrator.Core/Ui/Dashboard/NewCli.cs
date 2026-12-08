using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The New CLI dialog's start without a window (M.ORCH-T3741): <see cref="NewCliCommand"/> checked against the Launcher's
/// providers, and a terminal CLI started headless on this machine the way a dispatched ticket's is (its <c>.pane</c> sidecar
/// first, then its TermHost), so any dashboard docks it under its login once the host registers. The WPF host handles the same
/// command with its own embedded tab instead; a peer machine's start and a chat page are its host's for now.
/// </summary>
public static class NewCli
{
    /// <summary>The page kinds a CLI opens as.</summary>
    public const string Terminal = "terminal", Chat = "chat";

    /// <summary>The Launcher's providers with the models each offers (<see cref="LauncherProviders.ModelsFor"/>).</summary>
    public static IReadOnlyList<CliProviderChoice> Providers(string? settingsPath = null) =>
        [.. LauncherProviders.All(settingsPath).Select(p => new CliProviderChoice(p.Key, p.Name, LauncherProviders.ModelsFor(p)))];

    /// <summary>What's wrong with <paramref name="p"/>'s provider, page kind and model, beside its login and repo.</summary>
    public static IEnumerable<string> Problems(NewCliCommand p, IReadOnlyList<CliProviderChoice>? providers = null)
    {
        var provider = p.Provider ?? Orchestrator.Providers.Claude;
        if (!(providers ?? Providers()).Any(c => c.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)))
            yield return $"Not a provider: \"{provider}\".";
        if (p.Kind is { } kind && kind != Terminal && kind != Chat)
            yield return $"Not a page kind: \"{kind}\" (terminal or chat).";
        if (p.Kind == Chat && !provider.Equals(Orchestrator.Providers.Claude, StringComparison.OrdinalIgnoreCase))
            yield return "Only Claude opens as a chat.";
        if (p.Model is { } model && model.Any(char.IsWhiteSpace))
            yield return $"Not a model id: \"{model}\".";
    }

    /// <summary>Handles <see cref="NewCliCommand"/> and <see cref="CliProvidersCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<NewCliCommand, bool>(NewCliCommand.Name, (p, ct) => Task.Run(() => Start(model, p), ct));
        commands.Handle<CliProvidersCommand, IReadOnlyList<CliProviderChoice>>(CliProvidersCommand.Name, _ => Providers());
    }

    /// <summary>Starts <paramref name="p"/>'s CLI headless on this machine; false, with why logged, when it can't.</summary>
    public static bool Start(DashboardModel model, NewCliCommand p)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("New CLI: {Repo:l} on {Login:l} not started: {Why:l}", p.Repo, p.Login, why);
            return false;
        }
        if (p.Machine is not null) return No($"a start on {p.Machine} goes through its gateway, which only the WPF host runs yet");
        if (p.Kind == Chat) return No("a chat page opens through ChatHost, which doesn't open chats yet");
        if (Directory(p.Repo) is not { } target) return No($"{p.Repo} is neither a roster repo nor a folder");
        if (!ApiKeyPerson.Is(p.Login) && AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(LoginLocks.Load(model.Store), email))
            return No($"{p.Login} is locked");
        var settings = model.Store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) return No(held);
        if (Dispatcher.LoginOf(p.Login) is not { } login) return No($"{p.Login} isn't signed in on this machine");

        var provider = p.Provider ?? Orchestrator.Providers.Claude;
        var request = model.Control.RepoPaneRequest(target.Title, target.Path, provider, string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt,
            login.ConfigDir, login.Email, model: string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim()) with { Elevated = p.Elevated };
        var id = Term.TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(request) with { Id = id };
        TermPaneFile.Write(id, request);
        try
        {
            if (spec.Elevated) TermLauncher.StartElevated(spec, TimeSpan.FromSeconds(settings.ElevatedTermWaitSeconds));
            else TermLauncher.Start(spec);
        }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(id);
            return No(ex.Message);
        }
        log.Information("New CLI: started {Provider:l} in {Repo:l} on {Login:l}", provider, target.Title, p.Login);
        return true;
    }

    /// <summary>Where <paramref name="repo"/> runs: an existing folder's full path as itself, else the roster repo of that name.</summary>
    internal static (string Title, string Path)? Directory(string repo, Func<IReadOnlyList<RosterProject>>? roster = null)
    {
        var text = repo.Trim();
        if (System.IO.Path.IsPathFullyQualified(text) && System.IO.Directory.Exists(text))
            return (System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(text)) is { Length: > 0 } name ? name : text, text);
        return (roster ?? (() => ProjectRoster.Load()))().FirstOrDefault(r => r.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } project
            ? (project.Name, project.Path) : null;
    }
}
