using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.People;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Pacing;

/// <summary>
/// panel/pacing (M.ORCH-T4502), as Electron's pacing\PacingPanel.tsx and pacing.ts, over Core's unattended slice: the master
/// /allocate switch (cmd.unattended.pauseAll and resumeAll), pacing on or off (cmd.settings.set Pacing), each login with its
/// usage against its cutoffs (Cutoffs… opens User Settings over the panel, M.ORCH-T4562), its allowance past the weekly target (cmd.orgs.allow and disallow) and its lock
/// (cmd.users.lock), and each CLI's /allocate (cmd.allocate.set for that CLI alone), the other machines' CLIs naming their
/// machine. Nothing changes on its own: each control sends only what the person sets, on a pool thread, and is disabled
/// while its call is out. The API key is never listed.
/// </summary>
public partial class PacingPanel : UserControl, IDisposable
{
    private readonly OrchestratorClient _client = ((App)Application.Current).Host.Client;
    private readonly SliceViewModel<UnattendedSlice> _unattended;
    private (bool On, bool Was)? _pacingSet;

    public PacingPanel()
    {
        InitializeComponent();
        _unattended = new SliceViewModel<UnattendedSlice>(_client, OrchestratorStatePaths.Unattended, Dispatcher);
        _unattended.PropertyChanged += (_, _) => Show();
    }

    /// <summary>"42% of 98%", or "? of 98%" while the usage isn't known.</summary>
    public static string UsageText(double? used, long cutoffPercent) =>
        $"{(used is { } value ? $"{Math.Round(value, MidpointRounding.AwayFromZero)}%" : "?")} of {cutoffPercent}%";

    /// <summary>The lock button: lock the login unless it's locked now.</summary>
    public static (string Label, bool Locked) LockAction(UnattendedLogin login) =>
        login.State == UnattendedState.Locked ? ("Unlock", false) : ("Lock", true);

    /// <summary>The allowance button: allow the login past its weekly target unless it's allowed now.</summary>
    public static (string Label, bool Allow) AllowAction(UnattendedLogin login) =>
        login.AllowedPastWeek ? ("Disallow", false) : ("Allow past target", true);

    /// <summary>The allowance line: past its weekly target until the reset, or held at its cutoff.</summary>
    public static string AllowanceText(UnattendedLogin login) =>
        login.AllowedPastWeek ? "Allowed past its weekly target until the reset" : "Stops at its weekly cutoff";

    /// <summary>A CLI's /allocate as its row reads it: off, on for its own repo, or on for the repos it names.</summary>
    public static string AllocateText(bool allocate, IReadOnlyList<string> repos) =>
        !allocate ? "/allocate off" : repos.Count > 0 ? $"/allocate on: {string.Join(", ", repos)}" : "/allocate on";

    public void Dispose()
    {
        _unattended.Dispose();
        CloseCutoffs();
    }

    private void OnCutoffsClosed(object sender, RoutedEventArgs e) => CloseCutoffs();

    /// <summary>Drops the User Settings form the modal holds, with its slices.</summary>
    private void CloseCutoffs()
    {
        (Cutoffs.Content as IDisposable)?.Dispose();
        Cutoffs.Content = null;
    }

    private void Show()
    {
        if (_unattended.Value is not { } unattended) return;
        Waiting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;

        Master.Content = unattended.AllocateOn ? "Pause all" : "Resume all";
        AutomationProperties.SetName(Master, $"{Master.Content}: the master /allocate switch");
        Badge(MasterState, unattended.AllocateOn ? "on" : "paused", unattended.AllocateOn);

        Badge(PacingState, unattended.Pacing ? "on" : "off", unattended.Pacing);
        PacingSwitch.IsChecked = _pacingSet is { } set && set.Was == unattended.Pacing ? set.On : unattended.Pacing;

        Logins.Children.Clear();
        foreach (var login in unattended.Logins) Logins.Children.Add(LoginSection(login));
        Unplaced.Children.Clear();
        foreach (var cli in unattended.Unplaced)
            Unplaced.Children.Add(CliRow(new Cli(cli.SessionId, cli.Pid, cli.Repo, cli.Allocate, cli.AllocateRepos, cli.Idle, cli.Node)));
    }

    private static void Badge(MaBadge badge, string text, bool good)
    {
        badge.Content = text;
        badge.SetResourceReference(ForegroundProperty, good ? "MaGood" : "MaWarn");
    }

    private void OnMaster(object sender, RoutedEventArgs e)
    {
        if (_unattended.Value is not { } unattended) return;
        Send(Master, "/allocate not changed", unattended.AllocateOn
            ? () => _client.CallAsync<object>(OrchestratorMethodNames.CmdUnattendedPauseAll, new CmdUnattendedPauseAllParams())
            : () => _client.CallAsync<object>(OrchestratorMethodNames.CmdUnattendedResumeAll, new CmdUnattendedResumeAllParams()));
    }

    private void OnPacing(object sender, RoutedEventArgs e)
    {
        if (_unattended.Value is not { } unattended) return;
        var on = PacingSwitch.IsChecked == true;
        _pacingSet = (on, unattended.Pacing);
        Send(PacingSwitch, "Pacing not changed", async () =>
        {
            var saved = await _client.CallAsync<bool?>(OrchestratorMethodNames.CmdSettingsSet, new CmdSettingsSetParams("Pacing", on ? "true" : "false")).ConfigureAwait(false);
            if (saved != true) await Dispatcher.InvokeAsync(() => { _pacingSet = null; Show(); });
        });
    }

