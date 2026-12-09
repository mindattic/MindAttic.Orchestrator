using System.Globalization;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell.Code;

/// <summary>login/{email} (M.ORCH-T4471), as Electron's LoginPage.tsx: the login's CLI strip over its email and "N CLIs".</summary>
public partial class LoginPage : UserControl, IDisposable
{
    private readonly string _email;

    public LoginPage(string email)
    {
        InitializeComponent();
        _email = email;
        Strip.EntryChanged += Update;
        Strip.ShowLogin(email);
    }

    public void Dispose() => Strip.Dispose();

    private void Update()
    {
        var count = Strip.Entry?.Tabs.Count ?? 0;
        Empty.Title = _email;
        Empty.Description = count == 1 ? "1 CLI" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} CLIs";
    }
}

/// <summary>Registers the page every login/{email} route shows.</summary>
public sealed class LoginPageModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Page<OrchestratorRoute.Login>(route => new LoginPage(route.Email));
}
