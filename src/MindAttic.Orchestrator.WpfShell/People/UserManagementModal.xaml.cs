using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.People;

/// <summary>
/// panel/users (M.ORCH-T4514), as Electron's people\UserManagementModal.tsx: Add login for an email, Sign in all and Report
/// (cmd.users.addLogin, cmd.users.signIn, cmd.report.usage, whose file is opened), then each roster member's credential state
/// from the users slice. A credential is only ever said to be saved or not: Edit... takes a new password in the kit's
/// MaSecretBox and saves or deletes it (cmd.users.saveCredential, cmd.users.deleteCredential); no password comes back here.
/// </summary>
public partial class UserManagementModal : UserControl, IDisposable
{
    private readonly SliceViewModel<UsersSlice> _users;
    private readonly Dictionary<string, CredentialRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private int _signingIn;

    public UserManagementModal()
    {
        InitializeComponent();
        _users = new SliceViewModel<UsersSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Users, Dispatcher);
        _users.PropertyChanged += (_, _) => Show();
    }

    public void Dispose() => _users.Dispose();

    private static Navigator Navigator => ((App)Application.Current).Navigator;

    /// <summary>Keeps a row per credential in the slice's order, updating the rows still there so an open Edit... stays open.</summary>
    private void Show()
    {
        var credentials = _users.Value?.Credentials ?? [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<CredentialRow>();
        foreach (var credential in credentials)
        {
            if (!seen.Add(credential.Email)) continue;
            if (!_rows.TryGetValue(credential.Email, out var row)) _rows[credential.Email] = row = new CredentialRow();
            row.Update(credential);
            order.Add(row);
        }
        foreach (var gone in _rows.Keys.Where(email => !seen.Contains(email)).ToList()) _rows.Remove(gone);
        if (order.Cast<UIElement>().SequenceEqual(Credentials.Children.Cast<UIElement>())) return;
        Credentials.Children.Clear();
        foreach (var row in order) Credentials.Children.Add(row);
    }

    private string Typed => Email.Text.Trim();

    private void OnEmailChanged(object sender, TextChangedEventArgs e) => ShowEmail();

    private void ShowEmail()
    {
        var problem = Typed.Length == 0 ? null : PeopleView.EmailProblem(Typed);
        EmailError.Text = problem ?? "";
        EmailError.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        AddLogin.IsEnabled = _signingIn == 0 && Typed.Length > 0 && problem is null;
        SignInAll.IsEnabled = _signingIn == 0;
    }

    private async void OnAddLogin(object sender, RoutedEventArgs e)
    {
        var email = Typed;
        if (await SigningIn(() => PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdUsersAddLogin, new CmdUsersAddLoginParams(email), "Couldn't add the login")))
            Email.Text = "";
    }

    private async void OnSignInAll(object sender, RoutedEventArgs e) =>
        await SigningIn(() => PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdUsersSignIn, new CmdUsersSignInParams(), "Couldn't sign in"));

    /// <summary>Add login and Sign in all stay off while either runs, as Electron's signingIn.</summary>
    private async Task<bool> SigningIn(Func<Task<bool>> call)
    {
        _signingIn++;
        ShowEmail();
        try
        {
            return await call();
        }
        finally
        {
            _signingIn--;
            ShowEmail();
        }
    }

    private async void OnReport(object sender, RoutedEventArgs e)
    {
        Report.IsEnabled = false;
        try
        {
            PeopleView.CarryOut(await PeopleView.CallAsync<HostInstruction>(OrchestratorMethodNames.CmdReportUsage, new CmdReportUsageParams(), "Couldn't write the report"));
        }
        finally
        {
            Report.IsEnabled = true;
        }
    }

    private void OnUsers(object sender, RoutedEventArgs e) => Navigator.Navigate(new OrchestratorRoute.Panel("people"));

    private void OnClose(object sender, RoutedEventArgs e) => Navigator.ClosePanel();

    /// <summary>
    /// One member's credential, as CredentialRow in UserManagementModal.tsx: name and email, saved or not, and Edit... opening an
    /// empty password box (never the saved one) with Save, Delete and Cancel.
    /// </summary>
    private sealed class CredentialRow : DockPanel
    {
        private readonly TextBlock _name = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _email = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _state = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        private readonly MaSecretBox _password = new() { Width = 200, Placeholder = "Password", Margin = new Thickness(0, 0, 8, 0) };
        private readonly Button _edit = Button("Edit…");
        private readonly Button _save = Button("Save", "MaPrimaryButton");
        private readonly Button _delete = Button("Delete");
        private readonly Button _cancel = Button("Cancel");
        private readonly StackPanel _editor = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        private UserCredentialRow _row = null!;
        private bool _busy;

        public CredentialRow()
        {
            Margin = new Thickness(0, 0, 0, 8);
            LastChildFill = true;
            _email.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
            _state.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
            _editor.Children.Add(_password);
            _editor.Children.Add(_save);
            _editor.Children.Add(_delete);
            _editor.Children.Add(_cancel);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(_state);
            actions.Children.Add(_edit);
            actions.Children.Add(_editor);
            SetDock(actions, Dock.Right);
            Children.Add(actions);
            var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            who.Children.Add(_name);
            who.Children.Add(_email);
            Children.Add(who);

            _password.SecretChanged += (_, _) => Enable();
            _edit.Click += (_, _) => Editing(true);
            _cancel.Click += (_, _) => Editing(false);
            _save.Click += async (_, _) => await Send(() => PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdUsersSaveCredential,
                new CmdUsersSaveCredentialParams(_row.Email, _password.GetSecret()), "Couldn't save the credential"));
            _delete.Click += async (_, _) => await Send(() => PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdUsersDeleteCredential,
                new CmdUsersDeleteCredentialParams(_row.Email), "Couldn't delete the credential"));
        }

        public void Update(UserCredentialRow row)
        {
            _row = row;
            _name.Text = row.Name;
            _email.Text = row.Email;
            _state.Text = PeopleView.CredentialState(row);
            AutomationProperties.SetName(this, $"{row.Name}: {_state.Text}");
            AutomationProperties.SetName(_edit, $"Edit the credential for {row.Name}");
            AutomationProperties.SetName(_password, $"Password for {row.Name}");
            Enable();
        }

        private void Editing(bool on)
        {
            _password.Clear();
            _edit.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            _editor.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Enable();
        }

        private async Task Send(Func<Task<bool>> call)
        {
            _busy = true;
            Enable();
            try
            {
                if (await call()) Editing(false);
            }
            finally
            {
                _busy = false;
                Enable();
            }
        }

        private void Enable()
        {
            _save.IsEnabled = !_busy && _password.HasValue;
            _delete.IsEnabled = !_busy && _row is { HasCredential: true };
        }

        private static Button Button(string text, string style = "MaButton")
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
            button.SetResourceReference(StyleProperty, style);
            return button;
        }
    }
}
