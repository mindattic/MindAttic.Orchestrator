using System.IO;
using System.Text.Json;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Billing;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>A login the New CLI dialog offers on a machine (M.ORCH-T3489): this machine's from its login tab
/// (<see cref="Tab"/>), another's from the mesh sidebar's read. <see cref="Why"/> says why it can't start one, else empty.</summary>
public sealed record NewCliLogin(string Login, string Name, MainViewModel? Tab, string? Why)
{
    public bool IsAvailable => Why is null;
    public bool IsApiKey => Login.Equals(ApiKeyPerson.Email, StringComparison.OrdinalIgnoreCase);
    public double Opacity => IsAvailable ? 1.0 : 0.5;
    public string Text => Name.Equals(Login, StringComparison.OrdinalIgnoreCase) || Login.Length == 0 ? Name : $"{Name} ({Login})";
    public string ToolTip => Why ?? Text;
    public override string ToString() => Text;
}

/// <summary>A machine the New CLI dialog offers (M.ORCH-T3489): this one first, then every mesh member the sidebar lists;
/// <see cref="Why"/> greys an offline one and says why.</summary>
public sealed record NewCliMachine(string Key, string Name, bool IsHere, string? Why, IReadOnlyList<NewCliLogin> Logins)
{
    public bool IsAvailable => Why is null;
    public double Opacity => IsAvailable ? 1.0 : 0.5;
    public string Text => IsHere ? $"{Name} (this machine)" : Name;
    public string ToolTip => Why ?? (IsHere ? "Start the CLI here" : $"Start the CLI on {Name}");
    public override string ToString() => Text;
}

/// <summary>The New CLI dialog's machine and login picks (M.ORCH-T3489), the last ones remembered on this machine only
/// (<see cref="NewCliChoice"/>). The repo comes from the dialog's project tree.</summary>
public sealed class NewCliViewModel : ObservableObject
{
    private NewCliMachine? selectedMachine;
    private NewCliLogin? selectedLogin;

    public NewCliViewModel(IReadOnlyList<NewCliMachine> machines, NewCliChoice? last, string? preferLogin = null)
    {
        Machines = machines;
        var machine = (preferLogin is null ? machines.FirstOrDefault(m => m.Key.Equals(last?.Machine, StringComparison.OrdinalIgnoreCase)) : null)
            ?? machines.FirstOrDefault(m => m.IsHere) ?? machines.FirstOrDefault();
        SelectedMachine = machine;
        var login = preferLogin ?? last?.Login;
        if (login is not null && machine?.Logins.FirstOrDefault(l => l.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is { } found
            && (preferLogin is not null || !found.IsApiKey))
            SelectedLogin = found;
    }

    public IReadOnlyList<NewCliMachine> Machines { get; }

    public NewCliMachine? SelectedMachine
    {
        get => selectedMachine;
        set
        {
            if (!Set(ref selectedMachine, value)) return;
            Raise(nameof(Logins));
            Raise(nameof(HasNoLogins));
            Raise(nameof(IsPeer));
            SelectedLogin = Logins.FirstOrDefault(l => l.IsAvailable && !l.IsApiKey);
            Raise(nameof(Problem));
        }
    }

    public IReadOnlyList<NewCliLogin> Logins => selectedMachine?.Logins ?? [];

    public bool HasNoLogins => Logins.Count == 0;

    public NewCliLogin? SelectedLogin
    {
        get => selectedLogin;
        set { if (Set(ref selectedLogin, value)) Raise(nameof(Problem)); }
    }

    /// <summary>Why Start can't run with these picks (no repo aside), else null.</summary>
    public string? Problem =>
        selectedMachine is null ? "Pick a machine."
        : selectedMachine.Why is { } why ? $"{selectedMachine.Name} is unavailable: {why}"
        : selectedLogin is null ? (HasNoLogins ? $"No login is signed in on {(selectedMachine.IsHere ? "this machine" : selectedMachine.Name)}." : "Pick a login.")
        : selectedLogin.Why is { } loginWhy ? loginWhy
        : null;

    /// <summary>The picked machine is a mesh member (M.ORCH-T3490): Start goes through its gateway and may carry an opening prompt.</summary>
    public bool IsPeer => selectedMachine is { IsHere: false };

    /// <summary>The picked login's tab when Start can run here (this machine, a signed-in unlocked login), else null.</summary>
    public MainViewModel? StartTab => Problem is null ? selectedLogin?.Tab : null;

    /// <summary>This machine's pane and every mesh member's, as the sidebar lists them.</summary>
    internal static IReadOnlyList<NewCliMachine> From(MainViewModel root) =>
    [
        new(root.HereName, root.HereName, true, null,
            [.. root.LoginTabs.Where(t => t.IsPersonTab && t.IsTabSignedIn && t.ScopeEmail is { Length: > 0 })
                .Select(t => new NewCliLogin(t.ScopeEmail!, t.TabFaceTitle, t, t.CanAddCli ? null : t.AddCliLockedTip ?? "This login can't start a CLI right now."))]),
        .. root.MeshSidebarMachines.Select(m => new NewCliMachine(m.Machine, m.Name, false, m.Problem,
            [.. m.Logins.Where(l => l.Login.Length > 0).Select(l => new NewCliLogin(l.Login, l.Name, null,
                l.Add is null ? $"{l.Login} isn't signed in on {m.Name}." : null))])),
    ];
}

/// <summary>The New CLI dialog's last machine and login (M.ORCH-T3489), kept in this machine's own app data, never synced
/// across the mesh.</summary>
public sealed record NewCliChoice(string? Machine, string? Login)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "MindAttic.Orchestrator", "new-cli.json");

    public static NewCliChoice? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<NewCliChoice>(File.ReadAllText(FilePath)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            OrchestratorLog.For("Dashboard").Warning("New CLI: reading the last choice failed: {Error}", ex.Message);
            return null;
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OrchestratorLog.For("Dashboard").Warning("New CLI: saving the last choice failed: {Error}", ex.Message);
        }
    }
}