    private FrameworkElement LoginSection(UnattendedLogin login)
    {
        var facts = new StackPanel();
        facts.Children.Add(new TextBlock { Text = login.Name, FontWeight = FontWeights.SemiBold });
        facts.Children.Add(Muted(login.Line));
        facts.Children.Add(Muted($"5-hour {UsageText(login.FiveHourUsed, login.FiveHourCutoffPercent)} · weekly {UsageText(login.WeeklyUsed, login.WeeklyCutoffPercent)} · {AllowanceText(login)}"));

        var cutoffs = Button("Cutoffs…", $"Cutoffs for {login.Email}");
        cutoffs.Click += (_, _) =>
        {
            CloseCutoffs();
            Cutoffs.Content = new UserSettingsModal(login.Email, () => Cutoffs.RequestClose());
            Cutoffs.IsOpen = true;
        };
        var (allowLabel, allow) = AllowAction(login);
        var allowance = Button(allowLabel, $"{(allow ? "Allow" : "Disallow")} {login.Email} past its weekly target");
        allowance.Click += (_, _) => Send(allowance, "Not allowed", async () =>
        {
            if (!allow)
            {
                await _client.CallAsync<object>(OrchestratorMethodNames.CmdOrgsDisallow, new CmdOrgsDisallowParams(login.Email)).ConfigureAwait(false);
                return;
            }
            var allowed = await _client.CallAsync<bool?>(OrchestratorMethodNames.CmdOrgsAllow, new CmdOrgsAllowParams(login.Email)).ConfigureAwait(false);
            if (allowed == false) throw new InvalidOperationException($"{login.Name}'s weekly reset isn't known here, so there is no time to allow it until.");
        });
        var (lockLabel, locked) = LockAction(login);
        var lockButton = Button(lockLabel, $"{lockLabel} {login.Email}");
        lockButton.Click += (_, _) => Send(lockButton, $"Couldn't {lockLabel.ToLowerInvariant()} {login.Name}", () =>
            _client.CallAsync<object>(OrchestratorMethodNames.CmdUsersLock, new CmdUsersLockParams(login.Email, locked)));

        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        section.Children.Add(Row(facts, cutoffs, allowance, lockButton));
        foreach (var cli in login.Clis)
            section.Children.Add(CliRow(new Cli(cli.SessionId, cli.Pid, cli.Repo, cli.Allocate, cli.AllocateRepos, cli.Idle, cli.Node)));
        AutomationProperties.SetName(section, login.Name);
        AutomationProperties.SetAutomationId(section, "PacingLogin");
        return section;
    }

    private FrameworkElement CliRow(Cli cli)
    {
        var facts = new StackPanel();
        facts.Children.Add(new TextBlock { Text = cli.Repo });
        facts.Children.Add(Muted($"PID {cli.Pid}{(cli.Node is { Length: > 0 } node ? $" on {node}" : "")} · {AllocateText(cli.Allocate, cli.AllocateRepos)}{(cli.Idle ? " · idle" : "")}"));
        var button = Button(cli.Allocate ? "/allocate off" : "/allocate on", $"Turn /allocate on or off for {cli.Repo}");
        button.Click += (_, _) => Send(button, "/allocate not changed", async () =>
        {
            var changed = await _client.CallAsync<long?>(OrchestratorMethodNames.CmdAllocateSet, new CmdAllocateSetParams(!cli.Allocate, [cli.SessionId])).ConfigureAwait(false);
            if (changed == 0)
                throw new InvalidOperationException(cli.Node is not { Length: > 0 }
                    ? $"{cli.Repo}'s CLI wasn't changed: its repo isn't known, or it has closed."
                    : $"{cli.Repo}'s CLI wasn't changed: {cli.Node} didn't answer, its repo isn't known, or it has closed.");
        });
        var row = Row(facts, button);
        row.Margin = new Thickness(16, 4, 0, 0);
        AutomationProperties.SetAutomationId(row, "PacingCli");
        return row;
    }

    private static DockPanel Row(FrameworkElement facts, params FrameworkElement[] buttons)
    {
        var row = new DockPanel();
        foreach (var button in buttons.Reverse())
        {
            DockPanel.SetDock(button, Dock.Right);
            button.Margin = new Thickness(8, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(button);
        }
        row.Children.Add(facts);
        return row;
    }

    private static MaButton Button(string label, string name)
    {
        var button = new MaButton { Content = label, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        return block;
    }

    /// <summary>
    /// Runs <paramref name="call"/> on a pool thread with <paramref name="control"/> disabled until it ends; when it fails, a
    /// warning titled <paramref name="failed"/> says why.
    /// </summary>
    private void Send(UIElement control, string failed, Func<Task> call)
    {
        control.IsEnabled = false;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                control.IsEnabled = true;
                if (error is not null) MaMessageBox.Show(Window.GetWindow(this) ?? Application.Current.MainWindow, error, failed, MessageBoxButton.OK, MessageBoxImage.Warning);
            });
        });
    }

    /// <summary>A CLI row's facts, from a login's CLIs or the unplaced ones (the contract gives them two record types).</summary>
    private sealed record Cli(string SessionId, long Pid, string Repo, bool Allocate, IReadOnlyList<string> AllocateRepos, bool Idle, string? Node);
}

/// <summary>Registers the Pacing and allocation panel under its name in <see cref="Client.Routing.OrchestratorPanels"/>.</summary>
public sealed class PacingModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("pacing", () => new PacingPanel());
}
