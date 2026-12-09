using System.Windows;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Shell.Commands;

namespace MindAttic.Orchestrator.WpfShell.Dialogs;

/// <summary>What the New CLI dialog holds (M.ORCH-T4505); <c>Model</c> "" is the provider's own default, <c>Machine</c> null is this machine.</summary>
public sealed record NewCliForm(string Login, string Provider, string Model, string Repo, CliPageKind Kind, bool Elevated, string? Machine, string Prompt);

/// <summary>What the person has picked so far; anything not picked yet (null) resolves to its default (<see cref="NewCli.Resolve"/>).</summary>
public sealed record NewCliPicks(
    string Repo = "",
    CliPageKind Kind = CliPageKind.Terminal,
    bool Elevated = false,
    string? Login = null,
    string? Provider = null,
    string? Model = null,
    string? Machine = null,
    string Prompt = "");

/// <summary>
/// The New CLI dialog's rules (M.ORCH-T4505), as Electron's dialogs\newCli.ts: which logins and machines to offer, the
/// defaults, why Start can't run, and cmd.cli.new's params. Core checks its guards again; these only explain a disabled Start.
/// </summary>
public static class NewCli
{
    /// <summary>The API key's person (Core's ApiKeyPerson.Email): offered, never picked for anyone.</summary>
    public const string ApiKeyEmail = "api-key@mindattic.vault";

    /// <summary>The provider a CLI runs when none is picked, and the only one that opens as a chat.</summary>
    public const string Claude = "Claude";

    public static bool IsApiKey(string email) => string.Equals(email, ApiKeyEmail, StringComparison.OrdinalIgnoreCase);

    public static bool SupportsChat(string provider) => string.Equals(provider, Claude, StringComparison.OrdinalIgnoreCase);

    /// <summary>The other mesh machines a CLI can start on: the sidebar's online ones that aren't this machine.</summary>
    public static IReadOnlyList<SidebarMachine> PeerMachines(IEnumerable<SidebarMachine> machines) =>
        [.. machines.Where(m => !m.IsThis && m.Online)];

    /// <summary>Why a peer's login can't start a CLI there, or null when it can.</summary>
    public static string? PeerLoginProblem(SidebarLogin login, SidebarMachine machine) =>
        !login.SignedInThere ? $"{login.Name} isn't signed in on {machine.Name}."
        : login.Locked ? $"{login.Name} is locked."
        : null;

    /// <summary>The login a peer starts on: <paramref name="preferred"/> when it can start one there, else its first person who can. Never the API key.</summary>
    public static string DefaultPeerLogin(SidebarMachine machine, string? preferred)
    {
        var usable = machine.Logins.Where(l => !IsApiKey(l.Email) && PeerLoginProblem(l, machine) is null).ToList();
        var wanted = preferred is null ? null : usable.FirstOrDefault(l => string.Equals(l.Email, preferred, StringComparison.OrdinalIgnoreCase));
        return (wanted ?? usable.FirstOrDefault())?.Email ?? "";
    }

    /// <summary>Why Start can't run on peer <paramref name="machine"/> with these picks, else null: the peer's own Core checks its guards again.</summary>
    public static string? PeerFormProblem(NewCliForm form, SidebarMachine machine)
    {
        var login = machine.Logins.FirstOrDefault(l => l.Email == form.Login);
        if (login is null) return $"Pick a login signed in on {machine.Name}.";
        if (PeerLoginProblem(login, machine) is { } why) return why;
        if (form.Kind == CliPageKind.Chat) return "A chat opens on this machine only.";
        if (string.IsNullOrWhiteSpace(form.Repo)) return "Pick a repo, or type a folder's full path.";
        return null;
    }

    /// <summary>Why a login can't start a CLI, or null when it can (NewCliViewModel.From's Why).</summary>
    public static string? LoginProblem(LoginCard login) =>
        !login.SignedIn ? $"{login.DisplayName} isn't signed in on this machine."
        : login.Locked ? $"{login.DisplayName} is locked."
        : null;

