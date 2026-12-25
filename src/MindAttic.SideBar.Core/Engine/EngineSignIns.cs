using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Engine.Contract;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;

namespace MindAttic.SideBar.Engine;

/// <summary>
/// The Engine API's sign-ins (M.ORCH-T5057): engine.logins.signIn and signInState, run in the daemon. A sign-in is
/// <c>orchestrator login --account &lt;email&gt; --result &lt;file&gt;</c> in a CliHost of its own, which runs <c>claude auth login</c>
/// on that login's own config folder (the global login's on its own), opens its browser page, checks who signed in and mints the
/// login's long-lived token. The person finishes in the browser, or in the CliHost's window when claude asks for the page's code
/// there; nothing typed or printed there is read, logged or answered here. The file holds the outcome's name only and is deleted
/// once read. One sign-in runs at a time on a machine.
/// </summary>
public sealed class EngineSignIns(JsonStore store)
{
    /// <summary>The sign-in's tab name.</summary>
    public const string Title = "Sign in";

    private sealed record Current(string Id, string Email, bool Global, string ResultPath, DateTime StartedUtc)
    {
        public EngineSignInState? Settled { get; init; }
    }

    private readonly Lock gate = new();
    private Current? current;

    /// <summary>Opens <paramref name="email"/>'s sign-in. The one already open for it is answered again; another login's refuses.</summary>
    public EngineSignInStarted Start(string email)
    {
        if (AccountDirs.Normalize(email) is not { } login) return new(false, null, $"\"{email}\" isn't an email address.");
        if (ApiKeyPerson.Is(login)) return new(false, null, "The API key isn't a login: it needs no sign-in.");
        lock (gate)
        {
            if (current is { } running && StateOf(running) is { State: EngineSignInPhase.Waiting })
                return running.Email == login
                    ? new(true, running.Id, Waiting(login))
                    : new(false, null, $"{running.Email}'s sign-in is open: finish it, or close its window, first.");
            if (BranchQueue.OrchestratorExe() is not { } exe)
                return new(false, null, "The orchestrator CLI isn't installed here (MindAttic.Orchestrator's run.ps1 installs it).");

            var dirs = new AccountDirs();
            var global = string.Equals(AccountDirs.Normalize(LoginLook.GlobalEmail(dirs)), login, StringComparison.Ordinal);
            var folder = Path.Combine(Path.GetDirectoryName(TermSessions.DefaultDirectory)!, "sign-ins");
            var result = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                Directory.CreateDirectory(folder);
                var pane = new PaneRequest($"{Title}: {login}", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
                {
                    Command = [exe, "login", "--account", login, "--result", result], Repo = Title, Email = login, IsSignIn = true,
                };
                // Signing in starts no work, so the memory and disk guards, which hold new CLIs, don't hold it.
                var id = NewCli.StartPane(store, pane, checkGuards: false);
                current = new(id, login, global, result, DateTime.UtcNow);
                OrchestratorLog.For("Engine").Information("engine.logins.signIn: {Login:l}'s sign-in opened as {Id:l}", login, id);
                return new(true, id, Waiting(login));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return new(false, null, ex.Message); }
        }
    }

    /// <summary>How sign-in <paramref name="id"/> stands.</summary>
    public EngineSignInState State(string id)
    {
        lock (gate)
            return current is { } c && c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                ? StateOf(c)
                : new(EngineSignInPhase.Failed, "The daemon restarted during the sign-in: the login's row says whether it is signed in.", null);
    }

    private EngineSignInState StateOf(Current c)
    {
        if (c.Settled is { } settled) return settled;
        // Whether its CliHost runs is read before the file: one that ends between the two has written it by then.
        var now = DateTime.UtcNow;
        var starting = now - c.StartedUtc < TermLauncher.DefaultRegisterWait * 2;
        var running = starting || TermSessions.Get(c.Id) is { Exited: false };
        if (Outcome(c.ResultPath) is { } outcome) return Settle(c, Said(c, outcome));
        if (!running) return Settle(c, No($"{c.Email} isn't signed in: its sign-in window closed before it finished."));
        var limit = TimeSpan.FromMinutes(store.LoadSettings().SignInWaitMinutes);
        if (now - c.StartedUtc < limit) return new(EngineSignInPhase.Waiting, Waiting(c.Email), null);
        EngineCliOwner.Stop(c.Id);
        return Settle(c, No($"{c.Email} isn't signed in: nobody finished it within {limit.TotalMinutes:0} minutes."));
    }

    private EngineSignInState Settle(Current c, EngineSignInState state)
    {
        current = c with { Settled = state };
        try { File.Delete(c.ResultPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        OrchestratorLog.For("Engine").Information("engine.logins.signIn: {Id:l} ended: {What:l}", c.Id, state.Message);
        return state;
    }

    private static EngineSignInState Said(Current c, OwnLoginOutcome outcome)
    {
        switch (outcome)
        {
            case OwnLoginOutcome.SignedIn or OwnLoginOutcome.AlreadySignedIn:
                var plan = PlanOf(c);
                return new(EngineSignInPhase.SignedIn, $"{c.Email} is signed in" + (plan is null ? "." : $" ({plan})."), plan);
            case OwnLoginOutcome.SignedInAsOther:
                return No($"The browser signed in as somebody else, not {c.Email}, so it was signed out again: sign in once more as {c.Email}.");
            default:
                return No($"{c.Email} isn't signed in: claude's sign-in didn't finish.");
        }
    }

    private static string? PlanOf(Current c)
    {
        var dirs = new AccountDirs();
        if (!c.Global) return dirs.For(c.Email).SignedInPlan;
        try { return AccountProfile.Read(dirs.HomeConfigPath)?.Plan; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    private static string Waiting(string email) =>
        $"Sign in as {email} in the browser window that opened and approve each page it shows. If a page gives you a code, paste it in the sign-in's own window.";

    private static EngineSignInState No(string why) => new(EngineSignInPhase.Failed, why, null);

    /// <summary>The outcome the CLI left in <paramref name="path"/>; null while it hasn't.</summary>
    private static OwnLoginOutcome? Outcome(string path)
    {
        try { return File.Exists(path) && Enum.TryParse<OwnLoginOutcome>(File.ReadAllText(path).Trim(), out var outcome) ? outcome : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
