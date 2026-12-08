using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EasyWindowsTerminalControl;
using EasyWindowsTerminalControl.Internals;
using Microsoft.Terminal.Wpf;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// One CLI in a person's Terminals panel (M.ORCH-T810).
/// <para>The CLI lives in its own TermHost process (M.ORCH-T926): the tab is a <see cref="ScreenTerminal"/> attached to the host's
/// pipe (M.ORCH-T3466), a headless screen drawn by a pure-WPF text view, so no tab hosts a native terminal window, and a
/// dashboard crash, restart or redeploy never kills the CLI: the next dashboard reattaches the tab. When no host is installed
/// or one fails to start, the tab falls back to an in-process EasyTerminalControl over ConPTY, as before T926.</para>
/// Its tab carries the login's initials badge and color, as its Windows Terminal tab would (M.ORCH-T616).
/// </summary>
public sealed class TerminalPaneViewModel : ObservableObject, Ui.Dashboard.Sessions.IOpenCli
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, TerminalPaneViewModel> ByControl = new();
    private bool isSelected, ended, hostEnded, killRequested, reconnecting, inputNotSent;
    private System.Windows.Threading.DispatcherTimer? typingTimer, notSentTimer;
    private string? pipeName;
    private TermModes localModes;

    /// <summary>A tab that runs <paramref name="request"/> in the dashboard's own process (the fallback, and what tests build);
    /// with <paramref name="hosted"/> its terminal waits for <see cref="Attach"/> to a TermHost instead.</summary>
    public TerminalPaneViewModel(PaneRequest request, string? pipeName = null, bool hosted = false)
    {
        Request = request;
        this.pipeName = pipeName;
        Control = new TerminalView { Visibility = Visibility.Hidden };
        ByControl.AddOrUpdate(Control, this);
        System.Windows.Automation.AutomationProperties.SetName(Control, Title);
        tabBrush = BrushFor(request);
        Login = request.Login;
        if (hosted) UseRelay();
        else UseLocal();
    }

    /// <summary>A tab reattached to a live hosted session (dashboard start, or one started elsewhere).</summary>
    internal TerminalPaneViewModel(PaneRequest request, TermSessionRecord session) : this(request, hosted: true)
    {
        Attach(session);
        if (session.Exited) { ExitCode = session.ExitCode; Ended = true; }
    }

    /// <summary>Another mesh machine's CLI as a tab here (M.ORCH-T2656): its relay streams through that machine's gateway
    /// (<paramref name="connect"/>), typeable only when the grant allows it and while this viewer holds the keyboard, and attaches
    /// again while <paramref name="alive"/> (the gateway still lists it). <paramref name="link"/>, the gateway client, goes with
    /// the tab. Closing the tab only lets go of the stream; the CLI runs on there. <paramref name="node"/>, the machine's display
    /// name, is what a reconnecting tab says it is reconnecting to (M.ORCH-T2873).</summary>
    internal TerminalPaneViewModel(PaneRequest request, WallSession remote, Func<CancellationToken, Task<System.IO.Stream>> connect,
        Func<bool> alive, IDisposable? link, string? node = null, int pendingInputMaxBytes = 0) : this(request, hosted: true)
    {
        Remote = remote;
        RemoteNode = string.IsNullOrWhiteSpace(node) ? null : node.Trim();
        remoteLink = link;
        Relay!.OutputTap = null;
        // Keys typed while the stream is down are held for the next attach (M.ORCH-T2872); this machine's own tabs keep 0.
        Relay.AttachLink(remote.Key, connect, remote.Protocol, () => !killRequested && alive(), interactive: remote.CanInteract,
            viewer: $"tab-{Environment.ProcessId}", pendingInputMaxBytes: pendingInputMaxBytes, node: RemoteNode);
    }

    /// <summary>The display name of the mesh machine a remote tab streams from (M.ORCH-T2873); null for this machine's own tabs.</summary>
    public string? RemoteNode { get; }

    private readonly IDisposable? remoteLink;

    /// <summary>The other mesh machine's CLI this tab streams (M.ORCH-T2656); null for this machine's own.</summary>
    public WallSession? Remote { get; }

    /// <summary>Whether it streams another mesh machine's CLI: no TermHost here, never restored, parked or undocked.</summary>
    public bool IsRemote => Remote is not null;

    private IReadOnlyList<PresenceMark> viewers = [];

    /// <summary>The other mesh nodes that have this CLI on screen (M.ORCH-T2961), one mark each in the node's colour.</summary>
    public IReadOnlyList<PresenceMark> Viewers
    {
        get => viewers;
        internal set
        {
            if (viewers.SequenceEqual(value)) return;
            viewers = value;
            Raise();
            Raise(nameof(HasViewers));
        }
    }

    public bool HasViewers => viewers.Count > 0;

    private PromptQueueViewModel? queue;

    /// <summary>Its CLI's prompt queue (M.ORCH-T3166), shared by every pane on the same <see cref="QueueSessionId"/>; null while the
    /// session isn't known or the dashboard has no shared UI replica. Set by <see cref="TerminalsViewModel"/>.</summary>
    public PromptQueueViewModel? Queue
    {
        get => queue;
        internal set
        {
            if (ReferenceEquals(queue, value)) return;
            if (queue is not null) queue.PropertyChanged -= OnQueueChanged;
            queue = value;
            if (queue is not null) queue.PropertyChanged += OnQueueChanged;
            Raise();
            Raise(nameof(QueueCountText));
            Raise(nameof(HasQueue));
        }
    }

    private void OnQueueChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PromptQueueViewModel.CountText)) return;
        Raise(nameof(QueueCountText));
        Raise(nameof(HasQueue));
    }

    /// <summary>"N queued" beside the tab's badge while its CLI has prompts waiting; empty otherwise.</summary>
    public string QueueCountText => queue?.CountText ?? "";

    public bool HasQueue => queue?.HasItems == true;

    /// <summary>Windows Terminal's default Campbell scheme (shared with the standalone TermViewer, M.ORCH-T960).</summary>
    internal static TerminalTheme Campbell => TerminalThemes.Campbell;

    /// <summary>"#RRGGBB" as a Win32 COLORREF.</summary>
    internal static uint Ref(int rgb) => TerminalThemes.Ref(rgb);

    private static Brush? TryBrush(string hex)
    {
        try { return new BrushConverter().ConvertFromInvariantString(hex) as Brush; }
        catch (Exception ex) when (ex is FormatException or NotSupportedException) { return null; }
    }

    /// <summary>The tab whose <see cref="Control"/> is <paramref name="element"/>, or holds it; null for none.</summary>
    internal static TerminalPaneViewModel? Of(DependencyObject? element)
    {
        // A ContentElement (a ticket Hyperlink) makes VisualTreeHelper.GetParent throw, so walk it logically (bughunt 2026-10-27).
        for (var at = element; at is not null;
             at = at is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(at) ?? LogicalTreeHelper.GetParent(at)
                 : LogicalTreeHelper.GetParent(at))
            if (at is FrameworkElement fe && ByControl.TryGetValue(fe, out var pane)) return pane;
        return null;
    }

    /// <summary>What opened it; replaced (never its identity) only by <see cref="Rename"/>.</summary>
    public PaneRequest Request { get; private set; }

    /// <summary>The person whose page it's on: its CLI's login's email, null for the global login. The login it was opened on
    /// until the dashboard sees its CLI on another (moved with "Move to").</summary>
    public string? Login { get; internal set; }

    /// <summary>The tab's element in the panel's host grid, kept for the tab's whole life; it holds <see cref="Relay"/> or
    /// <see cref="Local"/>.</summary>
    public FrameworkElement Control { get; }

    /// <summary>The headless terminal attached to the CLI's TermHost (M.ORCH-T3466); null for an in-process tab, and for one
    /// tapped (<see cref="Tap"/>).</summary>
    internal ScreenTerminal? Relay { get; private set; }

    /// <summary>The tab's terminal as the keyboard, copy, paste and compose paths use it (M.ORCH-T3462); null for an in-process
    /// tab and a tapped one.</summary>
    internal Term.Wpf.IPaneTerminal? Terminal => Relay;

    /// <summary>The headless tap on the CLI's TermHost (M.ORCH-T3330) of a tab whose CLI shows in its own window: no renderer, only
    /// its exit, reconnects and output for the usage scanner; null otherwise.</summary>
    internal RelayTap? Tap { get; private set; }

    /// <summary>Whether this machine's hosted CLIs show in their own TermViewer windows, their panes keeping only a
    /// <see cref="Tap"/> (M.ORCH-T3330): the CliWindows setting outside the phone layout, set by
    /// <see cref="TerminalsViewModel.CliWindowsSetting"/> and <see cref="TerminalsViewModel.PhoneLayout"/> (M.ORCH-T3332).</summary>
    internal static bool CliWindows { get; set; }

    /// <summary>The in-process fallback terminal; null for a hosted tab.</summary>
    internal EasyTerminalControl? Local { get; private set; }

    /// <summary>Whether its CLI runs in a TermHost (it outlives the dashboard).</summary>
    public bool IsHosted => Relay is not null || Tap is not null;

    /// <summary>The hosted session's id, set before its host starts; null for an in-process tab.</summary>
    public string? TermId { get; internal set; }

    /// <summary>When this tab is next considered for a name of its work (M.ORCH-T1817); null until it is first seen.</summary>
    internal DateTime? AutoNameDueUtc { get; set; }

    /// <summary>The hosted session once its host registered (or the one reattached to).</summary>
    public TermSessionRecord? Session { get; private set; }

    /// <summary>The name the person gave it (M.ORCH-T1432), else its own title.</summary>
    public string Title => Request.CustomName is { Length: > 0 } custom ? custom : Request.Title;

    /// <summary>The tab's name: the one the person gave it (M.ORCH-T1432), else the one built from its repo and provider.</summary>
    public string Name => Request.CustomName is { Length: > 0 } custom ? custom : DefaultName;

    /// <summary>The name it has when not renamed.</summary>
    public string DefaultName => Request.IsMenu ? SessionControl.ShortName(Request.Name) : $"{SessionControl.ShortName(Request.Name)}{SessionControl.ProviderTag(Request.Provider)}";

    /// <summary>The tab's tooltip: its custom name (when renamed) over its title, then its folder and the login it runs
    /// on.</summary>
    public string Tooltip => (Request.CustomName is { Length: > 0 } custom ? $"{custom}\n{Request.Title}" : Request.Title)
        + $"\n{Request.Directory}\n{Request.Alias ?? Login ?? "global login"}";

    /// <summary>The CLI tab's callout (M.ORCH-T1553, mc:MaCallout.ToolTip as M.ORCH-T1552 has every tooltip): <see cref="Tooltip"/>
    /// plus this CLI's live figures from the agent row its status read already matched (<see cref="ApplyAgentStatus"/>): its state
    /// and subagents, tokens spent this session, uptime, and its Launcher/claude.exe PIDs. Nothing is read to build it; the
    /// text is built only when WPF reads it, which <see cref="ApplyAgentStatus"/> asks for only once a shown figure changes.</summary>
    public string TabHoverTip => TabHoverTipOf(Tooltip, statusRow, HostPid, DateTime.UtcNow, WorkingSetMb);

    // The working sets a refresh sampled off the UI thread (M.ORCH-T2198), and the whole MB of each the callout last showed.
    private IReadOnlyDictionary<int, double>? workingSets;
    private (long? Host, long? Cli) shownMb;

    /// <summary>Takes the working sets a refresh sampled (<see cref="TerminalsViewModel.ReadWorkingSets"/>), raising
    /// <see cref="TabHoverTip"/> only when its Launcher's or claude.exe's MB, as shown, moved.</summary>
    internal void ApplyWorkingSets(IReadOnlyDictionary<int, double> sets)
    {
        workingSets = sets;
        var mb = (Whole(HostPid), Whole(statusRow?.CliPid));
        if (mb == shownMb) return;
        shownMb = mb;
        Raise(nameof(TabHoverTip));

        long? Whole(int? pid) => pid is { } p && WorkingSetMb(p) is { } v ? (long)Math.Round(v) : null;
    }

    private AgentBoardRow? statusRow;

    /// <summary>The agent row its last status read matched (<see cref="ApplyAgentStatus"/>), null while unknown: what the Team
    /// Wall's activity strip shows for this CLI (M.ORCH-T965), with nothing read again for it.</summary>
    internal AgentBoardRow? StatusRow => statusRow;

    private (bool Known, AgentState State, bool Asking, int Subagents, int Jobs, long TokenStep, long Tokens, long UpStep, long Up, int? Cli, int? Host) tipKey;

    /// <summary><see cref="TabHoverTip"/>'s text for <paramref name="row"/> (null while its agent isn't known: the plain lines,
    /// and the Launcher PID once found).</summary>
    internal static string TabHoverTipOf(string tooltip, AgentBoardRow? row, int? hostPid, DateTime nowUtc, Func<int, double?>? ramMb = null)
    {
        var text = new System.Text.StringBuilder(tooltip);
        if (row is not null)
        {
            var state = row.Asking ? "Blocked waiting on you" : row.State switch
            {
                AgentState.Working => "Working",
                AgentState.HeldByPace => "Held by pace",
                _ => row.BackgroundJobs > 0 ? row.BackgroundJobs == 1 ? "1 background job running" : $"{row.BackgroundJobs} background jobs running" : "Waiting for you",
            };
            text.Append("\n\n").Append(state);
            if (row.Subagents.Count > 0) text.Append(" · ").Append(row.Subagents.Count).Append(row.Subagents.Count == 1 ? " subagent" : " subagents");
            if (row.Goal is { } goal) text.Append("\nGoal (/goal): ").Append(Clip(goal, 200));
            text.Append("\nTokens this session: ").Append(Formatting.Tokens(row.Tokens.Total))
                .Append(" (").Append(Formatting.Tokens(row.Tokens.Fresh)).Append(" uncached)");
            var up = nowUtc - row.StartedUtc;
            text.Append("\nUp ").Append(up.TotalMinutes < 1 ? "under a minute" : Formatting.Span(up))
                .Append(" (since ").Append(Formatting.ResetTime(row.StartedUtc, nowUtc)).Append(')');
        }
        if (hostPid is not null || row?.CliPid is not null)
        {
            text.Append('\n');
            if (hostPid is { } host) text.Append("Launcher PID ").Append(host).Append(RamText(ramMb, host));
            if (hostPid is not null && row?.CliPid is not null) text.Append(" · ");
            if (row?.CliPid is { } cli) text.Append("claude.exe PID ").Append(cli).Append(RamText(ramMb, cli));
        }
        return text.ToString();
    }

    /// <summary>A process's working set in MB as the last refresh sampled it (M.ORCH-T1876, M.ORCH-T2198); null when it wasn't read.</summary>
    private double? WorkingSetMb(int pid) => workingSets?.TryGetValue(pid, out var mb) == true ? mb : null;

    /// <summary>" (812 MB, 2.5% of RAM)" for <paramref name="pid"/>, empty when unreadable (M.ORCH-T1876).</summary>
    private static string RamText(Func<int, double?>? ramMb, int pid)
    {
        if (ramMb?.Invoke(pid) is not { } mb) return "";
        var total = MindAttic.Orchestrator.Activity.MachineHealth.TotalPhysGb();
        var pct = total is > 0 ? $", {mb / (total.Value * 1024) * 100:0.#}% of RAM" : "";
        return $" ({mb:N0} MB{pct})";
    }

    /// <summary>The coarse step a shown figure moves in: <see cref="Formatting.Tokens"/>' last digit, or
    /// <see cref="Formatting.Span"/>'s unit (minutes as a count of minutes), so a raise happens only when the text would change.</summary>
    private static long TokenStepOf(long n) => n >= 999_950_000 ? 10_000_000 : n >= 999_950 ? 100_000 : n >= 1_000 ? 100 : 1;

    private static long UpStepOf(TimeSpan d) => d.TotalHours < 1 ? 1 : d.TotalDays < 1 ? 60 : 1_440;

    /// <summary>Raises <see cref="TabHoverTip"/> only when one of its figures, at the precision shown, moved (no string per read).</summary>
    private void UpdateHoverTip(AgentBoardRow? row, DateTime takenUtc)
    {
        statusRow = row;
        var tokens = row?.Tokens.Total ?? 0;
        var tokenStep = TokenStepOf(tokens);
        var up = row is null ? TimeSpan.Zero : takenUtc - row.StartedUtc;
        var upStep = UpStepOf(up);
        var key = (row is not null, row?.State ?? AgentState.Waiting, row?.Asking == true, row?.Subagents.Count ?? 0, row?.BackgroundJobs ?? 0,
            tokenStep, tokens / tokenStep, upStep, (long)up.TotalMinutes / upStep, row?.CliPid, HostPid);
        if (key == tipKey) return;
        tipKey = key;
        Raise(nameof(TabHoverTip));
    }

    /// <summary>Renames the tab in place (M.ORCH-T1432): <paramref name="text"/>, trimmed, becomes its name; empty or blank keeps
    /// the name it had (false), and its own default name clears the custom one. Its id and session are untouched. Raised for the
    /// tab, its tooltip and automation name; the caller persists it (<see cref="TerminalsViewModel.Rename"/>).</summary>
    /// <para><paramref name="auto"/> (M.ORCH-T1817): the dashboard's own name for what the CLI is doing, marked as such
    /// (<see cref="PaneRequest.AutoNamed"/>) so a later pass may change it again; a rename by hand clears the mark, even
    /// when the person types the very name the dashboard had given.</para>
    internal bool Rename(string? text, bool auto = false)
    {
        var name = text?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        var custom = name == DefaultName ? null : name;
        var marked = auto && custom is not null;
        if (custom == Request.CustomName && marked == Request.AutoNamed) return false;
        Request = Request with { CustomName = custom, AutoNamed = marked };
        System.Windows.Automation.AutomationProperties.SetName(Control, Title);
        Raise(nameof(Request)); Raise(nameof(Name)); Raise(nameof(Title)); Raise(nameof(Tooltip)); Raise(nameof(TabHoverTip));
        return true;
    }

    /// <summary>Takes its login's name and Prefix as <paramref name="look"/> has them now (M.ORCH-T1440,
    /// <see cref="PaneRequest.WithLook"/>): its title's badge and its tooltip follow a rename made in User Settings while it's
    /// open, with no reopen and no restart of its CLI. A name the person gave the tab (M.ORCH-T1432) still wins; its id and
    /// session are untouched. False when nothing changed; the caller persists it (<see cref="TerminalsViewModel.RefreshLooks"/>).</summary>
    internal bool ApplyLook(LoginLook? look)
    {
        if (look is null || Request.WithLook(look) is var now && ReferenceEquals(now, Request)) return false;
        Request = now;
        System.Windows.Automation.AutomationProperties.SetName(Control, Title);
        Raise(nameof(Request)); Raise(nameof(Name)); Raise(nameof(Title)); Raise(nameof(Tooltip)); Raise(nameof(TabHoverTip));
        TabBrush = BrushFor(Request);
        return true;
    }

    /// <summary>Change Color on this tab (M.ORCH-T1594): <paramref name="color"/> ("#RRGGBB") is its own colour from now on, or
    /// null to follow its login's again. Its tab's accent and its Task List rows take it; its id and session are untouched.
    /// False when nothing changed (the same colour, or not a colour); the caller persists it
    /// (<see cref="TerminalsViewModel.Recolor"/>).</summary>
    internal bool Recolor(string? color)
    {
        var custom = color is null ? null : LoginLook.CleanColor(color);
        if (color is not null && custom is null) return false;
        if (string.Equals(custom, Request.CustomColor, StringComparison.OrdinalIgnoreCase)) return false;
        Request = Request with { CustomColor = custom };
        Raise(nameof(Request));
        TabBrush = BrushFor(Request);
        return true;
    }

    private static Brush BrushFor(PaneRequest request) =>
        request.EffectiveColor is { } hex && TryBrush(hex) is { } brush ? brush : Brushes.Gray;

    /// <summary>Gives this tab a fresh position stamp (M.ORCH-T1526, a tab-strip drag): its id and session are
    /// untouched, same as <see cref="Rename"/>/<see cref="ApplyLook"/>; the caller persists it
    /// (<see cref="TerminalsViewModel.Restamp"/>).</summary>
    internal void SetOrder(long order)
    {
        Request = Request with { Order = order };
        Raise(nameof(Request));
    }

    /// <summary>The tab's accent: its own Change Color pick, else its login's colour (M.ORCH-T1594, <see cref="PaneRequest.EffectiveColor"/>).</summary>
    public Brush TabBrush { get => tabBrush; private set => Set(ref tabBrush, value); }
    private Brush tabBrush;

    /// <summary>The person picked a colour for this tab itself (Change Color), rather than following its login's.</summary>
    public bool HasCustomColor => Request.CustomColor is { Length: > 0 };

    /// <summary>Black on a light <paramref name="background"/>, white on a dark one (by relative luminance).</summary>
    internal static Brush ReadableOn(Brush background)
    {
        if (background is not SolidColorBrush { Color: var c }) return Brushes.White;
        static double Lin(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        var lum = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        return lum > 0.179 ? Brushes.Black : Brushes.White;
    }

    /// <summary>The Launcher host process running in it, once found (for "Go to tab").</summary>
    public int? HostPid { get; internal set; }

    /// <summary>The Claude session its CLI is in now, once seen (M.ORCH-T862): what the session-restore file resumes it on.
    /// A restored tab starts with the session it resumes.</summary>
    public string? SessionId { get; internal set; }

    /// <summary>The code of the /quicksave handoff the dashboard last saw this CLI write (M.ORCH-T1869): kept in the save
    /// state and the session-restore file, so a Quick Load types <c>/quickload</c> on it.</summary>
    public string? HandoffCode { get; internal set; }

    string Ui.Dashboard.Sessions.IOpenCli.Directory => Request.Directory;

    int? Ui.Dashboard.Sessions.IOpenCli.CliPid => StatusRow?.CliPid;

    bool Ui.Dashboard.Sessions.IOpenCli.Ready => StatusRow is not null;

    string? Ui.Dashboard.Sessions.IOpenCli.HandoffCode
    {
        get => HandoffCode;
        set
        {
            HandoffCode = value;
            SessionRestore.Changed();
        }
    }

    /// <summary>Types on the dispatcher, where the pane's terminal lives, whichever thread Core's quick save runs on.</summary>
    Task<bool> Ui.Dashboard.Sessions.IOpenCli.TypeAsync(string text) =>
        Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()
            ? dispatcher.InvokeAsync(() => Type(text)).Task : Task.FromResult(Type(text));

    /// <summary>Types <paramref name="text"/> as one paste and presses Enter; false when it couldn't be typed.</summary>
    internal bool Type(string text)
    {
        if (!WriteInput(TerminalPaste.Payload(text, Bracketed))) return false;
        WriteInput("\r");
        return true;
    }

    /// <summary>This pane is the one shown: setting it shows or hides its terminal (hidden, not collapsed, so it keeps its
    /// size) and pauses its renderer while hidden.</summary>
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (!Set(ref isSelected, value)) return;
            // Hidden, not collapsed: a hidden terminal keeps its size, so its CLI's lines don't rewrap at every tab switch.
            Control.Visibility = value ? Visibility.Visible : Visibility.Hidden;
            // Out of sight, it draws nothing (M.ORCH-T1734): every hidden tab's output on the UI thread is what typing waited behind.
            if (Relay is { } relay)
            {
                // The HiddenRendererMinutes Vault setting (M.ORCH-T1737), kept for the terminal's surface: a headless view
                // has no renderer to release.
                relay.ReleaseHiddenAfter = DashboardTimings.HiddenRenderer;
                relay.Paused = !value;
            }
        }
    }

    private bool isLastOfPerson;

    /// <summary>The last of its login's panes, so the tree draws its branch as an elbow, not a tee. Set by
    /// <see cref="PersonTerminalsViewModel"/> on every change to that login's list, moves included (M.ORCH-T1857),
    /// and cleared on this one's own way out rather than left stale (M.ORCH-T1865).</summary>
    public bool IsLastOfPerson
    {
        get => isLastOfPerson;
        internal set => Set(ref isLastOfPerson, value);
    }

    /// <summary>Its CLI has exited; the tab stays up, showing its last lines, until closed (by hand, or pruned once stale,
    /// M.ORCH-T1177). Also ends any presumed-busy left over from an Enter typed just before it exited (M.ORCH-T1443):
    /// without this, a CLI closed before its first status read landed kept its login's badge green for up to
    /// <see cref="PresumeLife"/> after it was already gone.</summary>
    public bool Ended
    {
        get => ended;
        internal set
        {
            if (!Set(ref ended, value)) return;
            EndedAtUtc = value ? DateTime.UtcNow : null;
            if (value) SetPresumed(null);
            else { exitCode = null; EndedMessage = null; }
            Raise(nameof(StateText));
            RaiseBadges();
        }
    }

    /// <summary>Its CLI's exit code once it has ended, when the host said; null before then or when unknown (M.ORCH-T2617).</summary>
    public int? ExitCode { get => exitCode; internal set { if (Set(ref exitCode, value)) Raise(nameof(StateText)); } }
    private int? exitCode;

    /// <summary>When this tab last became <see cref="Ended"/> (M.ORCH-T1177): what <see cref="TerminalsViewModel.PruneEnded"/>
    /// measures a long-idle, ended tab's age against; null while it's live, cleared again on <see cref="Revive"/>.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>Its relay dropped while the host lives and is attaching again (M.ORCH-T966).</summary>
    public bool Reconnecting { get => reconnecting; internal set { if (Set(ref reconnecting, value)) Raise(nameof(StateText)); } }

    /// <summary>Who holds this CLI's keyboard when another machine does (M.ORCH-T2558), "Typing: RIG" or "Keyboard taken by
    /// LAPTOP"; empty while this viewer holds it.</summary>
    public string TypingText { get => typingText; private set { if (Set(ref typingText, value)) Raise(nameof(StateText)); } }
    private string typingText = "";

    /// <summary>Keys or a paste were just dropped because the relay is reconnecting (M.ORCH-T979); clears after a few seconds.</summary>
    public bool InputNotSent { get => inputNotSent; private set { if (Set(ref inputNotSent, value)) Raise(nameof(StateText)); } }

    /// <summary>The checkout step's latest progress line while the pane readies its repo before its CLI starts (M.ORCH-T3346);
    /// empty otherwise. Shown on the state line.</summary>
    public string StartupText { get => startupText; internal set { if (Set(ref startupText, value)) Raise(nameof(StateText)); } }
    private string startupText = "";

    /// <summary>Why the pane ended without its CLI ever starting (a clone that failed, M.ORCH-T3346); the state line says it in
    /// place of "ended". Null for an ordinary end.</summary>
    public string? EndedMessage { get; private set; }

    /// <summary>Ends the pane before its CLI started, for <paramref name="message"/> (shown on the state line). On the UI thread.</summary>
    internal void EndWithMessage(string message)
    {
        EndedMessage = message;
        StartupText = "";
        hostEnded = true;
        Reconnecting = false;
        Ended = true;
    }

    /// <summary>What the pane's state line says: parked, ended, input not sent, reconnecting or another viewer typing; empty
    /// when none applies.</summary>
    public string StateText => Parked ? "parked: show it to resume" : Ended ? (EndedMessage is { Length: > 0 } why ? why : "ended") : StartupText is { Length: > 0 } ? StartupText : InputNotSent ? "not sent, reconnecting" : Reconnecting ? ReconnectingText(RemoteNode) : TypingText;

    /// <summary>The state line while reconnecting (M.ORCH-T2873): "Reconnecting to RIG" for another machine's CLI, else "reconnecting".</summary>
    internal static string ReconnectingText(string? node) => string.IsNullOrWhiteSpace(node) ? "reconnecting" : $"Reconnecting to {node}";

    /// <summary>Set while this CLI itself is between logins (M.ORCH-T1884's own same-login reorder, past its 500ms
    /// threshold, <see cref="SetReorderPending"/>); the other half of <see cref="IsMoving"/>.</summary>
    private bool reorderPending;

    /// <summary>Whether this CLI is "moving" right now (M.ORCH-T1883/M.ORCH-T1884): either a cross-login transfer in
    /// flight (<see cref="PendingMoves.For"/> by <see cref="SessionId"/>, else <see cref="PendingMoves.ForHost"/> by
    /// <see cref="HostPid"/>, for the moment just after a drop when the session isn't known yet), or a same-login reorder
    /// that's run past its own threshold (<see cref="reorderPending"/>). Either way the tree row and the flat tab both
    /// show the same faded, dashed placeholder with a spinner where its ellipsis/close buttons normally sit, rather than
    /// a normal row, until this clears (landed, failed, timed out, or the reorder itself finished).</summary>
    public bool IsMoving => reorderPending || PendingMoves.For(SessionId) is not null || PendingMoves.ForHost(HostPid) is not null;

    /// <summary>What <see cref="IsMoving"/>'s own fade is (M.ORCH-T1883): a plain bound <c>Opacity</c> rather than a
    /// XAML style trigger, since <c>Opacity</c> isn't one of MaTabItem's own declared properties (MindAttic.Components.Wpf's
    /// LibraryOnlyXamlTests, M.ORCH-T667, only allows a style to set a library control's own properties) - the tree row's
    /// own copy of the same look sets it as a plain attribute on its Grid for the same reason.</summary>
    public double MovingOpacity => IsMoving ? 0.65 : 1.0;

    /// <summary>What <see cref="IsMoving"/>'s placeholder says, if it has anything to say beyond its own look: the
    /// cross-login move's own "Moving to X…" (<see cref="MoveLock.Text"/>) when there is one, else a plain "Moving…"
    /// for a same-login reorder past threshold, else empty.</summary>
    public string MovingText => PendingMoves.For(SessionId)?.Text ?? PendingMoves.ForHost(HostPid)?.Text ?? (reorderPending ? "Moving…" : "");

    /// <summary>Marks or clears this pane's own M.ORCH-T1884 reorder placeholder.</summary>
    internal void SetReorderPending(bool value)
    {
        if (reorderPending == value) return;
        reorderPending = value;
        RaiseMoving();
    }

    /// <summary>Re-raises <see cref="IsMoving"/>/<see cref="MovingText"/> (M.ORCH-T1883): called for every open pane
    /// whenever <see cref="PendingMoves.Changed"/> fires (<see cref="MainViewModel.OnMovesChanged"/>), the same pattern
    /// <see cref="HostRowViewModel.RaiseMoving"/>/<see cref="TicketRowViewModel.RaiseMoving"/> already use for their own
    /// locked controls - and directly by <see cref="SetReorderPending"/> for the same-login case, which has no lock to watch.</summary>
    public void RaiseMoving()
    {
        Raise(nameof(IsMoving)); Raise(nameof(MovingText)); Raise(nameof(MovingOpacity));
        Raise(nameof(ShowsCloseButton)); Raise(nameof(ShowsMoreButton)); Raise(nameof(ShowsTabMoreButton));
    }

    /// <summary>Whether this pane's own close "x" shows at all (the flat tab strip and the tree row): the Launcher's own
    /// pane gets an ordinary close like any other tab now (M.ORCH-T1902 dropped the redeploy-on-close special case); only
    /// hidden while this is itself the M.ORCH-T1883/M.ORCH-T1884 moving placeholder, whose spinner takes this same slot
    /// instead.</summary>
    public bool ShowsCloseButton => !IsMoving;

    /// <summary>Whether the tree row's own "more actions" ellipsis shows: hidden only while this is the moving placeholder,
    /// same reasoning as <see cref="ShowsCloseButton"/>.</summary>
    public bool ShowsMoreButton => !IsMoving;

    /// <summary>Whether the flat tab strip's own "more actions" ellipsis shows: unlike <see cref="ShowsMoreButton"/>,
    /// this one's always shown even on the Launcher's own tab (TerminalMoreButton, MainWindow.xaml, had no Request.IsMenu
    /// condition before M.ORCH-T1883 either) - only hidden for the same moving placeholder.</summary>
    public bool ShowsTabMoreButton => !IsMoving;

    private bool paneKnown, paneBusy, paneAsking;
    private string? paneGoal;
    /// <summary>Held by the pace gate (M.ORCH-T3515), and until when its login's paced window resets (UTC); a busy state.</summary>
    private bool panePaced;
    private DateTime? panePacedUntilUtc;
    private int paneSubagents;
    private string? paneAskingText;

    /// <summary>What its CLI asks while blocked on the person (M.ORCH-T3496): its own agent row's <see cref="AgentBoardRow.AskingText"/>,
    /// or for a mirrored peer CLI what that machine's gateway listed, masked there. Untrusted: plain text only. Null otherwise.</summary>
    public string? PaneAskingText => paneAsking ? paneAskingText : null;

    /// <summary>The number inside this CLI's busy spinner (M.ORCH-T1859): the CLI itself plus its running subagents, e.g. a CLI
    /// with three background subagents reads 4, the share it adds to its login's own count.</summary>
    public string PaneWorkCountText => MainViewModel.CountText(1 + paneSubagents);

    /// <summary>The count in words, for its accessible name.</summary>
    public string PaneWorkWord => MainViewModel.ThinkingWordOf(1, paneSubagents);

    /// <summary>Busy as the badges judge it: an Enter just typed, or its agent working and not blocked on the person.</summary>
    private bool PaneWorking => IsPresumedBusy || (paneKnown && paneBusy && !paneAsking);

    /// <summary>This one CLI's own status badge (M.ORCH-T1272), the CLI tab's own version of the login tab's aggregate one
    /// (M.ORCH-T1270): a spinner while its agent is working or has subagents/claims running, a plain "?" while it's genuinely
    /// blocked on the person, "zzz" once it's idle. None of the three while its agent isn't known yet (a Launcher menu pane,
    /// or before its session is learned, <see cref="TerminalsViewModel.Update"/>). Working under a /goal, the infinity sign
    /// (<see cref="ShowsPaneGoalBadge"/>) stands in for the spinner.</summary>
    public bool ShowsPaneBusyBadge => PaneWorking && paneGoal is null;

    /// <summary>Working under an active Claude Code <c>/goal</c> (M.ORCH-T1856, <see cref="AgentBoardRow.Goal"/>): an animated
    /// infinity sign in place of the busy spinner, so a long autonomous run that won't need the person for a while reads apart
    /// from an ordinary turn at a glance. Idle and asking still show "zzz" and "?".</summary>
    public bool ShowsPaneGoalBadge => PaneWorking && paneGoal is not null;

    /// <summary>The goal badge's callout: the /goal's condition, so what it's working toward shows on hover.</summary>
    public string PaneGoalTip => paneGoal is { } goal ? $"Working on a goal (/goal), a long autonomous run:\n{Clip(goal, 300)}" : "";

    internal static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>Shows the "?" badge: its agent is known, blocked on the person, and no Enter was just typed.</summary>
    public bool ShowsPaneAskingBadge => !IsPresumedBusy && paneKnown && paneAsking;

    /// <summary>A live CLI not known to the status read yet (M.ORCH-T1961): a General Prompt (or any CLI) opened and sitting at
    /// its prompt has no session, so no agent row, until its first prompt; it's idle, not unknown. Never a Launcher menu pane.</summary>
    // A mirrored peer CLI (M.ORCH-T2816) is never presumed idle: only its machine's listing says what it is.
    private bool PaneFresh => !paneKnown && !Request.IsMenu && !Ended && !IsRemote;

    /// <summary>The shows pane idle badge: idle at a prompt, or a live CLI nobody has prompted yet (<see cref="PaneFresh"/>).</summary>
    public bool ShowsPaneIdleBadge => !IsPresumedBusy && (paneKnown || PaneFresh) && !paneBusy && !paneAsking;

    /// <summary>The icon in words, so it's never only a picture.</summary>
    public string PaneActivityWord => ShowsPaneGoalBadge ? "Busy on a goal" : IsPresumedBusy ? "Busy" : !paneKnown ? (PaneFresh ? "Idle" : "") : paneAsking ? "Blocked waiting on you"
        : panePaced ? Term.TermActivity.HeldByPaceWord(panePacedUntilUtc) : paneBusy ? "Busy" : "Idle";

    // ── Presumed busy (M.ORCH-T1413) ────────────────────────────────────────
    // A turn's start is pushed (M.ORCH-T1997) but the timed status read (~18 s) is all there is while the stream is down, so an Enter typed here lights the badges at once, presuming its CLI started work, until a
    // status read confirms it (the CLI reads busy: the real signal takes over) or a read taken well after the Enter still says
    // idle (nothing started: an empty prompt, a menu move), or, with no read at all, PresumeLife passes.

    private DateTime? presumedSinceUtc;
    private System.Windows.Threading.DispatcherTimer? presumeTimer;

    /// <summary>How long after an Enter a status read must be taken before its "idle" ends the presumption: the context gate
    /// marks a submitted prompt busy within a hook's first moments, so a read this much later that still says idle is real. The
    /// PresumeBusyConfirmSeconds Vault setting, as of the last refresh.</summary>
    internal static TimeSpan PresumeConfirmAfter => DashboardTimings.PresumeConfirmAfter;

    /// <summary>The longest a presumption lasts with no status read at all: the PresumeBusyMaxSeconds Vault setting (the grace
    /// period), as of the last refresh.</summary>
    internal static TimeSpan PresumeLife => DashboardTimings.PresumeLife;

    /// <summary>An Enter was just typed into this CLI and no status read has spoken since.</summary>
    public bool IsPresumedBusy => presumedSinceUtc is not null;

    /// <summary>Raised when any pane starts or stops presuming busy, so its person's tab relights at once.</summary>
    internal static event Action? PresumptionChanged;

    private void OnInputSent(string data)
    {
        if (!Term.Wpf.RelayInput.IsSubmit(data)) return;
        Control.Dispatcher.BeginInvoke(() => Presume(DateTime.UtcNow));
    }

    /// <summary>Presumes its CLI busy from <paramref name="nowUtc"/>, the moment Enter was typed: not a Launcher menu pane (no CLI
    /// of its own to light), nor an ended one. On the UI thread.</summary>
    internal void Presume(DateTime nowUtc)
    {
        if (Request.IsMenu || Ended) return;
        presumeTimer ??= NewPresumeTimer();
        presumeTimer.Stop();
        presumeTimer.Interval = PresumeLife;
        presumeTimer.Start();
        SetPresumed(nowUtc);
    }

    private System.Windows.Threading.DispatcherTimer NewPresumeTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = PresumeLife };
        timer.Tick += (_, _) => { timer.Stop(); SetPresumed(null); };
        return timer;
    }

    private void SetPresumed(DateTime? sinceUtc)
    {
        if (presumedSinceUtc == sinceUtc) return;
        var changed = (presumedSinceUtc is null) != (sinceUtc is null);
        presumedSinceUtc = sinceUtc;
        if (sinceUtc is null) presumeTimer?.Stop();
        if (!changed) return;
        RaiseBadges();
        PresumptionChanged?.Invoke();
    }

    /// <summary>Whether a status read ends a presumption made at <paramref name="sinceUtc"/>: it reads the CLI busy (the real
    /// signal takes over), or it was taken <see cref="PresumeConfirmAfter"/> or more after the Enter and still reads it idle.</summary>
    internal static bool EndsPresumption(DateTime sinceUtc, bool busy, DateTime takenUtc) => busy || takenUtc - sinceUtc >= PresumeConfirmAfter;

    /// <summary>Re-raises this pane's badges, including its own share of the busy/subagent-sum count (M.ORCH-T1838): on every
    /// change to what they read (its status, a presumption, its end), with no tick (M.ORCH-T2207).</summary>
    internal void RaiseBadges()
    {
        Raise(nameof(ShowsPaneBusyBadge)); Raise(nameof(ShowsPaneGoalBadge)); Raise(nameof(PaneGoalTip));
        Raise(nameof(ShowsPaneAskingBadge)); Raise(nameof(ShowsPaneIdleBadge)); Raise(nameof(PaneActivityWord));
        Raise(nameof(PaneWorkCountText)); Raise(nameof(PaneWorkWord)); Raise(nameof(PaneAskingText));
        BadgesChanged?.Invoke();
    }

    /// <summary>The key its prompt queue is kept under: a mirrored pane's remote session id, else its own session id.</summary>
    public string? QueueSessionId => Remote is { } remote ? remote.Id : SessionId is { Length: > 0 } id ? id : null;

    /// <summary>Raised when any pane's badges change, so this machine's published badges (<see cref="Term.TermActivity"/>) follow.</summary>
    internal static event Action? BadgesChanged;

    /// <summary>This CLI's badge as its machine's gateway lists it to the mesh (M.ORCH-T2816): asking, held by pace (M.ORCH-T3515),
    /// busy (a goal's included) or idle, as the badges here read; null while none shows (not known yet, a Launcher menu, ended,
    /// another machine's CLI). With it, the agent state behind it (M.ORCH-T2831) from its last status read: agent, CLI pid, model,
    /// ticket, context fill.</summary>
    internal Term.TermActivityEntry? PublishedActivity =>
        IsRemote || Ended || Request.IsMenu ? null
        : ShowsPaneAskingBadge ? WithAgentState(new(Term.TermActivity.Asking, paneSubagents))
        : PaneWorking ? WithAgentState(new(panePaced && !IsPresumedBusy ? Term.TermActivity.Paced : Term.TermActivity.Busy, paneSubagents))
        : ShowsPaneIdleBadge ? WithAgentState(new(Term.TermActivity.Idle, paneSubagents))
        : null;

    private Term.TermActivityEntry WithAgentState(Term.TermActivityEntry entry) =>
        Mesh.TermActivityPublisher.Entry(entry.Activity, entry.Subagents, statusRow);

    /// <summary>Sets a mirrored peer CLI's badges from its machine's latest listing (M.ORCH-T2816): busy, held by pace (M.ORCH-T3515),
    /// idle or asking with its subagents as that machine's dashboard shows them; no badge at all while the listing doesn't say (an
    /// older gateway, no dashboard there). A presumption from an Enter typed here ends as a local one does.</summary>
    internal void ApplyRemoteActivity(WallSession listed, DateTime nowUtc)
    {
        if (!IsRemote || Ended) return;
        var known = listed.Activity is not null;
        var asking = listed.Activity == Term.TermActivity.Asking;
        var paced = listed.IsPaced;
        var pacedUntil = paced ? listed.PacedUntilUtc : null;
        var busy = asking || paced || listed.Activity == Term.TermActivity.Busy;
        var subagents = known ? listed.Subagents : 0;
        var askingText = asking ? listed.AskingText : null;
        if (presumedSinceUtc is { } since && known && EndsPresumption(since, busy, nowUtc)) SetPresumed(null);
        if (known == paneKnown && busy == paneBusy && asking == paneAsking && subagents == paneSubagents
            && paced == panePaced && pacedUntil == panePacedUntilUtc && askingText == paneAskingText) return;
        paneKnown = known; paneBusy = busy; paneAsking = asking; paneSubagents = subagents;
        panePaced = paced; panePacedUntilUtc = pacedUntil; paneAskingText = askingText;
        RaiseBadges();
    }

    /// <summary>Sets this pane's own status from its matched <see cref="AgentBoardRow"/> (by <see cref="SessionId"/>,
    /// <see cref="TerminalsViewModel.Update"/>) in the status read taken at <paramref name="takenUtc"/>; null while it isn't known yet.</summary>
    internal void ApplyAgentStatus(AgentBoardRow? row, DateTime takenUtc)
    {
        // A pushed change newer than this read (M.ORCH-T1997) still holds: a snapshot built before it doesn't undo it.
        if (pushed is { } p)
        {
            if (takenUtc < p.AtUtc && row is not null && row.SessionId == p.Session) row = Overlay(row, p);
            else if (takenUtc >= p.AtUtc) pushed = null;
        }
        var known = row is not null;
        // Busy as orchestrator busy judges it: its turn, a subagent, a background job (M.ORCH-T1528) or a claim.
        var busy = row?.IsBusy == true;
        var asking = row?.Asking == true;
        // A new session (a restart, a /clear) has its own transcript with no goal, so the goal ends with the session too.
        var goal = row?.Goal;
        if (presumedSinceUtc is { } since && known && EndsPresumption(since, busy, takenUtc)) SetPresumed(null);
        UpdateHoverTip(row, takenUtc);
        if (goal != paneGoal) Raise(nameof(TabHoverTip));
        var subagents = row?.Subagents.Count ?? 0;
        var paced = row?.State == AgentState.HeldByPace;
        var pacedUntil = paced ? row!.PacedUntilUtc : null;
        var askingText = asking ? row!.AskingText : null;
        if (known == paneKnown && busy == paneBusy && asking == paneAsking && goal == paneGoal && subagents == paneSubagents
            && paced == panePaced && pacedUntil == panePacedUntilUtc && askingText == paneAskingText) return;
        paneKnown = known; paneBusy = busy; paneAsking = asking; paneGoal = goal; paneSubagents = subagents;
        panePaced = paced; panePacedUntilUtc = pacedUntil; paneAskingText = askingText;
        RaiseBadges();
    }

    /// <summary>A pushed status change (M.ORCH-T1997, <see cref="ApplyPushedState"/>): what its session's <c>.state.json</c> said
    /// at <see cref="AtUtc"/>, and its running subagents when the notice counted them; with what it asks when the file said
    /// (M.ORCH-T3527).</summary>
    internal sealed record PushedState(string Session, DateTime AtUtc, bool Busy, bool Asking, int? Subagents, string? Agent, string? AskingText = null);

    private PushedState? pushed;

    /// <summary>
    /// Applies a CLI status change pushed on the status stream (M.ORCH-T1997, the context gate's <c>agent-state</c>), on the UI
    /// thread: its badge changes at once instead of at the next status read. Laid over the agent row its last read matched (a
    /// first prompt with none yet gets a bare row), and kept over any read taken before it until one taken after it lands.
    /// Ignored when <paramref name="state"/> isn't this pane's session.
    /// </summary>
    internal void ApplyPushedState(PushedState state)
    {
        if (Ended || !string.Equals(state.Session, SessionId, StringComparison.Ordinal)) return;
        // An older push than the one held (two hooks racing) changes nothing.
        if (pushed is { } held && held.Session == state.Session && held.AtUtc > state.AtUtc) return;
        pushed = state;
        var row = statusRow is { } last && last.SessionId == state.Session ? last
            : new AgentBoardRow(state.Session, "", null, null, state.AtUtc, state.AtUtc, AgentState.Waiting, "", false, default, []);
        ApplyAgentStatus(row, state.AtUtc - TimeSpan.FromTicks(1));
    }

    /// <summary><paramref name="row"/> with the pushed state laid over it: busy or waiting (held by pace stays held while busy),
    /// asking, and the subagent count when the push counted them.</summary>
    internal static AgentBoardRow Overlay(AgentBoardRow row, PushedState state)
    {
        var turn = !state.Busy ? AgentState.Waiting : row.State == AgentState.HeldByPace ? AgentState.HeldByPace : AgentState.Working;
        var subagents = row.Subagents;
        if (state.Subagents is { } n && n != subagents.Count)
            subagents = n <= subagents.Count ? [.. subagents.Take(n)]
                : [.. subagents, .. Enumerable.Range(0, n - subagents.Count).Select(i => new SubagentActivity(
                    i == 0 && state.Agent is { Length: > 0 } agent && subagents.All(s => s.AgentId != agent) ? agent : "",
                    row.SessionId, "", state.AtUtc, state.AtUtc, default))];
        // Asking keeps the question it was asking when the push read none; it ends with asking (M.ORCH-T3527).
        var askingText = !state.Asking ? null : state.AskingText ?? (row.Asking ? row.AskingText : null);
        if (turn == row.State && state.Asking == row.Asking && askingText == row.AskingText && ReferenceEquals(subagents, row.Subagents)) return row;
        var detail = turn == row.State ? row.StateDetail : turn == AgentState.Waiting ? "Waiting for you" : "Working";
        return row with { State = turn, StateDetail = detail, Asking = state.Asking, AskingText = askingText, Subagents = subagents };
    }

    /// <summary>Shows "not sent, reconnecting" for a few seconds (M.ORCH-T979): the input is dropped, never replayed later.</summary>
    private void ShowInputNotSent()
    {
        InputNotSent = true;
        if (notSentTimer is null)
        {
            notSentTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            notSentTimer.Tick += (_, _) => { notSentTimer.Stop(); InputNotSent = false; };
        }
        notSentTimer.Stop();
        notSentTimer.Start();
    }

    /// <summary>Shows who holds the keyboard (M.ORCH-T2558) until it changes, or an older host's "another viewer is typing" hint
    /// for <see cref="TermProtocol.TypingWindow"/>. On the UI thread.</summary>
    private void ShowOtherTyping(string text)
    {
        TypingText = text;
        typingTimer?.Stop();
        if (text != TermProtocol.OtherTypingText) return;
        typingTimer ??= NewTypingTimer();
        typingTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer NewTypingTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TermProtocol.TypingWindow };
        timer.Tick += (_, _) => { timer.Stop(); TypingText = ""; };
        return timer;
    }

    // ── remote broadcast (M.ORCH-T935) ──────────────────────────────────────────

    private IReadOnlyList<TermWatcher> watchers = [];
    /// <summary>Shared with remote viewers, broadcast paused, and masked (on by default).</summary>
    private bool shared, broadcastPaused, masked = true;

    /// <summary>The remote viewers attached to it through the team gateway now.</summary>
    public IReadOnlyList<TermWatcher> Watchers => watchers;

    /// <summary>A remote viewer is attached to it now.</summary>
    public bool IsWatched => watchers.Count > 0;

    /// <summary>Shared with remote viewers (on its own, or by "share my sessions"). Off by default.</summary>
    public bool IsShared => shared;

    /// <summary>Its remote broadcast is paused: remote viewers see "paused by owner" and nothing else.</summary>
    public bool IsBroadcastPaused => broadcastPaused;

    /// <summary>Secrets are masked on its remote streams (the default).</summary>
    public bool IsMasked => masked;

    /// <summary>The "being watched" banner shows while someone is attached remotely or its broadcast is paused.</summary>
    public bool ShowBroadcastBanner => IsHosted && (IsWatched || broadcastPaused);

    /// <summary>The banner's text: who is watching, how, and whether it's paused or unmasked.</summary>
    public string BroadcastText
    {
        get
        {
            var who = string.Join(", ", watchers.Select(w => $"{w.Viewer} ({(w.Mode == "interact" ? "can type" : "watching")}{(w.From is { Length: > 0 } f ? $", from {f}" : "")})"));
            var text = watchers.Count == 0 ? "No one is watching remotely." : $"Being watched remotely by {who}.";
            if (broadcastPaused) text += " Broadcast paused: remote viewers see nothing until you resume.";
            else if (!masked) text += " Secrets are NOT masked for remote viewers.";
            return text;
        }
    }

    /// <summary>The broadcast button's words: "Resume broadcast" while paused, else "Pause broadcast".</summary>
    public string PauseButtonText => broadcastPaused ? "Resume broadcast" : "Pause broadcast";

    /// <summary>Applies the owner's broadcast choices and the gateway's attached viewers to this tab.</summary>
    internal void SetBroadcast(TermBroadcastSettings settings, IReadOnlyList<TermWatcher> all)
    {
        var id = TermId;
        List<TermWatcher> mine = id is null ? [] : all.Where(w => string.Equals(w.SessionId, id, StringComparison.OrdinalIgnoreCase)).ToList();
        var changed = mine.Count != watchers.Count || !mine.Select(w => w.Connection).SequenceEqual(watchers.Select(w => w.Connection));
        watchers = mine;
        changed |= Set(ref shared, id is not null && settings.IsShared(id), nameof(IsShared));
        changed |= Set(ref broadcastPaused, id is not null && settings.IsPaused(id), nameof(IsBroadcastPaused));
        changed |= Set(ref masked, id is null || settings.IsMasked(id), nameof(IsMasked));
        if (!changed) return;
        Raise(nameof(Watchers));
        Raise(nameof(IsWatched));
        Raise(nameof(ShowBroadcastBanner));
        Raise(nameof(BroadcastText));
        Raise(nameof(PauseButtonText));
    }

    /// <summary>The process its CLI runs under: the TermHost for a hosted tab (the Launcher host and the CLI are its
    /// descendants), else the process ConPTY started (the PowerShell that runs the command); null before it starts.</summary>
    internal int? RootPid => IsHosted ? Session?.HostPid : (Local?.ConPTYTerm?.Process as ProcessFactory.WrappedProcess)?.Pid;

    internal bool HasExited
    {
        get
        {
            if (IsHosted) return hostEnded;
            try { return Local?.ConPTYTerm?.Process is { } p && p.HasExited; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
        }
    }

    /// <summary>Whether its CLI asked for bracketed paste (T868): from the host's Modes frames when hosted, so a reattached tab
    /// knows at once; from the output when in-process.</summary>
    internal bool Bracketed => ((Terminal?.Modes ?? Tap?.Modes ?? localModes) & TermModes.BracketedPaste) != 0;

    /// <summary>The in-process tab's bracketed-paste state, as <see cref="TerminalPaste"/> reads it from the output.</summary>
    internal void SetLocalBracketed(bool on) => localModes = on ? localModes | TermModes.BracketedPaste : localModes & ~TermModes.BracketedPaste;

    /// <summary>Writes <paramref name="data"/> to the CLI as typed input; false when there's nowhere to write it yet.</summary>
    internal bool WriteInput(string data)
    {
        if (Terminal is { Connection: { } connection })
        {
            connection.WriteInput(data);
            return true;
        }
        if (Local?.ConPTYTerm is { } term)
        {
            term.WriteToTerm(data.AsSpan());
            return true;
        }
        return false;
    }

    /// <summary>The renderer's selected text, clearing it (copy and cut, T866/T867).</summary>
    internal string? ReadSelection() => Terminal is { } terminal ? terminal.ReadSelection() : Local?.Terminal?.GetSelectedText();

    /// <summary>Set by <see cref="TerminalCopy"/> after a copy or cut on this pane, so the auto-repeats of the held chord don't
    /// go on to interrupt its CLI; per pane, so holding the chord here and shifting focus to another pane mid-repeat can't
    /// swallow that other pane's own Ctrl+C/X (M.ORCH-T1278).</summary>
    internal bool SwallowCopyRepeats { get; set; }

    private void UseRelay()
    {
        var relay = new ScreenTerminal();
        // A relay replaced since (a revive, or a parked tab resumed, M.ORCH-T2073) never ends the tab it no longer draws.
        relay.Exited += code => { if (ReferenceEquals(Relay, relay)) OnHostExited(code); };
        relay.ReconnectingChanged += OnReconnecting;
        relay.OtherTyping += ShowOtherTyping;
        relay.InputDropped += () => { if (!killRequested && !Ended) ShowInputNotSent(); };
        relay.Detached += why => { if (ReferenceEquals(Relay, relay)) OnDetached(why); };
        // Claude's usage figures read off its screen (M.ORCH-T1118): fed on the relay's reader thread, parsed on the pool.
        if (Request.Provider == "Claude") relay.OutputTap = (screen ??= new Budget.ScreenUsageScanner(OnScreenUsage)).Feed;
        relay.InputTap = OnInputSent;
        relay.ReleaseHiddenAfter = DashboardTimings.HiddenRenderer;
        relay.Paused = !isSelected;
        Relay = relay;
        ((TerminalView)Control).Child = relay;
    }

    /// <summary>Whether a hosted tab attaching to a host speaking <paramref name="protocol"/> keeps only a <see cref="Tap"/>
    /// (M.ORCH-T3330): with <see cref="CliWindows"/> on, for this machine's own CLIs on a host serving several viewers.</summary>
    internal bool TapsFor(int protocol) => CliWindows && !IsRemote && RelayTap.Supports(protocol);

    /// <summary>The tab's relay, not attached yet, is swapped for a headless tap (M.ORCH-T3330): the CLI shows in its own window,
    /// so this pane holds no view, and still learns of its exit and reads its usage.</summary>
    private void UseTap()
    {
        if (Relay is { } relay)
        {
            ((TerminalView)Control).Child = null;
            relay.Dispose();
            Relay = null;
        }
        var tap = new RelayTap();
        tap.Exited += code => { if (ReferenceEquals(Tap, tap)) OnHostExited(code); };
        tap.ReconnectingChanged += OnReconnecting;
        tap.Detached += why => { if (ReferenceEquals(Tap, tap)) OnDetached(why); };
        if (Request.Provider == "Claude") tap.OutputTap = (screen ??= new Budget.ScreenUsageScanner(OnScreenUsage)).Feed;
        Tap = tap;
    }

    private void OnHostExited(int code)
    {
        ExitCode = code;
        hostEnded = true;
        Ended = true;
    }

    private void OnReconnecting(bool on)
    {
        if (on && !Reconnecting && !killRequested) OrchestratorLog.For("Terminals").Information("{Title:l}: lost its TermHost's pipe; reconnecting", Title);
        Reconnecting = on && !killRequested;
    }

    private void OnDetached(string why)
    {
        if (killRequested) return;
        OrchestratorLog.For("Terminals").Information("{Title:l}: detached from its TermHost ({Why:l})", Title, why);
        hostEnded = true;
        Ended = true;
    }

    /// <summary>Window mode turned on or off (the CliWindows setting, or the phone layout forcing tabs, M.ORCH-T3332): a live
    /// hosted tab of this machine's swaps its relay for a tap, or its tap for a relay, and attaches afresh; the host keeps
    /// running. Nothing for a remote, in-process, ended or unattached tab, or one already as wanted. On the UI thread; never throws.</summary>
    internal void FollowHostMode()
    {
        try
        {
            if (killRequested || Ended || IsRemote || Local is not null || Session is not { } session) return;
            if (TapsFor(session.Protocol) == (Tap is not null)) return;
            // Take the ScreenTerminal out of the tab's view and dispose it, and drop any tap, before UseRelay seats a fresh one; on the CliWindows tap path Attach then swaps that one for a tap (UseTap) and the view stays empty.
            ((TerminalView)Control).Child = null;
            Relay?.Dispose();
            Relay = null;
            DropTap();
            UseRelay();
            Attach(session);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Switching {Title:l} between its window and its tab failed; contained", Title); }
    }

    /// <summary>Drops the tab's tap, if it has one; the host keeps running.</summary>
    private void DropTap()
    {
        if (Tap is not { } tap) return;
        Tap = null;
        tap.Dispose();
    }

    private Budget.ScreenUsageScanner? screen;

    /// <summary>Its CLI drew usage figures (M.ORCH-T1118): written as its login's fresh reading (the global login's only when it
    /// runs on no login folder at all). On the pool; never throws.</summary>
    private void OnScreenUsage(Budget.ReportedUsage reading) =>
        Budget.ScreenUsage.Record(Login, Request.ConfigDir ?? Session?.ConfigDir, reading, DateTime.UtcNow);

    private void UseLocal()
    {
        var local = new EasyTerminalControl
        {
            StartupCommandLine = Request.ProcessCommandLine(pipeName),
            WorkingDirectory = Request.Directory,
            // Windows Terminal's own Campbell scheme: without a theme the renderer's 16-color table isn't set, and the CLI's
            // colors were lost (what M.ORCH-T751 removed the old panes over).
            Theme = Campbell,
        };
        Local = local;
        ((TerminalView)Control).Child = local;
        TerminalPaste.Track(this, local);
    }

    /// <summary>Attaches the tab to its TermHost's session.</summary>
    internal void Attach(TermSessionRecord session)
    {
        Session = session;
        TermId = session.Id;
        var attachedUtc = DateTime.UtcNow;
        if (Relay is { Connection: null } && TapsFor(session.Protocol)) UseTap();
        Func<bool> alive = () => !killRequested && HostAlive(session, attachedUtc, DateTime.UtcNow);
        Tap?.Attach(session.Pipe, session.Protocol, alive);
        Relay?.Attach(session.Pipe, session.Protocol, alive);
    }

    /// <summary>How long a host that hasn't registered yet (TermLauncher gave up waiting after 5 s and returned its launch's
    /// record) counts as alive while its process runs, so the tab keeps retrying (M.ORCH-T972).</summary>
    internal static readonly TimeSpan RegisterGrace = TimeSpan.FromSeconds(30);

    /// <summary>Whether <paramref name="session"/>'s host still runs, by the registry (the pid alive and not reused): what keeps
    /// a dropped relay reconnecting (M.ORCH-T966). Within <see cref="RegisterGrace"/> of attaching, an unregistered host whose
    /// process runs counts too (M.ORCH-T972). A registry file that couldn't be read just now is unknown, not gone (M.ORCH-T1035):
    /// then the host's own process decides, so a passing read failure never strands the tab as ended. Reads files, so it is
    /// called off the UI thread.</summary>
    internal static bool HostAlive(TermSessionRecord session, DateTime attachedUtc, DateTime nowUtc)
    {
        if (!TermSessions.TryGet(session.Id, out var live)) return TermSessions.IsHostRunning(session);
        return live is not null
            ? live.HostPid == session.HostPid
            : nowUtc - attachedUtc < RegisterGrace && TermSessions.IsHostRunning(session);
    }

    /// <summary>A tab marked ended whose session's host turned up after all (its term-session started, M.ORCH-T972): attached
    /// afresh to <paramref name="session"/>. On the UI thread; never throws.</summary>
    internal void Revive(TermSessionRecord session)
    {
        try
        {
            if (killRequested || !IsHosted || session.Exited) return;
            OrchestratorLog.For("Terminals").Information("{Title:l}: its TermHost {Id:l} (pid {Pid}) registered; reattaching the ended tab", Title, session.Id, session.HostPid);
            // Take the dead ScreenTerminal out of the tab's view and dispose it, and drop any tap, before UseRelay seats a fresh ScreenTerminal for the revived host.
            ((TerminalView)Control).Child = null;
            Relay?.Dispose();
            Relay = null;
            DropTap();
            hostEnded = false;
            Reconnecting = false;
            Ended = false;
            UseRelay();
            Attach(session);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Reviving {Title:l} failed; contained", Title); }
    }

    private bool parked;

    /// <summary>Parked (M.ORCH-T2073, part of M.ORCH-T1739): its claude process was closed to free its memory, and the tab stays
    /// as a stub showing its last lines, <see cref="Ended"/> but kept: never pruned as long-ended, still its login's tab (a parked
    /// General Prompt still counts as that login's one, M.ORCH-T1957), and shown again it resumes the conversation
    /// (<see cref="ParkedSession"/>, <c>orchestrator start --resume</c>) in place (<see cref="TerminalsViewModel.Resume"/>).</summary>
    public bool Parked
    {
        get => parked;
        private set { if (Set(ref parked, value)) Raise(nameof(StateText)); }
    }

    /// <summary>The Claude session a <see cref="Parked"/> tab resumes on; null while it isn't parked.</summary>
    public string? ParkedSession { get; private set; }

    /// <summary>Marks the tab parked on <paramref name="session"/> once its CLI was ended (<see cref="TerminalsViewModel.Park"/>):
    /// parked first, then ended, so whatever follows its end already sees it as a stub.</summary>
    internal void MarkParked(string session)
    {
        ParkedSession = session;
        Parked = true;
        hostEnded = true;
        Reconnecting = false;
        Ended = true;
    }

    /// <summary>A parked tab made live again (M.ORCH-T2073): <paramref name="request"/> (its own, resuming <see cref="ParkedSession"/>)
    /// replaces what opened it, and a fresh relay waits for the host <see cref="TerminalsViewModel.Resume"/> starts. Its name,
    /// colour, place and session are kept. On the UI thread.</summary>
    internal void Unpark(PaneRequest request)
    {
        var session = ParkedSession;
        // Take the parked tab's old ScreenTerminal out of the view and dispose it, and drop any tap; the UseRelay below seats a fresh one.
        ((TerminalView)Control).Child = null;
        Relay?.Dispose();
        Relay = null;
        DropTap();
        Request = request;
        System.Windows.Automation.AutomationProperties.SetName(Control, Title);
        Raise(nameof(Request)); Raise(nameof(Name)); Raise(nameof(Title)); Raise(nameof(Tooltip)); Raise(nameof(TabHoverTip));
        TabBrush = BrushFor(Request);
        killRequested = false;
        hostEnded = false;
        Reconnecting = false;
        Session = null;
        TermId = null;
        HostPid = null;
        SessionId = session;
        ParkedSession = null;
        // The closed CLI's status row is no reading of the resumed one: what waits for it to come up waits afresh.
        pushed = null;
        ApplyAgentStatus(null, DateTime.UtcNow);
        // Unparked before it's live again, so its revival is never read as a parked tab's.
        Parked = false;
        Ended = false;
        UseRelay();
    }

    /// <summary>Its host couldn't start: the CLI runs in this process after all, as before T926.</summary>
    internal void FallBackToLocal()
    {
        if (Local is not null) return;
        var old = Relay;
        Relay = null;
        DropTap();
        TermId = null;
        Session = null;
        // Out of the window first: its native window is released only once it's no longer shown.
        ((TerminalView)Control).Child = null;
        old?.Dispose();
        UseLocal();
    }

    /// <summary>Releases the terminal once its tab is closed: a hosted tab's pipe (the host was asked to end first) and every
    /// native window. Never throws.</summary>
    internal void DisposeControl()
    {
        try
        {
            // Each is otherwise self-stopping on its own Tick (bughunt, M.ORCH-T1538): left running past a close, the
            // eventual tick still ran SetPresumed(null)/RaiseBadges()/PresumptionChanged against this already-disposed pane.
            presumeTimer?.Stop();
            notSentTimer?.Stop();
            typingTimer?.Stop();
            screen?.Dispose();
            if (Relay is { } relay)
            {
                // Its reader thread may still hold the relay a moment: no tap left to call back into this closed pane (M.ORCH-T3192).
                relay.OutputTap = null;
                relay.InputTap = null;
                relay.Dispose();
            }
            else if (Tap is { } tap)
            {
                tap.OutputTap = null;
                tap.Dispose();
            }
            else if (Local is { } local)
            {
                local.DisconnectConPTYTerm();
                TerminalView.DisposeWindows(local);
            }
            remoteLink?.Dispose();
            // Out of the visual tree, so the tab host holds no path back to this pane through its Child (M.ORCH-T3192).
            if (Control is TerminalView view) view.Child = null;
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Disposing a closed terminal failed; contained"); }
    }

    /// <summary>Ends its CLI: the whole tree under the tab's process. A hosted tab's host is killed, which takes its ConPTY and
    /// CLI with it; one still starting is killed as soon as it registers. False when a hosted tab's host still runs and
    /// couldn't be killed (M.ORCH-T1034): the tab should stay.</summary>
    internal bool Kill()
    {
        if (IsHosted || TermId is not null)
        {
            killRequested = true;
            if (Session is { } session && !KillHost(session))
            {
                killRequested = false;
                return false;
            }
            return true;
        }
        // A process that's already gone is a no-op, however it reports that (it can exit just before the kill).
        try { Local?.ConPTYTerm?.Process?.Kill(true); }
        catch (Exception) { }
        return true;
    }

    /// <summary>Whether <see cref="Kill"/> was asked before its host registered.</summary>
    internal bool KillRequested => killRequested;

    /// <summary>Kills <paramref name="session"/>'s host and everything under it, when its pid is still that host (not reused).</summary>
    internal static bool KillHost(TermSessionRecord session) => TermHostKill.Kill(session);
}

/// <summary>
/// Every terminal open in the dashboard's Terminals panels (M.ORCH-T810), whoever's: one list for the window, on the global
/// login's tab. Each person's page shows its own (<see cref="PersonTerminalsViewModel"/>); the terminals themselves all live in
/// the panel's one host grid, since a native terminal can't be re-templated without starting over, and only the shown person's
/// chosen one is visible (<see cref="SelectedPane"/>).
/// <para>Each CLI starts in its own TermHost (M.ORCH-T926) and the tab attaches to it; on start the dashboard reattaches every
/// live hosted session (<see cref="ReattachAsync"/>) and follows the <c>term-session</c> bus kind (<see cref="OnTermSession"/>).</para>
/// </summary>
public sealed class TerminalsViewModel : ObservableObject
{
    private readonly string? pipeName;
    private readonly HashSet<string> launching = new(StringComparer.OrdinalIgnoreCase);
    private TerminalPaneViewModel? selected;

    /// <summary>The dashboard's terminals; <paramref name="pipeName"/>, when given, is handed to every CLI it
    /// launches.</summary>
    public TerminalsViewModel(string? pipeName = null)
    {
        this.pipeName = pipeName;
        CloseCommand = new RelayCommand(p => { if (p is TerminalPaneViewModel pane) { if (CloseRoute is { } route) route(pane); else CloseAsked(pane); } });
    }

    private MeshUiReplica? queueReplica;
    private readonly Dictionary<string, PromptQueueViewModel> queues = new(StringComparer.Ordinal);

    /// <summary>The shared UI replica each pane's prompt queue is read from (M.ORCH-T3166): set, every pane gets the
    /// <see cref="PromptQueueViewModel"/> of its <see cref="TerminalPaneViewModel.QueueSessionId"/>, one per session id, kept while a
    /// pane shows that CLI; null (the default, and in tests that don't set it) shows no queue.</summary>
    internal MeshUiReplica? QueueReplica
    {
        get => queueReplica;
        set
        {
            if (ReferenceEquals(queueReplica, value)) return;
            if (queueReplica is null) Panes.CollectionChanged += (_, _) => SyncQueues();
            foreach (var q in queues.Values) q.Dispose();
            queues.Clear();
            foreach (var pane in Panes) pane.Queue = null;
            queueReplica = value;
            SyncQueues();
        }
    }

    /// <summary>Runs a queue's re-read on the UI thread; null posts to the application's dispatcher. Tests run it at once.</summary>
    internal Action<Action>? QueueDispatch { get; init; }

    /// <summary>The queue view model shown for <paramref name="sessionId"/>; null when no pane shows that CLI.</summary>
    internal PromptQueueViewModel? QueueOf(string sessionId) => queues.GetValueOrDefault(sessionId);

    /// <summary>Gives every pane the queue of its session id (one per id, made on first use) and lets go of any no live pane shows.</summary>
    internal void SyncQueues()
    {
        if (queueReplica is not { } replica) return;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pane in Panes)
        {
            if (pane.Ended || pane.Request.IsMenu || pane.QueueSessionId is not { } id) { pane.Queue = null; continue; }
            if (!queues.TryGetValue(id, out var q)) queues[id] = q = new PromptQueueViewModel(replica, id, QueueDispatch);
            pane.Queue = q;
            used.Add(id);
        }
        foreach (var id in queues.Keys.Where(k => !used.Contains(k)).ToList())
        {
            queues[id].Dispose();
            queues.Remove(id);
        }
    }

    /// <summary>Asks before a tab's close ends its CLI (M.ORCH-T1437): true closes it now, false leaves it open. Null closes
    /// unasked (tests); the window sets one that opens its Close CLI modal and answers false, closing the tab itself from the
    /// modal's Close (M.ORCH-T1442).</summary>
    internal Func<TerminalPaneViewModel, bool>? ConfirmClose { get; set; }

    /// <summary>The ConfirmCliClose setting (M.ORCH-T1442, on by default), as of the last refresh: off, a running CLI's tab
    /// closes unasked too.</summary>
    internal bool ConfirmCloseEnabled { get; set; } = true;

    private bool cliWindowsSetting, phoneLayout;

    /// <summary>The machine's CliWindows setting (M.ORCH-T3331), as of the last refresh: on, each hosted CLI shows in its own
    /// window and its tab keeps only a tap (M.ORCH-T3332), unless <see cref="PhoneLayout"/>. On the UI thread.</summary>
    internal bool CliWindowsSetting
    {
        get => cliWindowsSetting;
        set { cliWindowsSetting = value; ApplyHostMode(); }
    }

    /// <summary>Whether the window is in the phone layout (M.ORCH-T1543), which forces tabs: a phone over Remote Desktop sees
    /// one window, so the CLIs stay in it (M.ORCH-T3332). On the UI thread.</summary>
    internal bool PhoneLayout
    {
        get => phoneLayout;
        set { phoneLayout = value; ApplyHostMode(); }
    }

    /// <summary>Raised on the UI thread when window mode turned on or off (<see cref="TerminalPaneViewModel.CliWindows"/>).</summary>
    internal event EventHandler? HostModeChanged;

    /// <summary>Window mode is <see cref="CliWindowsSetting"/> outside <see cref="PhoneLayout"/> (M.ORCH-T3332): when it changes,
    /// every live hosted tab of this machine's swaps between its relay and its tap.</summary>
    private void ApplyHostMode()
    {
        var on = cliWindowsSetting && !phoneLayout;
        if (TerminalPaneViewModel.CliWindows == on) return;
        TerminalPaneViewModel.CliWindows = on;
        OrchestratorLog.For("Terminals").Information("CLI windows {State:l}", on ? "on: each CLI shows in its own window" : "off: CLIs show as tabs");
        foreach (var pane in Panes.ToList()) pane.FollowHostMode();
        HostModeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A person's close (the tab's X, <see cref="CloseCommand"/>): asks first, unless its CLI has already ended or the
    /// ConfirmCliClose setting is off, and closes only on yes. Pruning and replacing ended tabs call <see cref="Close"/> unasked.
    /// False when it wasn't closed now.</summary>
    internal bool CloseAsked(TerminalPaneViewModel pane)
    {
        if (!pane.Ended && !pane.HasExited && !pane.IsRemote && ConfirmCloseEnabled && ConfirmClose is { } confirm && !confirm(pane)) return false;
        Close(pane);
        return true;
    }

    /// <summary>The confirm box's wording for closing <paramref name="pane"/> (M.ORCH-T1437).</summary>
    internal static string CloseQuestion(TerminalPaneViewModel pane) => $"Close '{pane.Name}'? This ends the CLI running in it.";

    /// <summary>Whether new CLIs start in a TermHost (when one is installed); off, every tab runs in this process.</summary>
    public bool UseTermHost { get; init; } = true;

    /// <summary>Starts a hosted CLI and returns its record; blocks (the default is <see cref="TermLauncher.Start(TermLaunchSpec, TimeSpan?)"/>,
    /// or <see cref="TermLauncher.StartElevated(TermLaunchSpec, TimeSpan?)"/> for a <see cref="TermLaunchSpec.Elevated"/> spec,
    /// waiting <see cref="DashboardTimings.ElevatedTermWait"/> for the UAC prompt and the host, M.ORCH-T1656). Tests replace it.</summary>
    internal Func<TermLaunchSpec, TermSessionRecord> Launch { get; init; } =
        spec => spec.Elevated ? TermLauncher.StartElevated(spec, DashboardTimings.ElevatedTermWait) : TermLauncher.Start(spec);

    /// <summary>Whether a TermHost can be started (the default looks for one). Tests replace it.</summary>
    internal Func<bool> HostAvailable { get; init; } = () => TermLauncher.FindHost() is not null;

    /// <summary>A live hosted session by id, or null (the default reads the registry). Tests replace it.</summary>
    internal Func<string, TermSessionRecord?> Lookup { get; init; } = id => TermSessions.Get(id);

    /// <summary>Ends an orphaned host (the default kills it and its tree). Tests replace it.</summary>
    internal Action<TermSessionRecord> KillOrphan { get; init; } = session => TerminalPaneViewModel.KillHost(session);

    /// <summary>The locked logins' emails (M.ORCH-T2125, <see cref="Open"/>'s catch-all guard): the live database's, unless
    /// set. Tests replace it.</summary>
    internal Func<IReadOnlySet<string>> LockedLogins { get; init; } = LoginLocks.LiveLocked;

    /// <summary>The global login's email, for <see cref="Open"/>'s lock guard on a request with no login of its own; null
    /// while it isn't known.</summary>
    internal Func<string?> GlobalLogin { get; set; } = () => null;

    /// <summary>After a failed launch, how long to look for its host having started anyway (to adopt it), and how long after
    /// falling back to keep watching for it (to end it) (M.ORCH-T971).</summary>
    internal TimeSpan OrphanWait { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan OrphanWatch { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Ids whose launch failed and whose tab runs its CLI in this process instead: a host that turns up under one is an
    /// orphan, ended, never given a second tab (M.ORCH-T971).</summary>
    private readonly HashSet<string> abandoned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every open terminal tab, across all logins.</summary>
    public ObservableCollection<TerminalPaneViewModel> Panes { get; } = [];

    /// <summary>How long showing a newly-chosen pane may take, past the click itself, before it's logged (M.ORCH-T1537):
    /// generous, so only a real stall is noisy.</summary>
    private static readonly TimeSpan SlowShowThreshold = TimeSpan.FromMilliseconds(300);

    /// <summary>The one terminal on screen, the shown person's chosen one; null shows none.</summary>
    public TerminalPaneViewModel? SelectedPane
    {
        get => selected;
        set
        {
            if (value is not null && !Panes.Contains(value)) return;
            if (selected == value) return;
            using var stall = MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("selecting a CLI tab");
            if (selected is not null) selected.IsSelected = false;
            selected = value;
            if (selected is not null)
            {
                // Timed (M.ORCH-T1537): Select()'s own Stopwatch (MainViewModel.Tabs.cs) never fires, which clears the
                // synchronous click path - raising IsSelected/Visibility is cheap, WPF just schedules a later layout/render
                // pass for it. What that pass (or the GPU terminal control's own catch-up, Microsoft.Terminal.Wpf, after
                // sitting Hidden) actually costs has no timing at all today. Queued at Render priority, after whatever
                // layout/paint work the Visibility flip below just queued, as a best-effort proxy for "shown for real".
                var clock = Stopwatch.StartNew();
                var shown = selected;
                selected.IsSelected = true;
                // Switching tabs (or opening one) should hand the keyboard straight to the CLI now on screen, not
                // leave it wherever it last was (e.g. the tab strip itself): queued past the Visibility flip
                // above, since the terminal's native window isn't actually shown until that layout pass runs.
                var pane = selected;
                pane.Control.Dispatcher.InvokeAsync(() => { if (ReferenceEquals(selected, pane)) pane.Control.Focus(); }, DispatcherPriority.Input);
                pane.Control.Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(selected, shown) || clock.Elapsed <= SlowShowThreshold) return;
                    OrchestratorLog.For("Terminals").Warning("Showing {Title:l}'s tab took {Ms}ms", shown.Title, clock.ElapsedMilliseconds);
                }, DispatcherPriority.Render);
                // A parked tab shown (clicked, M.ORCH-T2073) resumes its conversation: queued, so the click itself isn't held up.
                if (pane.Parked)
                    pane.Control.Dispatcher.InvokeAsync(() =>
                    {
                        if (!ReferenceEquals(selected, pane) || !pane.Parked) return;
                        if (Resume(pane) is { } why) OrchestratorLog.For("Terminals").Warning("{Title:l} stays parked: {Why:l}", pane.Title, why);
                    }, DispatcherPriority.Background);
            }
            Raise();
        }
    }

    /// <summary>A terminal was just opened: the window brings it up, on its person's page.</summary>
    public event Action<TerminalPaneViewModel>? Opened;

    /// <summary>A terminal's CLI was seen on another login than the one it was on (moved): it goes to that person's page.</summary>
    public event Action? LoginsChanged;

    /// <summary>A tab was dragged (M.ORCH-T2944): its person's tabs in their new order, and the one moved.</summary>
    public event Action<IReadOnlyList<TerminalPaneViewModel>, TerminalPaneViewModel>? Dragged;

    internal void RaiseDragged(IReadOnlyList<TerminalPaneViewModel> panes, TerminalPaneViewModel moved) => Dragged?.Invoke(panes, moved);

    /// <summary>The session key (<c>gateway/id</c>) the mesh knows <paramref name="pane"/>'s tab by; null for a Launcher menu or a
    /// local tab whose session isn't known yet.</summary>
    internal string? SessionKeyOf(TerminalPaneViewModel pane) => PlaceOf(pane)?.Key;

    /// <summary>Closes the pane passed, asking first unless the ConfirmCliClose setting is off (<see
    /// cref="CloseAsked"/>).</summary>
    public ICommand CloseCommand { get; }

    /// <summary>Where <see cref="CloseCommand"/> sends a close instead of closing at once: the dashboard's cmd.tab.close.</summary>
    internal Action<TerminalPaneViewModel>? CloseRoute { get; set; }

    // ── remote broadcast (M.ORCH-T935) ──────────────────────────────────────────

    private TermBroadcastSettings broadcast = new();
    private IReadOnlyList<TermWatcher> remoteWatchers = [];
    private ICommand? toggleShareCommand, toggleMaskCommand, togglePauseCommand, pauseAllCommand, shareAllCommand;

    /// <summary>Where <c>broadcast.json</c> and <c>watchers.json</c> are (the gateway's folder); tests use their own.</summary>
    internal string? BroadcastDirectory { get; init; }

    /// <summary>"Share my sessions": every session is shared with remote viewers unless it says otherwise.</summary>
    public bool ShareAll => broadcast.ShareAll;

    /// <summary>Every session's remote broadcast is paused.</summary>
    public bool PauseAll => broadcast.PauseAll;

    /// <summary>Shares the tab (its parameter, else the shown one) remotely, or stops sharing it.</summary>
    public ICommand ToggleShareCommand => toggleShareCommand ??= new RelayCommand(p =>
    {
        if (BroadcastId(p) is { } id) ChangeBroadcast(s => s.Share(id, !s.IsShared(id)));
    });

    /// <summary>Turns masking of secrets on the tab's remote streams off, or back on.</summary>
    public ICommand ToggleMaskCommand => toggleMaskCommand ??= new RelayCommand(p =>
    {
        if (BroadcastId(p) is { } id) ChangeBroadcast(s => s.Mask(id, !s.IsMasked(id)));
    });

    /// <summary>Pauses the tab's remote broadcast, or resumes it (Ctrl+Shift+B on the shown one). Resuming a tab while every
    /// session is paused resumes them all.</summary>
    public ICommand TogglePauseCommand => togglePauseCommand ??= new RelayCommand(p =>
    {
        if (BroadcastId(p) is not { } id) return;
        ChangeBroadcast(s => !s.IsPaused(id) ? s.Pause(id, true, DateTime.UtcNow)
            : s.PauseAll ? s.PauseEvery(false, DateTime.UtcNow) : s.Pause(id, false, DateTime.UtcNow));
    });

    /// <summary>Pauses every session's remote broadcast, or resumes them all.</summary>
    public ICommand PauseAllCommand => pauseAllCommand ??= new RelayCommand(() => ChangeBroadcast(s => s.PauseEvery(!s.PauseAll, DateTime.UtcNow)));

    /// <summary>Turns "share my sessions" on or off.</summary>
    public ICommand ShareAllCommand => shareAllCommand ??= new RelayCommand(() => ChangeBroadcast(s => s with { ShareAll = !s.ShareAll, MeshShareApplied = true }));

    private string? BroadcastId(object? parameter) => (parameter as TerminalPaneViewModel ?? SelectedPane)?.TermId;

    /// <summary>A <c>term-watchers</c> bus message (UI thread): who is attached remotely now. Never throws.</summary>
    public void OnWatchers(TermWatchersEvent message)
    {
        try
        {
            remoteWatchers = message.Watchers ?? [];
            ApplyBroadcast();
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Handling a term-watchers message failed; contained"); }
    }

    /// <summary>Rereads the owner's broadcast choices and the gateway's attached viewers (each refresh, and on start).</summary>
    internal void ReadBroadcast()
    {
        try
        {
            broadcast = TermBroadcast.Read(BroadcastDirectory);
            remoteWatchers = TermWatchersBus.Current(BroadcastDirectory);
            ApplyBroadcast();
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Reading the broadcast settings failed; contained"); }
    }

    private void ChangeBroadcast(Func<TermBroadcastSettings, TermBroadcastSettings> change)
    {
        try
        {
            if (TermBroadcast.Update(change, BroadcastDirectory) is { } now)
            {
                broadcast = now;
                // What this machine shares changed (M.ORCH-T2693): the mesh peers' dashboards read it at once.
                if (BroadcastDirectory is null) Mesh.MeshPoker.Poke(MeshPokeBus.Sessions, () => new Settings.JsonStore().LoadSettings());
            }
            else OrchestratorLog.For("Terminals").Warning("Couldn't write the broadcast settings");
            ApplyBroadcast();
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Changing the broadcast settings failed; contained"); }
    }

    private void ApplyBroadcast()
    {
        foreach (var pane in Panes) pane.SetBroadcast(broadcast, remoteWatchers);
        Raise(nameof(ShareAll));
        Raise(nameof(PauseAll));
        Raise(nameof(PauseAllText));
    }

    /// <summary>The pause-all button's words: "Resume all" while every broadcast is paused, else "Pause all".</summary>
    public string PauseAllText => broadcast.PauseAll ? "Resume all" : "Pause all";

    /// <summary>Ticks as of construction, then up by one each call: a tab opened later always sorts after one opened earlier
    /// (M.ORCH-T1170), including across a dashboard restart, since ticks keep rising while this process is down too.</summary>
    private static long nextOrder = DateTime.UtcNow.Ticks;

    /// <summary>This machine's name as the mesh's gateways name it: the first half of a local CLI's session key in the mesh-wide
    /// tab order (M.ORCH-T2802).</summary>
    internal Func<string> HereGateway { get; set; } = () => Environment.MachineName;

    /// <summary>Where <paramref name="pane"/> sorts by the mesh-wide rule (M.ORCH-T2802); null for a Launcher menu, or a local tab
    /// whose session isn't known yet.</summary>
    private TabOrder.Place? PlaceOf(TerminalPaneViewModel pane) =>
        pane.Request.IsMenu ? null
        : pane.Remote is { } r ? new TabOrder.Place(pane.Login, r.StartedUtc, r.Key, pane.Request.Repo)
        : pane.Session is { } s ? new TabOrder.Place(pane.Login, s.StartedUtc, TeamWall.KeyOf(HereGateway(), s.Id), pane.Request.Repo)
        : null;

    private static bool SameLogin(string? a, string? b) =>
        string.Equals(a is { Length: > 0 } ? a : null, b is { Length: > 0 } ? b : null, StringComparison.OrdinalIgnoreCase);

    /// <summary>The position stamp for a new tab of <paramref name="login"/> at <paramref name="place"/> (M.ORCH-T2802): placed
    /// among that login's tabs as listed now (<see cref="TabOrder.IndexFor"/>). At the end it is simply the next stamp; before
    /// another tab, the tabs from there on are restamped after it in their own order, so a person's dragged order is kept.</summary>
    private long StampAt(string? login, TabOrder.Place place)
    {
        var group = Panes.Where(p => SameLogin(p.Login, login)).OrderBy(p => p.Request.Order ?? long.MaxValue).ToList();
        var at = TabOrder.IndexFor([.. group.Select(PlaceOf)], place);
        var stamp = Interlocked.Increment(ref nextOrder);
        if (at < group.Count) Restamp(group.Skip(at));
        return stamp;
    }

    /// <summary>Opens <paramref name="request"/> as a new terminal tab and brings it up; returns an error, or null. Its CLI
    /// starts in a TermHost off the UI thread and the tab attaches once it registers; without a host, or when it fails, the
    /// tab runs the CLI in this process instead (logged). In window mode its own window opens once the tab attaches, unless
    /// <paramref name="showWindow"/> is false (a restore reopening it, M.ORCH-T3421).</summary>
    public string? Open(PaneRequest request, bool showWindow = true)
    {
        if (request.Problem() is { } problem) return problem;
        // Locked (M.ORCH-T2125, catch-all): a locked login can't open a new CLI, Launcher menu included -- only reattach to
        // one already running (Reattach/Resume never call this) or keep one already open.
        if (AccountDirs.Normalize(request.Login is { Length: > 0 } own ? own : GlobalLogin()) is { } login && LockedLogins().Contains(login))
            return $"{login} is locked: it can't open a CLI until it's unlocked again.";
        // Placed by the mesh-wide rule (M.ORCH-T2802): a CLI starting now goes among its repo family's tabs (M.ORCH-T2913), after those that started earlier.
        request = request with { Order = request.IsMenu ? Interlocked.Increment(ref nextOrder)
            : StampAt(request.Login, new TabOrder.Place(request.Login, DateTime.UtcNow, TeamWall.KeyOf(HereGateway(), ""), request.Repo)) };
        var hosted = false;
        if (UseTermHost)
        {
            try { hosted = HostAvailable(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Terminals").Error(ex, "Looking for TermHost failed"); }
            if (!hosted) OrchestratorLog.For("Terminals").Warning("TermHost isn't installed: {Repo:l} runs inside the dashboard", request.Name);
        }
        // M.ORCH-T1656: an elevated CLI can only run under a TermHost (a UAC-elevated --launch respawn); this process itself
        // is never elevated, so running it in-process (the !hosted fallback below) would silently run it unelevated instead.
        if (request.Elevated && !hosted)
            return "An elevated tab needs TermHost installed (UseTermHost is off, or no TermHost build was found).";
        // A repo not cloned yet is cloned by its hosted pane (EnsureCheckoutAsync); an in-process pane has nothing to clone it.
        if (!hosted && !System.IO.Directory.Exists(request.Directory)) return $"Folder not found: {request.Directory}";
        TerminalPaneViewModel pane;
        try { pane = new TerminalPaneViewModel(request, pipeName, hosted); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Couldn't open a terminal for {Repo:l}", request.Name);
            return $"Couldn't open a terminal: {ex.Message}";
        }
        Panes.Add(pane);
        Opened?.Invoke(pane);
        if (hosted) _ = StartHostedAsync(pane, showWindow);
        return null;
    }

    /// <summary>Opens another mesh machine's CLI <paramref name="session"/> as a tab here (M.ORCH-T2656) and brings it up; one
    /// already open on it is brought up instead (and <paramref name="link"/> let go). Nothing starts or ends on that machine.
    /// <paramref name="show"/> false opens it without bringing it up (a mirrored peer CLI, M.ORCH-T2694). Keys typed while its
    /// stream is down are held up to <paramref name="pendingInputMaxBytes"/> for the next attach (M.ORCH-T2872). <paramref name="node"/>,
    /// the machine's display name, is what the tab says it is reconnecting to while its stream is down (M.ORCH-T2873).</summary>
    internal TerminalPaneViewModel OpenRemote(WallSession session, PaneRequest request, Func<CancellationToken, Task<System.IO.Stream>> connect,
        Func<bool> alive, IDisposable? link, string? node, bool show = true, int pendingInputMaxBytes = 0)
    {
        if (Panes.FirstOrDefault(p => !p.Ended && p.Remote?.Key == session.Key) is { } open)
        {
            link?.Dispose();
            if (show) Opened?.Invoke(open);
            return open;
        }
        // A mirrored tab opens at its place by the mesh-wide rule (M.ORCH-T2802), not appended: the peer's own dashboard lists
        // its CLIs the same way, so both show them in the same order.
        var pane = new TerminalPaneViewModel(request with { Order = StampAt(request.Login, new TabOrder.Place(request.Login, session.StartedUtc, session.Key, request.Repo)) },
            session, connect, alive, link, node, pendingInputMaxBytes);
        Panes.Add(pane);
        if (show) Opened?.Invoke(pane);
        return pane;
    }

    /// <summary>Starts <paramref name="pane"/>'s CLI under a TermHost off the UI thread, then attaches the tab, or falls back to
    /// an in-process terminal when the host can't start. Never throws.</summary>
    private async Task StartHostedAsync(TerminalPaneViewModel pane, bool showWindow = true)
    {
        var dispatcher = pane.Control.Dispatcher;
        var id = TermProtocol.NewSessionId();
        pane.TermId = id;
        lock (launching) launching.Add(id);
        TermSessionRecord? record = null;
        Exception? failure = null;
        // A repo pane readies its checkout first (M.ORCH-T3346): cloned when missing, fast-forwarded when clean, progress on
        // its state line. A clone that failed ends the pane with a plain message; the CLI never starts.
        if (pane.Request.IsRepoPane && await EnsureCheckoutAsync(pane, dispatcher).ConfigureAwait(false) is { } refused)
        {
            await dispatcher.InvokeAsync(() =>
            {
                try { if (Panes.Contains(pane) && !pane.KillRequested) pane.EndWithMessage(refused); }
                finally { lock (launching) launching.Remove(id); }
            });
            pane.TermId = null;
            return;
        }
        try
        {
            // The tab's look goes beside the host's record, so a restarted dashboard reattaches it as it was.
            TermPaneFile.Write(id, pane.Request);
            var spec = TermLaunchSpec.From(pane.Request, pipeName) with { Id = id };
            record = await Task.Run(() => Launch(spec)).ConfigureAwait(false);
        }
        catch (Exception ex) { failure = ex; }

        // A launch that timed out, failed or printed no record may have started its detached host all the same (M.ORCH-T971):
        // the launch named the session (--id), so a host registered under it is adopted into this tab instead of the CLI
        // running twice; one that turns up only after the fallback is ended (WatchForOrphan, Reattach).
        if (record is null)
        {
            record = await Task.Run(() => FindOrphan(id)).ConfigureAwait(false);
            if (record is not null)
                OrchestratorLog.For("Terminals").Warning(failure, "TermHost's launch of {Repo:l} failed but its host {Id:l} (pid {Pid}) runs; the tab adopts it", pane.Request.Name, id, record.HostPid);
        }

        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (record is null)
                {
                    OrchestratorLog.For("Terminals").Error(failure, "TermHost couldn't start {Repo:l}; it runs inside the dashboard instead", pane.Request.Name);
                    TermPaneFile.Delete(id);
                    lock (launching) abandoned.Add(id);
                    _ = Task.Run(() => WatchForOrphan(id));
                    if (Panes.Contains(pane) && !pane.KillRequested) pane.FallBackToLocal();
                    return;
                }
                if (!Panes.Contains(pane) || pane.KillRequested)
                {
                    // Closed while its host was starting: the host is ended now that it's known.
                    TerminalPaneViewModel.KillHost(record);
                    return;
                }
                pane.Attach(record);
                // In window mode the tap exists only now, so the ShowPane at Opened found nothing to show (M.ORCH-T3421): the
                // CLI started from this dashboard gets its own window as it attaches.
                if (showWindow) CliWindows.Show(pane);
                Changed?.Invoke();
            }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Attaching {Repo:l} to its TermHost failed; contained", pane.Request.Name); }
            finally { lock (launching) launching.Remove(id); }
        });
    }

    /// <summary>Seam: clones or fast-forwards a repo pane's checkout (M.ORCH-T3346); tests set their own.</summary>
    internal Func<PaneRequest, IProgress<string>, Task<RepoCheckoutResult>> EnsureCheckout { get; init; } = (request, progress) =>
        RepoCheckout.EnsureLatestAsync(request.Repo!, request.Directory, RepoCheckout.RemoteFor(request.Repo!), progress);

    /// <summary>Readies <paramref name="pane"/>'s repo before its CLI starts, each progress line on its state line. Returns why the
    /// pane can't start (a failed clone: no folder to run in), else null; a pull that failed or left a dirty checkout alone is no
    /// reason not to start. Never throws.</summary>
    private async Task<string?> EnsureCheckoutAsync(TerminalPaneViewModel pane, System.Windows.Threading.Dispatcher dispatcher)
    {
        var request = pane.Request;
        try
        {
            var progress = new Progress<string>(line => dispatcher.BeginInvoke(() => { if (!pane.Ended) pane.StartupText = line; }));
            var result = await EnsureCheckout(request, progress).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() => pane.StartupText = "");
            if (result.Outcome != RepoCheckoutOutcome.Failed && result.Outcome != RepoCheckoutOutcome.LeftAlone)
                return System.IO.Directory.Exists(request.Directory) ? null : $"{request.Repo} has no folder at {request.Directory}";
            OrchestratorLog.For("Terminals").Warning("{Title:l}: {Summary:l}", pane.Title, result.Summary);
            if (System.IO.Directory.Exists(request.Directory) && result.Usable) return null;
            return $"couldn't clone {request.Repo}: {result.Reason ?? "unknown reason"}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Readying {Repo:l}'s checkout failed; contained", request.Repo);
            await dispatcher.InvokeAsync(() => pane.StartupText = "");
            return System.IO.Directory.Exists(request.Directory) ? null : $"couldn't clone {request.Repo}: {ex.Message}";
        }
    }

    /// <summary>The host of a failed launch <paramref name="id"/> when it registered anyway within <see cref="OrphanWait"/>; else
    /// null. Off the UI thread; never throws.</summary>
    private TermSessionRecord? FindOrphan(string id)
    {
        var until = DateTime.UtcNow + OrphanWait;
        while (true)
        {
            try { if (Lookup(id) is { } found) return found; }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Looking for TermHost session {Id:l} failed; contained", id); return null; }
            if (DateTime.UtcNow >= until) return null;
            Thread.Sleep(100);
        }
    }

    /// <summary>For <see cref="OrphanWatch"/> after a failed launch fell back to an in-process CLI: a host that registers under
    /// its id after all is ended, so the CLI never runs twice (M.ORCH-T971). Off the UI thread; never throws.</summary>
    private void WatchForOrphan(string id)
    {
        var until = DateTime.UtcNow + OrphanWatch;
        while (DateTime.UtcNow < until)
        {
            try
            {
                if (Lookup(id) is { } orphan)
                {
                    EndOrphan(orphan);
                    return;
                }
            }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Watching for an orphaned TermHost {Id:l} failed; contained", id); return; }
            Thread.Sleep(500);
        }
    }

    private void EndOrphan(TermSessionRecord orphan)
    {
        OrchestratorLog.For("Terminals").Warning("TermHost {Id:l} (pid {Pid}) started after its launch failed and its tab ran the CLI in-process; ending it", orphan.Id, orphan.HostPid);
        try { KillOrphan(orphan); }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Ending the orphaned TermHost {Id:l} failed; contained", orphan.Id); }
    }

    /// <summary>A tab's hosted session became known (the restore file records it, M.ORCH-T928).</summary>
    public event Action? Changed;

    /// <summary>On dashboard start: a tab for every live hosted session no tab shows yet, on its person's page (by its login or
    /// config dir), and tab files of sessions that are gone deleted. The registry is read off the UI thread. Never throws.</summary>
    public async Task ReattachAsync()
    {
        try
        {
            var sessions = await Task.Run(() =>
            {
                var live = TermSessions.Enumerate();
                TermPaneFile.Prune(live.Select(s => s.Id));
                return live.Select(s => (Session: s, Request: TermPaneFile.Read(s.Id))).ToList();
            });
            foreach (var (session, request) in sessions) Reattach(session, request);
            ReadBroadcast();
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Reattaching the hosted CLIs failed; contained"); }
    }

    /// <summary>
    /// The safety net under the <c>term-session</c> kind (M.ORCH-T1001): the bus keeps no copy of it, so a host announced while
    /// the daemon restarted (or every inbox listener was busy) never reached this dashboard. Run every minute or so: a tab for
    /// every live hosted session no tab shows yet, as at start, but no tab file is pruned (a host this dashboard is starting may
    /// not have registered yet) and a session whose tab was closed here lately is left alone while its host goes. Never throws.
    /// </summary>
    public async Task ResyncAsync()
    {
        try
        {
            // The tabs read here, on the UI thread; the registry off it.
            var shown = Panes.Select(p => p.TermId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var live = await Task.Run(() => TermSessions.Enumerate()
                .Where(s => !shown.Contains(s.Id))
                .Select(s => (Session: s, Request: TermPaneFile.Read(s.Id))).ToList());
            var now = DateTime.UtcNow;
            foreach (var (session, request) in live)
            {
                lock (closedLately)
                    if (closedLately.TryGetValue(session.Id, out var closed) && now - closed < ClosedHoldOff) continue;
                if (Reattach(session, request) is not null) Changed?.Invoke();
            }
            lock (closedLately)
                foreach (var id in closedLately.Where(c => now - c.Value >= ClosedHoldOff).Select(c => c.Key).ToList()) closedLately.Remove(id);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Re-reading the hosted CLIs failed; contained"); }
    }

    /// <summary>How long a hosted session whose tab was closed here isn't given a tab back by <see cref="ResyncAsync"/>.</summary>
    private static readonly TimeSpan ClosedHoldOff = TimeSpan.FromMinutes(2);

    /// <summary>How long an ended tab stays, for whoever closes it by hand to still see its last lines, before
    /// <see cref="PruneEnded"/> closes it unasked (M.ORCH-T1177): without this, a member who stops coming back to the
    /// dashboard (on leave, between projects) never closes theirs, and every CLI that ends on their page piles up a tab,
    /// forever, for no one to see.</summary>
    /// <para>An ended tab still holds its native terminal renderer (~50 MB), so it's short (M.ORCH-T1599): the Vault's
    /// EndedTabMinutes, set by the root tab each refresh.</para>
    internal TimeSpan EndedLifetime { get; set; } = TimeSpan.FromMinutes(Settings.OrchestratorSettings.DefaultEndedTabMinutes);

    /// <summary>The same for an ended Launcher menu tab, which has nothing to read: the Vault's EndedLauncherTabMinutes (0, at once).</summary>
    internal TimeSpan EndedMenuLifetime { get; set; } = TimeSpan.Zero;

    /// <summary>Closes every tab that's sat <see cref="Ended"/> past its lifetime (<see cref="EndedLifetime"/>, or
    /// <see cref="EndedMenuLifetime"/> for a Launcher's), as <see cref="Close"/> would by hand (M.ORCH-T1177). Run each
    /// refresh, from <see cref="Update"/>; never throws.</summary>
    internal void PruneEnded(DateTime nowUtc)
    {
        // A parked tab (M.ORCH-T2073) is ended on purpose and kept: it resumes when shown, never pruned as long-ended.
        foreach (var pane in Panes.Where(p => p.Ended && !p.Parked && p.EndedAtUtc is { } at && nowUtc - at >= (p.Request.IsMenu ? EndedMenuLifetime : EndedLifetime)).ToList())
        {
            try { Close(pane); }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Pruning {Title:l}'s long-ended tab failed; contained", pane.Title); }
        }
    }

    private readonly Dictionary<string, DateTime> closedLately = new(StringComparer.OrdinalIgnoreCase);

    private bool ClosedLately(string id)
    {
        lock (closedLately) return closedLately.TryGetValue(id, out var closed) && DateTime.UtcNow - closed < ClosedHoldOff;
    }

    /// <summary>A tab's close couldn't end its CLI (M.ORCH-T1034): the tab stays, with why.</summary>
    public event Action<TerminalPaneViewModel, string>? CloseFailed;

    /// <summary>A tab attached to <paramref name="session"/>, unless one shows it already or this dashboard is starting it;
    /// <paramref name="request"/> is its tab file's, else one built from the record. Returns the tab, or null.</summary>
    internal TerminalPaneViewModel? Reattach(TermSessionRecord session, PaneRequest? request = null)
    {
        try
        {
            bool orphan;
            lock (launching)
            {
                if (launching.Contains(session.Id)) return null;
                orphan = abandoned.Contains(session.Id);
            }
            if (orphan)
            {
                // Its tab runs the CLI in this process since its launch failed (M.ORCH-T971): this host would be a second copy.
                EndOrphan(session);
                return null;
            }
            if (Panes.Any(p => string.Equals(p.TermId, session.Id, StringComparison.OrdinalIgnoreCase))) return null;
            if (request is { Undocked: true }) return null;
            request ??= TermPaneFile.FromRecord(session);
            // One started elsewhere (the Launcher) with no recorded position yet is placed by the mesh-wide rule (M.ORCH-T2802).
            if (request.Order is null && !request.IsMenu)
                request = request with { Order = StampAt(request.Login, new TabOrder.Place(request.Login, session.StartedUtc, TeamWall.KeyOf(HereGateway(), session.Id), request.Repo)) };
            var pane = new TerminalPaneViewModel(request, session);
            Panes.Add(pane);
            OrchestratorLog.For("Terminals").Information("Reattached {Title:l} to its TermHost {Id:l} (pid {Pid})", request.Title, session.Id, session.HostPid);
            return pane;
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Reattaching TermHost session {Id:l} failed; contained", session.Id);
            return null;
        }
    }

    /// <summary>A <c>term-session</c> bus message (UI thread): a session started elsewhere (the Launcher, M.LNCH-T82) gets a tab;
    /// one whose CLI exited, or whose host ended, is marked ended. Never throws.</summary>
    public void OnTermSession(TermSessionEvent message)
    {
        using var stall = MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("a hosted-session message");
        try
        {
            var pane = Panes.FirstOrDefault(p => string.Equals(p.TermId, message.Id, StringComparison.OrdinalIgnoreCase));
            switch (message.Event)
            {
                case TermSessionEvents.Started when pane is null:
                    // A host whose tab was closed here lately is going (M.ORCH-T1034): no tab back for it, as in ResyncAsync.
                    if (ClosedLately(message.Id)) break;
                    var record = TermSessions.Get(message.Id) ?? message.ToRecord();
                    Reattach(record, TermPaneFile.Read(record.Id, PaneDirectory));
                    break;
                case TermSessionEvents.Started when pane is { Ended: true, IsHosted: true, KillRequested: false }:
                    // Its host registered after the tab gave up on it (M.ORCH-T972): the tab comes back to life.
                    pane.Revive(TermSessions.Get(message.Id) ?? message.ToRecord());
                    break;
                case TermSessionEvents.Changed when pane is not null && message.Exited:
                case TermSessionEvents.Ended when pane is not null:
                    pane.Ended = true;
                    break;
                case TermSessionEvents.Undock when pane is not null:
                    Drop(pane);
                    break;
            }
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Handling a term-session message failed; contained"); }
    }

    /// <summary>Undock (M.ORCH-T1448): marks <paramref name="pane"/>'s session undocked and drops its tab, leaving its TermHost and
    /// CLI running headless. False for a tab that isn't hosted, or whose mark couldn't be written (the tab stays).</summary>
    public bool Undock(TerminalPaneViewModel pane)
    {
        if (pane.Session is not { } session || !TermPaneFile.SetUndocked(session, undocked: true, PaneDirectory)) return false;
        Drop(pane);
        return true;
    }

    /// <summary>Dock (M.ORCH-T1448): clears <paramref name="session"/>'s undocked mark and gives it its tab back, the same reattach
    /// a restart uses.</summary>
    public TerminalPaneViewModel? Dock(TermSessionRecord session)
    {
        if (!TermPaneFile.SetUndocked(session, undocked: false, PaneDirectory)) return null;
        var pane = Reattach(session, TermPaneFile.Read(session.Id, PaneDirectory));
        if (pane is not null) Changed?.Invoke();
        return pane;
    }

    /// <summary>The live hosted sessions marked undocked, with their tab's title. Reads files.</summary>
    public static IReadOnlyList<(TermSessionRecord Session, string Title)> UndockedSessions() =>
        TermSessions.Enumerate()
            .Select(s => (Session: s, Request: TermPaneFile.Read(s.Id)))
            .Where(x => x.Request is { Undocked: true })
            .Select(x => (x.Session, x.Request!.Title))
            .ToList();

    /// <summary>Takes <paramref name="pane"/>'s tab away without ending its CLI (its relay to the host is let go).</summary>
    private void Drop(TerminalPaneViewModel pane)
    {
        if (SelectedPane == pane) SelectedPane = null;
        Panes.Remove(pane);
        pane.DisposeControl();
        OrchestratorLog.For("Terminals").Information("Undocked {Title:l} ({Id:l}); its CLI runs on headless", pane.Title, pane.TermId);
        Changed?.Invoke();
    }

    /// <summary>Where the hosted sessions' tab files are (<see cref="TermPaneFile"/>); tests use their own.</summary>
    internal string? PaneDirectory { get; init; }

    /// <summary>How often a workspace CLI tab is named for its work (M.ORCH-T1817,
    /// <see cref="OrchestratorSettings.AutoTabNameMinutes"/>); zero never names one.</summary>
    internal TimeSpan AutoNameEvery { get; set; } = TimeSpan.FromMinutes(MindAttic.Orchestrator.Settings.OrchestratorSettings.DefaultAutoTabNameMinutes);

    /// <summary>The longest auto-given name (<see cref="OrchestratorSettings.AutoTabNameMaxChars"/>).</summary>
    internal int AutoNameMaxChars { get; set; } = (int)MindAttic.Orchestrator.Settings.OrchestratorSettings.DefaultAutoTabNameMaxChars;

    /// <summary>The workspace's root folder: a CLI running in it, not in a repo, is a workspace tab (<see cref="AutoTabName"/>),
    /// read by <see cref="ConsiderAutoName"/> to decide whether a pane is eligible for an auto-given name (M.ORCH-T1817).</summary>
    internal string? WorkspaceRoot
    {
        get => workspaceRoot;
        set => workspaceRoot = value;
    }
    private string? workspaceRoot;

    /// <summary>A ticket's friendly name by its ID, null when it has none; null here has names fall back to the ID.</summary>
    internal Func<string, string?>? TicketName { get; set; }

    /// <summary>
    /// Names <paramref name="pane"/> for what its CLI is doing when it is due (M.ORCH-T1817): a workspace tab nobody renamed
    /// by hand (<see cref="AutoTabName.IsEligible"/>), first considered <see cref="AutoNameEvery"/> after it was first seen
    /// and again that often. Only a CLI that is working, or worked since the last pass, is renamed; an idle one keeps its
    /// name. The name is kept the way a rename by hand is (<see cref="Rename"/>), marked as the dashboard's own.
    /// </summary>
    internal void ConsiderAutoName(TerminalPaneViewModel pane, AgentBoardRow? row, DateTime nowUtc)
    {
        if (AutoNameEvery <= TimeSpan.Zero || !AutoTabName.IsEligible(pane.Request, WorkspaceRoot)) return;
        if (pane.AutoNameDueUtc is not { } due)
        {
            pane.AutoNameDueUtc = nowUtc + AutoNameEvery;
            return;
        }
        if (nowUtc < due) return;
        pane.AutoNameDueUtc = nowUtc + AutoNameEvery;
        if (row is null || !(row.IsBusy || nowUtc - row.LastActivityUtc <= AutoNameEvery)) return;
        string? ticketName = null;
        if (row.TicketId is { Length: > 0 } ticket)
        {
            try { ticketName = TicketName?.Invoke(ticket); }
            catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or System.Data.Common.DbException) { }
        }
        if (AutoTabName.NameFor(row.TicketId, ticketName, row.Doing, AutoNameMaxChars) is not { } name || name == pane.Name) return;
        var was = pane.Name;
        if (Rename(pane, name, auto: true))
            OrchestratorLog.For("Terminals").Information("Named the workspace tab {Was:l} {Name:l} for its work ({Id:l})", was, name, pane.TermId ?? "in-process");
    }

    /// <summary>Renames <paramref name="pane"/> in place (M.ORCH-T1432, <see cref="TerminalPaneViewModel.Rename"/>) and keeps the
    /// name by its identity: a hosted tab's <see cref="TermPaneFile"/> under its TermHost session id, which reattach, a pop-out
    /// window and a restarted dashboard all read, and the session-restore file (<see cref="Changed"/>). False when the name
    /// didn't change (blank, or the same). Never throws.</summary>
    public bool Rename(TerminalPaneViewModel pane, string? text, bool auto = false)
    {
        try
        {
            if (!pane.Rename(text, auto)) return false;
            if (pane.TermId is { Length: > 0 } id && !TermPaneFile.Write(id, pane.Request, PaneDirectory))
                OrchestratorLog.For("Terminals").Warning("Couldn't save {Title:l}'s new name to its tab file {Id:l}", pane.Title, id);
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Renaming {Title:l} failed; contained", pane.Title); return false; }
    }

    /// <summary>Change Color on <paramref name="pane"/> (M.ORCH-T1594, <see cref="TerminalPaneViewModel.Recolor"/>): kept by its
    /// identity as <see cref="Rename"/> keeps a name, in its <see cref="TermPaneFile"/> and the session-restore file
    /// (<see cref="Changed"/>). False when the colour didn't change. Never throws.</summary>
    public bool Recolor(TerminalPaneViewModel pane, string? color)
    {
        try
        {
            if (!pane.Recolor(color)) return false;
            if (pane.TermId is { Length: > 0 } id && !TermPaneFile.Write(id, pane.Request, PaneDirectory))
                OrchestratorLog.For("Terminals").Warning("Couldn't save {Title:l}'s new colour to its tab file {Id:l}", pane.Title, id);
            Changed?.Invoke();
            Recolored?.Invoke();
            return true;
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Recolouring {Title:l} failed; contained", pane.Title); return false; }
    }

    /// <summary>Raised when a tab's colour changed (Change Color, M.ORCH-T1594), so the Task List rows drawn in it follow at once.</summary>
    public event Action? Recolored;

    /// <summary>Its login's look as it is now, for a tab's request (M.ORCH-T1440); null leaves the tab as it is. Reads files, so
    /// <see cref="RefreshLooksAsync"/> calls it off the UI thread. Tests replace it.</summary>
    internal Func<PaneRequest, LoginLook?> LookOf { get; init; } = request => request.CurrentLook();

    private bool refreshingLooks;

    /// <summary>Each refresh (M.ORCH-T1440): every open tab takes its login's name and Prefix as they are now, the looks read off
    /// the UI thread, so a rename in User Settings reaches the CLIs already open (their tab title and tooltip, the tab file a
    /// reattach or pop-out window reads, the session-restore file) without reopening one. Never throws.</summary>
    public async Task RefreshLooksAsync()
    {
        if (refreshingLooks || Panes.Count == 0) return;
        refreshingLooks = true;
        try
        {
            var panes = Panes.ToList();
            var requests = panes.Select(p => p.Request).ToList();
            var looks = await Task.Run(() => requests.Select(SafeLookOf).ToList());
            ApplyLooks(panes, looks);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Refreshing the tabs' login looks failed; contained"); }
        finally { refreshingLooks = false; }
    }

    /// <summary><see cref="RefreshLooksAsync"/> on the calling thread: returns how many tabs changed.</summary>
    internal int RefreshLooks()
    {
        var panes = Panes.ToList();
        return ApplyLooks(panes, panes.Select(p => SafeLookOf(p.Request)).ToList());
    }

    private LoginLook? SafeLookOf(PaneRequest request)
    {
        try { return LookOf(request); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Gives each of <paramref name="panes"/> still open its look (<see cref="TerminalPaneViewModel.ApplyLook"/>), and
    /// keeps each one that changed by its identity as <see cref="Rename"/> does: its <see cref="TermPaneFile"/>, then the
    /// session-restore file once (<see cref="Changed"/>).</summary>
    private int ApplyLooks(IReadOnlyList<TerminalPaneViewModel> panes, IReadOnlyList<LoginLook?> looks)
    {
        var changed = 0;
        for (var i = 0; i < panes.Count && i < looks.Count; i++)
        {
            var pane = panes[i];
            if (!Panes.Contains(pane) || !pane.ApplyLook(looks[i])) continue;
            changed++;
            if (pane.TermId is { Length: > 0 } id && !TermPaneFile.Write(id, pane.Request, PaneDirectory))
                OrchestratorLog.For("Terminals").Warning("Couldn't save {Title:l}'s login look to its tab file {Id:l}", pane.Title, id);
        }
        if (changed > 0) { Changed?.Invoke(); Recolored?.Invoke(); }
        return changed;
    }

    /// <summary>Gives every pane in <paramref name="ordered"/> a fresh, rising position stamp, in that order
    /// (M.ORCH-T1526, applying a tab-strip drag: <see cref="PersonTerminalsViewModel.Reorder"/>), and keeps
    /// each by its identity like <see cref="Rename"/> does: its <see cref="TermPaneFile"/>, then the
    /// session-restore file once (<see cref="Changed"/>). A full re-stamp of the whole strip rather than just
    /// the moved tabs, since ticks never run out and this is a rare, explicit user action - simpler than
    /// renumbering only what strictly needs it.</summary>
    internal void Restamp(IEnumerable<TerminalPaneViewModel> ordered)
    {
        foreach (var pane in ordered)
        {
            pane.SetOrder(Interlocked.Increment(ref nextOrder));
            if (pane.TermId is { Length: > 0 } id && !TermPaneFile.Write(id, pane.Request, PaneDirectory))
                OrchestratorLog.For("Terminals").Warning("Couldn't save {Title:l}'s new position to its tab file {Id:l}", pane.Title, id);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Parks <paramref name="pane"/> (M.ORCH-T2073, part of M.ORCH-T1739): its claude process (its TermHost and everything under
    /// it) is closed, freeing its memory, and its tab stays as a stub that resumes the conversation when shown
    /// (<see cref="Resume"/>). Whether it is safe to park is <see cref="ParkCheck"/>'s call, made before this; this only refuses a
    /// tab that couldn't come back: a Launcher menu, one not in a TermHost, one whose Claude session isn't known or whose
    /// command can't be resumed. Returns why it wasn't parked, or null. On the UI thread; never throws.
    /// </summary>
    internal string? Park(TerminalPaneViewModel pane)
    {
        try
        {
            if (!Panes.Contains(pane)) return "its tab isn't open";
            if (pane.Parked) return "it is parked already";
            if (pane.Ended) return "its CLI has ended";
            if (pane.Request.IsMenu) return "it is a Launcher menu";
            if (!pane.IsHosted || pane.Session is null) return "it doesn't run in a TermHost";
            if (pane.SessionId is not { Length: > 0 } session) return "its Claude session isn't known yet";
            if (!SessionRestoreStore.Resumes(ParkedTab(pane, session))) return "its command can't be resumed with --resume";
            if (!pane.Kill()) return "its CLI couldn't be ended (its host may run elevated)";
            // Its host is gone on purpose: a late term-session for it never adds the tab again.
            if (pane.TermId is { Length: > 0 } termId) lock (closedLately) closedLately[termId] = DateTime.UtcNow;
            pane.MarkParked(session);
            OrchestratorLog.For("Terminals").Information("{Title:l}: parked (its CLI closed; session {Session:l} resumes when its tab is shown)", pane.Title, session);
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Parking {Title:l} failed; contained", pane.Title);
            return ex.Message;
        }
    }

    /// <summary>
    /// A parked tab resumed in place (M.ORCH-T2073): its own request reopened as a restore would
    /// (<see cref="SessionRestoreStore.ReopenRequest"/>: <c>--resume &lt;session&gt;</c>, on the login it was on last, its first
    /// <c>--prompt</c> dropped), started in a fresh TermHost the tab attaches to. Its place in its login's list, its name and
    /// colour are kept. Returns why it wasn't resumed, or null. On the UI thread; never throws.
    /// </summary>
    internal string? Resume(TerminalPaneViewModel pane)
    {
        try
        {
            if (!Panes.Contains(pane)) return "its tab isn't open";
            if (!pane.Parked || pane.ParkedSession is not { Length: > 0 } session) return "it isn't parked";
            var hosted = false;
            try { hosted = UseTermHost && HostAvailable(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Terminals").Error(ex, "Looking for TermHost failed"); }
            if (!hosted) return "TermHost isn't installed, so it can't be resumed in its tab";
            var dirs = new AccountDirs();
            string ConfigDirOf(string? login) => login is null ? Setup.AgentGate.ClaudeDir : dirs.For(login).Directory;
            var request = SessionRestoreStore.ReopenRequest(ParkedTab(pane, session), ConfigDirOf, LoginLook.ForConfigDir);
            if (request.Problem() is { } problem) return problem;
            OrchestratorLog.For("Terminals").Information("{Title:l}: resuming its parked session {Session:l}", pane.Title, session);
            pane.Unpark(request);
            _ = StartHostedAsync(pane);
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Resuming {Title:l} failed; contained", pane.Title);
            return ex.Message;
        }
    }

    private static RestoreTab ParkedTab(TerminalPaneViewModel pane, string session) =>
        new() { Request = pane.Request, SessionId = session, Login = pane.Login };

    /// <summary>Closes <paramref name="pane"/>, ending its CLI (a hosted one's TermHost is killed).</summary>
    public void Close(TerminalPaneViewModel pane)
    {
        // Deselected first, then removed: a still-selected item removed from a TabControl-bound collection crashes WPF
        // (M.ORCH-T859). Its teardown is contained so one bad CLI can never take the dashboard (and every terminal) down.
        try
        {
            // Its host still runs and couldn't be killed (M.ORCH-T1034): the tab stays, so it isn't re-added later as a stranger.
            if (!pane.Kill())
            {
                CloseFailed?.Invoke(pane, $"{pane.Title}'s CLI couldn't be ended (its host may run elevated); its tab stays open.");
                return;
            }
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Closing a terminal failed; removing its tab anyway"); }
        if (pane.TermId is { Length: > 0 } termId) lock (closedLately) closedLately[termId] = DateTime.UtcNow;
        if (SelectedPane == pane) SelectedPane = null;
        Panes.Remove(pane);
        // The tab is out of the host grid now: release the terminal's HwndHost, its pipe or ConPTY and its screen buffer,
        // which otherwise stay alive for the rest of the dashboard's run (M.ORCH-T869).
        pane.DisposeControl();
    }

    /// <summary>The live terminal running Launcher host <paramref name="hostPid"/>; null when none does.</summary>
    public TerminalPaneViewModel? Find(int hostPid) => Panes.FirstOrDefault(p => p.HostPid == hostPid && !p.Ended);

    /// <summary>
    /// A CLI's status change pushed on the stream (M.ORCH-T1997, the context gate's <c>agent-state</c>, M.ORCH-T1996), on the UI
    /// thread: that one session's <c>.state.json</c> is read again (off the UI thread) and laid over the badge of every live pane
    /// on it at once, so it doesn't wait for the next status read; the notice's own hint stands in when the file can't be read.
    /// The timed status read is left as the fallback for while the stream is down.
    /// </summary>
    internal async Task ApplyAgentStateAsync(Status.AgentStateNotice notice, Func<string, DateTime, (bool Busy, bool Asking, string? AskingText)?>? read = null)
    {
        if (notice.Session is not { Length: > 0 } session || !Panes.Any(p => !p.Ended && p.SessionId == session)) return;
        var at = DateTime.UtcNow;
        read ??= (s, now) => new ContextCycler().ReadTurn(s, now);
        var turn = await Task.Run(() => read(session, at));
        if (PushedStateOf(notice, turn, at) is not { } state) return;
        foreach (var pane in Panes.Where(p => !p.Ended && p.SessionId == session).ToList()) pane.ApplyPushedState(state);
    }

    /// <summary>Where this machine's own CLIs' badges are published for its gateway to list (M.ORCH-T2816, <see cref="Term.TermActivity"/>):
    /// the dashboard sets it; null (a test's) publishes nothing.</summary>
    internal string? ActivityPath { get; set; }

    private string? publishedActivity;
    private DateTime publishedActivityUtc;
    private System.Windows.Threading.DispatcherTimer? publishTimer;

    /// <summary>Publishes the badges a moment after any of them changes, so a burst of changes is one write.</summary>
    internal void SchedulePublishActivity()
    {
        if (ActivityPath is null) return;
        if (publishTimer is null)
        {
            publishTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            publishTimer.Tick += (_, _) => { publishTimer.Stop(); PublishActivity(DateTime.UtcNow); };
        }
        if (!publishTimer.IsEnabled) publishTimer.Start();
    }

    /// <summary>Writes every live hosted CLI's badge (<see cref="TerminalPaneViewModel.PublishedActivity"/>) by its TermHost session
    /// id: when they changed, and at least every third of <see cref="Term.TermActivity.FreshFor"/> so the gateway keeps believing them.</summary>
    internal void PublishActivity(DateTime nowUtc)
    {
        if (ActivityPath is not { } path) return;
        var map = new SortedDictionary<string, Term.TermActivityEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var pane in Panes)
            if (pane.TermId is { Length: > 0 } id && pane.PublishedActivity is { } entry) map[id] = entry;
        var text = string.Join(";", map.Select(e => $"{e.Key}={e.Value.ChangeKey}"));
        if (text == publishedActivity && nowUtc - publishedActivityUtc < Term.TermActivity.FreshFor / 3) return;
        if (!Term.TermActivity.Write(map, path)) return;
        publishedActivity = text;
        publishedActivityUtc = nowUtc;
    }

    /// <summary>What a pushed notice says its session is now: the re-read <paramref name="turn"/>, or, when there was none, the
    /// notice's hint ("working", "idle", "asking"); null when neither says anything.</summary>
    internal static TerminalPaneViewModel.PushedState? PushedStateOf(Status.AgentStateNotice notice, (bool Busy, bool Asking, string? AskingText)? turn, DateTime atUtc)
    {
        if (turn is { } t) return new(notice.Session, atUtc, t.Busy, t.Asking, notice.Subagents, notice.Agent, t.Asking ? t.AskingText : null);
        return notice.State switch
        {
            "working" => new(notice.Session, atUtc, true, false, notice.Subagents, notice.Agent),
            "idle" => new(notice.Session, atUtc, false, false, notice.Subagents, notice.Agent),
            "asking" => new(notice.Session, atUtc, true, true, notice.Subagents, notice.Agent),
            _ => null,
        };
    }

    /// <summary>At each refresh: an ended tab sat past <see cref="EndedLifetime"/> is pruned (M.ORCH-T1177); a terminal whose
    /// CLI has exited is marked ended; a live one learns its Launcher host, and follows its CLI to the login it runs on
    /// now.</summary>
    public void Update(Snapshot? snapshot)
    {
        if (Panes.Count == 0) return;
        using var stall = MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("a refresh: updating the CLI tabs");
        PruneEnded(DateTime.UtcNow);
        if (Panes.Count == 0) return;
        ReadBroadcast();
        var hosts =snapshot?.Repos.SelectMany(r => r.Hosts).ToList() ?? [];
        var moved = false;
        var learned = false;
        // The process tree a refresh read off the UI thread (M.ORCH-T1738), when it did: a Launcher menu pane never finds a
        // host, so some pane asks for it at every refresh, and reading it here cost 100-300ms under memory pressure.
        // Without one, the last one read stands in, and with none at all the tree is never read here (M.ORCH-T2196): a pane it
        // doesn't answer for learns its host at the next refresh that read one.
        if (ParentsRead is { } fresh) lastParents = fresh;
        var parents = lastParents;
        ParentsRead = null;
        foreach (var pane in Panes.Where(p => !p.Ended).ToList())
        {
            if (pane.HasExited)
            {
                pane.Ended = true;
                continue;
            }
            if (snapshot is null || pane.RootPid is not { } root) continue;
            pane.HostPid ??= HostOf(root, hosts, parents);
            var session = SessionOf(pane, root, snapshot, parents);
            if (session is { Length: > 0 } && !string.Equals(session, pane.SessionId, StringComparison.Ordinal))
            {
                // The session its CLI is in now (a /clear starts a new one): what a restore resumes it on (M.ORCH-T862).
                pane.SessionId = session;
                learned = true;
                SyncQueues();
            }
            // This one CLI's own status badge (M.ORCH-T1272), from the same agent row its session matches: this tick's freshly
            // resolved session, or, when SessionOf missed this tick (a transient process-tree read failure, or the context
            // gate's agent rows not caught up yet), the pane's own already-known one (bughunt 2026-11-02, M.ORCH-T1407) -- so a
            // momentary miss doesn't blank an already-known CLI's badge back to "unknown" every time SessionOf has a bad tick.
            var badgeSession = BadgeSessionOf(session, pane.SessionId);
            var agent = badgeSession is { Length: > 0 } ? snapshot.Agents.FirstOrDefault(a => a.SessionId == badgeSession) : null;
            pane.ApplyAgentStatus(agent, snapshot.TakenUtc);
            ConsiderAutoName(pane, agent, DateTime.UtcNow);
            if (pane.HostPid is not { } || session is not { Length: > 0 }) continue;
            // Its person is the login its CLI is on now: moved to another, it moves to that one's page.
            // A session the snapshot knows no login folder for (its hook hasn't written config_dir yet) keeps the folder it was
            // started with (M.ORCH-T1949): reading that as "the global login" dropped a per-CLI login's CLIs under the global
            // person's node.
            var login = LoginScope.LoginOf(snapshot, session) ?? pane.Request.Login;
            if (!string.Equals(login, pane.Login, StringComparison.OrdinalIgnoreCase))
            {
                pane.Login = login;
                moved = true;
            }
        }
        if (WorkingSetsRead is { } sets)
        {
            WorkingSetsRead = null;
            foreach (var pane in Panes.Where(p => !p.Ended)) pane.ApplyWorkingSets(sets);
        }
        trackedPids = Panes.Where(p => !p.Ended).SelectMany(p => new[] { p.HostPid, p.StatusRow?.CliPid })
            .OfType<int>().Distinct().ToArray();
        PublishActivity(DateTime.UtcNow);
        if (moved) LoginsChanged?.Invoke();
        if (learned) SessionsLearned?.Invoke();
    }

    /// <summary>The process tree, read off the UI thread for the next <see cref="Update"/>; null has it read there, when needed.</summary>
    internal volatile IReadOnlyDictionary<int, int>? ParentsRead;

    /// <summary>The tabs' Launcher and claude.exe working sets in MB, sampled off the UI thread for the next <see cref="Update"/>
    /// (M.ORCH-T2198): their callouts show them without reading a process on the UI thread.</summary>
    internal volatile IReadOnlyDictionary<int, double>? WorkingSetsRead;

    // The Launcher and claude.exe pids the tabs knew at the last Update: whose working sets the next refresh samples.
    private volatile int[] trackedPids = [];

    /// <summary>The working set in MB of each pid the tabs knew at the last <see cref="Update"/>, skipping one that can't be
    /// read. Off the UI thread.</summary>
    internal IReadOnlyDictionary<int, double> ReadWorkingSets()
    {
        var sets = new Dictionary<int, double>();
        foreach (var pid in trackedPids)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); sets[pid] = p.WorkingSet64 / (1024.0 * 1024); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return sets;
    }

    // The last process tree a refresh read off the UI thread, for an Update that came without one.
    private IReadOnlyDictionary<int, int>? lastParents;

    /// <summary>The Launcher host that is the pane's own process or runs under it, by the process tree read off the UI thread
    /// (M.ORCH-T1735, M.ORCH-T2196); null with none read yet.</summary>
    private static int? HostOf(int root, List<HostSession> hosts, IReadOnlyDictionary<int, int>? parents)
    {
        if (hosts.Count == 0) return null;
        if (hosts.FirstOrDefault(h => h.ProcessId == root) is { } own) return own.ProcessId;
        if (parents is null) return null;
        return hosts.FirstOrDefault(h => ProcessTree.IsAncestor(root, h.ProcessId, parents))?.ProcessId;
    }

    /// <summary>A pane's CLI's session was learned or changed (M.ORCH-T862): the session-restore file is rewritten.</summary>
    public event Action? SessionsLearned;

    /// <summary>Which session a pane's status badge is matched against this tick (M.ORCH-T1407): <paramref name="freshSession"/>
    /// (this tick's <see cref="SessionOf"/>) when it found one, else <paramref name="knownSessionId"/> (the pane's own
    /// <see cref="TerminalPaneViewModel.SessionId"/>, already learned and never cleared once seen) -- so a tick where
    /// <see cref="SessionOf"/> misses (a transient process-tree read failure, or the context gate's agent rows not caught up
    /// yet) doesn't blank an already-known CLI's badge back to "unknown".</summary>
    internal static string? BadgeSessionOf(string? freshSession, string? knownSessionId) =>
        freshSession is { Length: > 0 } ? freshSession : knownSessionId;

    /// <summary>The Claude session <paramref name="pane"/>'s CLI is in: the agent its Launcher host runs, else the one whose
    /// claude.exe (the pid the context gate recorded in session-context) runs under the pane's own process. Null for a
    /// Launcher menu pane, and while none is seen. The process tree is the one read off the UI thread, used only when a host doesn't
    /// answer; with none read, only a CLI that is the pane's own process is found.</summary>
    private static string? SessionOf(TerminalPaneViewModel pane, int root, Snapshot snapshot, IReadOnlyDictionary<int, int>? parents)
    {
        if (pane.Request.IsMenu) return null;
        if (pane.HostPid is { } host && snapshot.Agents.FirstOrDefault(a => a.Host?.ProcessId == host) is { SessionId: { Length: > 0 } byHost })
            return byHost;
        return snapshot.Agents.FirstOrDefault(a => a.CliPid is { } cli
            && (cli == root || parents is not null && ProcessTree.IsAncestor(root, cli, parents)))?.SessionId;
    }
}

/// <summary>
/// One person's Terminals panel (M.ORCH-T810), between their Current work and their Tickets: the terminals of the shared
/// <see cref="TerminalsViewModel"/> whose CLI runs on this login, one tab each, and the one last chosen here.
/// </summary>
public sealed class PersonTerminalsViewModel : ObservableObject
{
    private readonly TerminalsViewModel all;
    private TerminalPaneViewModel? selected;

    /// <summary>One person's panel over <paramref name="all"/>: the terminals whose CLI runs on their login.</summary>
    public PersonTerminalsViewModel(TerminalsViewModel all)
    {
        this.all = all;
        Panes.CollectionChanged += (_, e) =>
        {
            // A pane leaving keeps whatever IsLastOfPerson it last had (the loop below only ever touches what's still in
            // Panes): cleared explicitly here, or the one that happened to be last when it left shows a stale elbow forever,
            // even once it's the sole survivor of a run of removals that empties the list (M.ORCH-T1865).
            if (e.OldItems is not null)
                foreach (TerminalPaneViewModel gone in e.OldItems) gone.IsLastOfPerson = false;
            RefreshLast();
        };
    }

    /// <summary>Re-stamps IsLastOfPerson on every pane here. Also run once every login has been synced: a pane regrouped
    /// from one login to another (M.ORCH-T1949) is inserted into its new login, which may be synced before the old one's
    /// removal clears the flag, and that clear would otherwise leave the new login's last row drawn as a tee (M.ORCH-T1955).</summary>
    internal void RefreshLast()
    {
        for (var i = 0; i < Panes.Count; i++) Panes[i].IsLastOfPerson = i == Panes.Count - 1;
    }

    /// <summary>This person's terminals, in the order they opened; also the CLI tab strip's own items in both layout modes
    /// (M.ORCH-T2238: the strip no longer pins a pseudo "Usage" item ahead of them - there's no per-login home page left to
    /// select into, so a pane is all there ever is to choose).</summary>
    public ObservableCollection<TerminalPaneViewModel> Panes { get; } = [];

    /// <summary>The terminal this person's panel shows.</summary>
    public TerminalPaneViewModel? SelectedPane
    {
        get => selected;
        // Ctrl+click on the selected tab deselects it, writing null: it stays on the one it was, and the strip is told so
        // (M.ORCH-T1024), after the binding's own write is done (a change raised during it is ignored), or it shows none chosen.
        set
        {
            if (value is null && Panes.Count > 0)
            {
                if (selected is not null && Panes.Contains(selected)) SynchronizationContext.Current?.Post(_ => Raise(nameof(SelectedPane)), null);
                return;
            }
            if (value is not null && !Panes.Contains(value)) return;
            if (!Set(ref selected, value)) return;
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>This person has a terminal open: the panel shows its tabs.</summary>
    public bool HasPanes => Panes.Count > 0;

    /// <summary>Whether the terminal area shows the chosen CLI's terminal: a real pane is open.</summary>
    public bool ShowsTerminal => HasPanes;

    /// <summary>How many terminals this person has open, in words.</summary>
    public string Summary => Panes.Count switch { 0 => "", 1 => "1 open", var n => $"{n} open" };

    /// <summary>Raised when this person's chosen terminal changes, so the window shows it.</summary>
    internal event Action? SelectionChanged;

    /// <summary>The shared <see cref="TerminalsViewModel.CloseCommand"/>.</summary>
    public ICommand CloseCommand => all.CloseCommand;

    private ICommand? nextCommand, previousCommand;

    /// <summary>Ctrl+Left and Ctrl+Right (M.ORCH-T824): the next and the previous CLI tab of this person's, cycling, so
    /// switching works even while a terminal holds keyboard focus (plain Left/Right there move the CLI's own cursor).</summary>
    public ICommand NextCommand => nextCommand ??= new RelayCommand(() => Step(+1));
    /// <summary>Ctrl+Left: the previous CLI tab of this person's, cycling (see <see cref="NextCommand"/>).</summary>
    public ICommand PreviousCommand => previousCommand ??= new RelayCommand(() => Step(-1));

    /// <summary>Chooses the tab of TermHost session <paramref name="termId"/> (M.ORCH-T1436, a remembered choice coming back after
    /// a restart); false, leaving the choice as it is, when none of this person's tabs is that session any more.</summary>
    internal bool Choose(string? termId)
    {
        if (termId is not { Length: > 0 } || Panes.FirstOrDefault(p => string.Equals(p.TermId, termId, StringComparison.OrdinalIgnoreCase)) is not { } pane)
            return false;
        SelectedPane = pane;
        return true;
    }

    private void Step(int by)
    {
        if (Panes.Count < 2) return;
        var at = selected is null ? -1 : Panes.IndexOf(selected);
        SelectedPane = Panes[((at + by) % Panes.Count + Panes.Count) % Panes.Count];
    }

    /// <summary>Makes <see cref="Panes"/> exactly <paramref name="mine"/>, in its order. The chosen one stays chosen while it's
    /// still here; gone, its neighbor is chosen; and one arriving on an empty panel is chosen.</summary>
    internal void SyncTo(IReadOnlyList<TerminalPaneViewModel> mine)
    {
        // The Launcher is always this person's first pane (M.ORCH-T1848); OrderBy is stable, so the rest keep their order.
        mine = [.. mine.OrderBy(p => p.Request.IsMenu ? 0 : 1)];
        var at = selected is null ? -1 : Panes.IndexOf(selected);
        // The chosen one, if it's leaving, is cleared here first (MaTabControl's SelectedItem binding told of a plain
        // property change) before its Panes.RemoveAt below: removing the still-selected item straight out of the bound
        // collection instead crashes the whole process (TabControl.GetSelectedTabItem -> ItemContainerGenerator.
        // ContainerFromIndex throws IndexOutOfRangeException on the stale index, unhandled; M.ORCH-T859).
        var cleared = selected is not null && !mine.Contains(selected);
        if (cleared)
        {
            selected = null;
            Raise(nameof(SelectedPane));
        }
        for (var i = Panes.Count - 1; i >= 0; i--)
            if (!mine.Contains(Panes[i])) Panes.RemoveAt(i);
        for (var i = 0; i < mine.Count; i++)
        {
            var now = Panes.IndexOf(mine[i]);
            if (now < 0) Panes.Insert(i, mine[i]);
            else if (now != i) Panes.Move(now, i);
        }
        if (selected is null && Panes.Count > 0)
        {
            selected = Panes[cleared ? Math.Clamp(at, 0, Panes.Count - 1) : Panes.Count - 1];
            Raise(nameof(SelectedPane));
            SelectionChanged?.Invoke();
        }
        else if (cleared) SelectionChanged?.Invoke();
        Raise(nameof(HasPanes));
        Raise(nameof(ShowsTerminal));
        Raise(nameof(Summary));
    }

    /// <summary>Applies a drag on the real CLI tab strip (M.ORCH-T1526, MainWindow.xaml.cs's
    /// TerminalTabs_Reordered): moves <paramref name="moved"/> to <paramref name="newIndex"/> among
    /// <see cref="Panes"/> (the same index semantics <see cref="ObservableCollection{T}.Move"/> itself uses)
    /// and gives every pane here a fresh position stamp in the new order (<see cref="TerminalsViewModel.Restamp"/>),
    /// so a later resync (<c>SyncTerminals</c>, triggered by any login's tab opening or closing) reproduces this
    /// order instead of reverting it. False, a no-op, for a pane that isn't one of this person's or an index
    /// it's already at (including the pinned Usage tab, which is never one of <see cref="Panes"/> to begin with,
    /// and the Launcher's own tab, which is an ordinary pane here like any other).</summary>
    internal bool Reorder(TerminalPaneViewModel moved, int newIndex)
    {
        var from = Panes.IndexOf(moved);
        if (from < 0 || moved.Request.IsMenu) return false;
        var first = Panes.Count > 0 && Panes[0].Request.IsMenu ? 1 : 0;
        newIndex = Math.Clamp(newIndex, first, Panes.Count - 1);
        if (newIndex == from) return false;

        Panes.Move(from, newIndex);
        all.Restamp(Panes);
        all.RaiseDragged([.. Panes], moved);
        return true;
    }
}
