using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.People;

/// <summary>
/// User Settings (M.ORCH-T4562), as Electron's people\UserSettingsModal.tsx: the login's email (its ID, never edited), its name
/// and its own 5-hour and weekly cutoffs as /org limit sets them, filled from the users and charts slices until typed in.
/// Defaults fills in the default cutoffs; Save renames the login when its name changed (cmd.users.rename) and sends
/// cmd.orgs.limit, then closes; a problem or a failed call is said under the boxes.
/// </summary>
public partial class UserSettingsModal : UserControl, IDisposable
{
    public const int DefaultFiveHourPercent = 98;
    public const int DefaultWeeklyPercent = 90;

    private readonly OrchestratorClient _client = ((App)Application.Current).Host.Client;
    private readonly string _email;
    private readonly Action _close;
    private readonly SliceViewModel<UsersSlice> _users;
    private readonly SliceViewModel<ChartsSlice> _charts;
    private readonly HashSet<TextBox> _typed = [];
    private bool _filling;

    public UserSettingsModal(string email, Action close)
    {
        InitializeComponent();
        _email = email;
        _close = close;
        Email.Text = email;
        _users = new SliceViewModel<UsersSlice>(_client, OrchestratorStatePaths.Users, Dispatcher);
        _charts = new SliceViewModel<ChartsSlice>(_client, OrchestratorStatePaths.Charts, Dispatcher);
        _users.PropertyChanged += (_, _) => Fill();
        _charts.PropertyChanged += (_, _) => Fill();
        Fill();
    }

    /// <summary>A cutoff box's text as a percent: null when blank (left as it is), else 0 to 100 or a problem.</summary>
    public static (double? Value, string? Problem) PercentOf(string text, string what)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return (null, null);
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value is >= 0 and <= 100
            ? (value, null)
            : (null, $"The {what} cutoff is a percent from 0 to 100.");
    }

    /// <summary>Save's cmd.orgs.limit params, or the problem that stops it (as Core's OrgLimit check words them).</summary>
    public static (CmdOrgsLimitParams? Params, string? Problem) LimitParams(string email, string weeklyText, string fiveHourText)
    {
        if (PeopleView.EmailProblem(email) is { } emailProblem) return (null, emailProblem);
        var weekly = PercentOf(weeklyText, "weekly");
        var fiveHour = PercentOf(fiveHourText, "5-hour");
        if ((fiveHour.Problem ?? weekly.Problem) is { } problem) return (null, problem);
        if (weekly.Value is null && fiveHour.Value is null) return (null, "Give a weekly or 5-hour percentage, or reset.");
        return (new CmdOrgsLimitParams(email, weekly.Value, fiveHour.Value), null);
    }

    public void Dispose()
    {
        _users.Dispose();
        _charts.Dispose();
    }

    private UserRow? User => _users.Value?.Users.FirstOrDefault(user => string.Equals(user.Email, _email, StringComparison.OrdinalIgnoreCase));

    /// <summary>Each box not typed in shows the login's name and cutoffs as the slices hold them.</summary>
    private void Fill()
    {
        var chart = _charts.Value?.Charts.FirstOrDefault(c => string.Equals(c.Email, _email, StringComparison.OrdinalIgnoreCase));
        _filling = true;
        if (!_typed.Contains(LoginName) && User is { } user) LoginName.Text = user.Title;
        if (!_typed.Contains(FiveHour) && chart is not null) FiveHour.Text = chart.FiveHourCutoffPercent.ToString(CultureInfo.InvariantCulture);
        if (!_typed.Contains(Weekly) && chart is not null) Weekly.Text = chart.WeeklyCutoffPercent.ToString(CultureInfo.InvariantCulture);
        _filling = false;
    }

    private void OnTyped(object sender, TextChangedEventArgs e)
    {
        if (!_filling) _typed.Add((TextBox)sender);
    }

    private void OnDefaults(object sender, RoutedEventArgs e)
    {
        FiveHour.Text = DefaultFiveHourPercent.ToString(CultureInfo.InvariantCulture);
        Weekly.Text = DefaultWeeklyPercent.ToString(CultureInfo.InvariantCulture);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _close();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var (request, problem) = LimitParams(_email, Weekly.Text, FiveHour.Text);
        ShowProblem(problem);
        if (request is null) return;
        var newName = LoginName.Text.Trim();
        var rename = newName.Length > 0 && newName != User?.Title;
        Save.IsEnabled = false;
        _ = Task.Run(async () =>
        {
            string? error = null;
            var done = false;
            try
            {
                if (!rename || await _client.CallAsync<bool>(OrchestratorMethodNames.CmdUsersRename, new CmdUsersRenameParams(_email, newName)).ConfigureAwait(false))
                {
                    await _client.CallAsync<object>(OrchestratorMethodNames.CmdOrgsLimit, request).ConfigureAwait(false);
                    done = true;
                }
            }
            catch (Exception failure)
            {
                error = failure.Message;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                Save.IsEnabled = true;
                ShowProblem(error);
                if (done) _close();
            });
        });
    }

    private void ShowProblem(string? problem)
    {
        Problem.Text = problem ?? "";
        Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