    /// <summary>The logins to offer: the people first in the slice's order, the API key last.</summary>
    public static IReadOnlyList<LoginCard> LoginChoices(IEnumerable<LoginCard> logins)
    {
        var all = logins.ToList();
        return [.. all.Where(l => !IsApiKey(l.Email)), .. all.Where(l => IsApiKey(l.Email))];
    }

    /// <summary>The login the dialog starts on: <paramref name="preferred"/> when it can start one and isn't the API key, else the first person who can.</summary>
    public static string DefaultLogin(IReadOnlyList<LoginCard> logins, string? preferred = null)
    {
        var usable = logins.Where(l => !IsApiKey(l.Email) && LoginProblem(l) is null).ToList();
        var wanted = preferred is null ? null : usable.FirstOrDefault(l => string.Equals(l.Email, preferred, StringComparison.OrdinalIgnoreCase));
        return (wanted ?? usable.FirstOrDefault())?.Email ?? "";
    }

    /// <summary>The models to offer for <paramref name="provider"/>: its current one first, then the known ones.</summary>
    public static IReadOnlyList<string> ModelsFor(IReadOnlyList<CliProvider> providers, string provider) =>
        providers.FirstOrDefault(p => string.Equals(p.Key, provider, StringComparison.OrdinalIgnoreCase))?.Models ?? [];

    /// <summary>The form for <paramref name="picks"/>: the default login, Claude (else the first provider), the provider's first model, and terminal for one that can't open as a chat.</summary>
    public static NewCliForm Resolve(NewCliPicks picks, IReadOnlyList<LoginCard> logins, IReadOnlyList<CliProvider> providers)
    {
        var provider = picks.Provider ?? (providers.Any(p => p.Key == Claude) ? Claude : providers.FirstOrDefault()?.Key ?? Claude);
        return new NewCliForm(
            picks.Login ?? DefaultLogin(logins),
            provider,
            picks.Model ?? ModelsFor(providers, provider).FirstOrDefault() ?? "",
            picks.Repo,
            SupportsChat(provider) ? picks.Kind : CliPageKind.Terminal,
            picks.Elevated,
            picks.Machine,
            picks.Prompt);
    }

    /// <summary>Why Start can't run with these picks on this machine, else null.</summary>
    public static string? FormProblem(NewCliForm form, IReadOnlyList<LoginCard> logins)
    {
        if (logins.Count == 0) return "No login is signed in on this machine.";
        var login = logins.FirstOrDefault(l => l.Email == form.Login);
        if (login is null) return "Pick a login.";
        if (LoginProblem(login) is { } why) return why;
        if (form.Provider.Length == 0) return "Pick a provider.";
        if (form.Kind == CliPageKind.Chat && !SupportsChat(form.Provider)) return "Only Claude opens as a chat.";
        if (string.IsNullOrWhiteSpace(form.Repo)) return "Pick a repo, or type a folder's full path.";
        return null;
    }

    /// <summary>cmd.cli.new's params for the form: only what differs from the defaults is sent.</summary>
    public static CmdCliNewParams Params(NewCliForm form) => new(
        form.Login,
        form.Repo.Trim(),
        Machine: form.Machine,
        Prompt: string.IsNullOrWhiteSpace(form.Prompt) ? null : form.Prompt.Trim(),
        Provider: form.Provider,
        Model: form.Model.Length > 0 ? form.Model : null,
        Kind: form.Kind != CliPageKind.Terminal ? form.Kind : null,
        Elevated: form.Elevated ? true : null);
}

/// <summary>Registers New CLI… (Dashboard menu, Ctrl+Shift+N) under Electron's id, orchestrator.newCli (M.ORCH-T4505).</summary>
public sealed class NewCliModule : IShellModule
{
    public void Register(ShellRegistry registry) =>
        registry.Command(new ShellCommand("orchestrator.newCli", "New CLI…", () => NewCliDialog.Open(), "Ctrl+Shift+N"));
}
