using System.Windows.Input;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One CLI another mesh machine's gateway lists, under its login in the sidebar (M.ORCH-T2613); <see cref="Open"/> pops it
/// out through the peer path the Team Wall uses (TeamWall.PopOut), interactive when the grant allows it; <see cref="Stop"/> ends it
/// on that machine through its peer key (M.ORCH-T2627), after a confirm; <see cref="OpenHere"/> opens it as a tab of this dashboard,
/// streamed through the same gateway (M.ORCH-T2656).</summary>
public sealed record MeshSidebarCli(WallSession Session, ICommand? Open, ICommand? Stop = null, ICommand? OpenHere = null)
{
    /// <summary>What a click on the row does (M.ORCH-T2773): opens it as a tab here, as a click on one of this machine's own CLI
    /// rows shows that CLI; the pop-out when it can't be streamed here.</summary>
    public ICommand? Primary => OpenHere ?? Open;
    public bool CanPopOut => Open is not null && OpenHere is not null;
    public string PopOutToolTip => $"Pop {Title} out into its own window";
    public bool CanStop => Stop is not null;
    public string StopToolTip => $"End {Title} on the machine it runs on";
    public bool CanOpenHere => OpenHere is not null;
    public string OpenHereToolTip => $"Open {Title} as a tab here" + (Session.CanInteract ? "" : " (watch only)");
    /// <summary>Its label as its own machine's tree names it (M.ORCH-T3551, <see cref="WallSession.TabLabel"/>): the name its tab was
    /// given, else its repo's short name with its provider's tag, else its title, without a leading machine name (M.ORCH-T3351).</summary>
    public string Title => MeshSidebar.DropMachinePrefix(Session.TabLabel, MachineName)!;

    /// <summary>The name of the machine whose section lists it (M.ORCH-T3351): a "SnowCrash: General" title shows as "General" there.</summary>
    public string MachineName { get; init; } = "";
    public string ToolTip => (Session.CanInteract ? "Open and type into " : "Watch ") + $"{Title} ({Session.State})"
        + (ActivityWord.Length > 0 ? $". {ActivityWord}" : "");

    /// <summary>Its badge as a local CLI row draws it (M.ORCH-T2847), from <see cref="WallSession.ShownActivity"/>: none while
    /// unknown, never idle.</summary>
    public string? Activity => Session.ShownActivity;
    /// <summary>Busy, or held by the pace gate (M.ORCH-T3515), which is still working.</summary>
    public bool ShowsBusyBadge => Activity is Term.TermActivity.Busy or Term.TermActivity.Paced;
    public bool ShowsIdleBadge => Activity == Term.TermActivity.Idle;
    public bool ShowsAskingBadge => Activity == Term.TermActivity.Asking;
    /// <summary>Inside the busy ring, the CLI plus its running subagents, as a local row counts them.</summary>
    public string WorkCountText => MainViewModel.CountText(1 + Math.Max(0, Session.Subagents));
    public string WorkWord => MainViewModel.ThinkingWordOf(1, Math.Max(0, Session.Subagents));
    public string ActivityWord => ShowsAskingBadge ? "Blocked waiting on you" : Session.PacedWord is { } paced ? paced
        : ShowsBusyBadge ? "Busy" : ShowsIdleBadge ? "Idle" : "";
    public bool ShowsIcon => Activity is null;

    /// <summary>The other mesh nodes that have this CLI on screen (M.ORCH-T2962), one mark each in the node's colour.</summary>
    public IReadOnlyList<PresenceMark> Viewers { get; init; } = [];
    public bool HasViewers => Viewers.Count > 0;
}

/// <summary>A login node in the sidebar's tree, this machine's own (<see cref="MainViewModel"/>) or another mesh machine's
/// (<see cref="MeshSidebarLogin"/>): its chevron and header click toggle <see cref="IsExpanded"/> through the one handler
/// (M.ORCH-T2908).</summary>
public interface IExpandableNode
{
    bool IsExpanded { get; set; }
}

/// <summary>One login signed in on another mesh machine, with its CLIs there. Its usage bars and name are what the node where it is
/// signed in published (<see cref="Published"/>, M.ORCH-T2814: a login's usage is the login's, and only a node holding its
/// credentials can read it), greyed with <see cref="UsageStale"/> once old; with nothing published, this dashboard's own tab for it
/// (<see cref="Tab"/>). <see cref="Add"/> starts a CLI on it there (M.ORCH-T2627), offered while it is signed in there and that
/// machine's gateway answers; <see cref="Said"/> is the last start's or stop's answer from that machine (a refusal and why), shown
/// under the login. <see cref="Symbols"/> picks the bars' labels ("Σ"/"λ", else "wk"/"5h") as the SymbolTabLabels setting does.</summary>
public sealed record MeshSidebarLogin(string Login, MainViewModel? Tab, IReadOnlyList<MeshSidebarCli> Clis, ICommand? Add = null, string? Said = null,
    MeshLogins.Usage? Published = null, string? UsageStale = null, bool Symbols = true, string Machine = "", MeshNodeExpansion? Expansion = null,
    string? Status = null, bool SignedInThere = true)
    : IExpandableNode, System.ComponentModel.INotifyPropertyChanged
{
    private bool expanded = true;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether its CLIs and "+ Add" show under it (M.ORCH-T2908), kept in <see cref="Expansion"/> by machine and login.</summary>
    public bool IsExpanded
    {
        get => Expansion?.IsExpanded(Machine, Login) ?? expanded;
        set
        {
            if (IsExpanded == value) return;
            expanded = value;
            Expansion?.Set(Machine, Login, value);
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    /// <summary>Re-reads <see cref="IsExpanded"/> after its shared row changed on another node.</summary>
    internal void RefreshExpanded() => PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));

    /// <summary>Every other mesh node that has one of its CLIs on screen (M.ORCH-T2962), one mark per node.</summary>
    public IReadOnlyList<PresenceMark> Viewers => [.. Clis.SelectMany(c => c.Viewers).DistinctBy(v => v.Machine).OrderBy(v => v.Machine, StringComparer.OrdinalIgnoreCase)];
    public bool HasViewers => Clis.Any(c => c.HasViewers);

    /// <summary>The name the login's own node published, else this dashboard's own name for it (its tab's), else the email's part
    /// before the @ (M.ORCH-T2773: never a raw email in the tree), else "Unknown login".</summary>
    public string Name => NameOf(Login, Published, Tab);

    internal static string NameOf(string login, MeshLogins.Usage? published, MainViewModel? tab) =>
        SidebarRules.LoginName(login, published, tab?.TabFaceTitle);

    /// <summary>Its icon as its own node's section draws it (M.ORCH-T3541, from <see cref="Status"/>, the status its node published
    /// for it there): the person icon, the red lock box over it while locked, or in its place the small lock (past a cutoff) or the
    /// blocked icon (signed out). An unknown status (an older node) draws the person icon alone.</summary>
    public bool ShowsLockedBadge => SidebarRules.IsLocked(Status);
    public bool ShowsDisabledIcon => SidebarRules.IsOff(Status);
    public string DisabledGlyph => MainViewModel.DisabledGlyphOf(Status != MeshLogins.StatusSignedOut);
    /// <summary>The icon in words, so it's never only a picture.</summary>
    public string StatusWord => SidebarRules.StatusWord(Login, Status, Name);
    public bool HasUsage => HasPublished || ShowsTabUsage;
    /// <summary>Whether it draws bars at all, by its own node's row's rule (ShowsTabUsageBars, M.ORCH-T3556): only while signed in
    /// there (<see cref="SignedInThere"/>), and never for the API key, whose row shows money.</summary>
    public bool ShowsUsage => SidebarRules.ShowsBars(Login, SignedInThere);
    /// <summary>Whether its node published figures for it; a name published before any usage is known (M.ORCH-T3540) draws no bars.</summary>
    public bool HasPublished => SidebarRules.HasPublished(ShowsUsage, Published);
    /// <summary>Whether the bars bind to this dashboard's own tab: only when no figures were published.</summary>
    public bool ShowsTabUsage => ShowsUsage && !HasPublished && Tab is not null;
    public double WeeklyPercent => Math.Max(0, Published?.WeeklyPercent ?? 0);
    public double FiveHourPercent => Math.Max(0, Published?.FiveHourPercent ?? 0);
    public System.Windows.Media.Brush WeeklyBrush => MainViewModel.BandBrush(Published?.WeeklyPercent);
    public System.Windows.Media.Brush FiveHourBrush => MainViewModel.BandBrush(Published?.FiveHourPercent);
    public string SigmaLabel => Symbols ? "Σ" : "wk";
    public string LambdaLabel => Symbols ? "λ" : "5h";
    public bool IsUsageStale => UsageStale is not null;
    public double UsageOpacity => IsUsageStale ? 0.5 : 1.0;
    /// <summary>The bars' figures and resets as published, or why they're greyed.</summary>
    public string UsageToolTip => !HasPublished || Published is not { } p ? Login
        : $"Weekly {Percent(p.WeeklyPercent)}{Resets(p.WeeklyResetsUtc)}; 5-hour {Percent(p.FiveHourPercent)}{Resets(p.FiveHourResetsUtc)}"
          + (UsageStale is { } stale ? $". {stale}" : "");
    internal string UsageKey => $"{(Published is { } p ? p with { AgeSeconds = 0 } : null)}|{UsageStale}|{Symbols}";

    private static string Percent(double? percent) => percent is { } p ? $"{p:0}% used" : "not known";
    private static string Resets(DateTime? utc) => utc is { } r ? $", resets {r.ToLocalTime():ddd HH:mm}" : "";
    /// <summary>The login's stripe, the same colour as its own node in this machine's tree; muted when this machine has no tab for it.</summary>
    public System.Windows.Media.Brush? Stripe => Tab?.TabBrush ?? System.Windows.Application.Current?.TryFindResource("MaMuted") as System.Windows.Media.Brush;
    /// <summary>Whether "+ Add" is enabled: offered there, and neither locked nor signed out (its own node's CanAddCli, M.ORCH-T3556).</summary>
    public bool CanAdd => SidebarRules.CanAdd(Add is not null, Status);
    /// <summary>"+ Add" dims while disabled, as its own node's leaf does (AddCliOpacity).</summary>
    public double AddOpacity => SidebarRules.AddOpacity(CanAdd);
    public string AddToolTip => $"Start a CLI on {Login} on that machine";
    public string SaidText => Said ?? "";
}

/// <summary>Another mesh machine's Resources section: its volumes, RAM and CPU as that machine measured and published them to
/// <c>mesh_resources</c> (M.ORCH-T2813), else its drives and RAM from <c>mesh_machine_stats</c> (M.ORCH-T2615) while it publishes
/// no <c>mesh_resources</c> row, in the same rows this machine's pane shows. A letter mapped onto a folder is folded into its host
/// volume, never a drive of its own. <see cref="Why"/> says how old the reading is; <see cref="Stale"/> greys it.</summary>
public sealed record MeshSidebarPc(IReadOnlyList<DiskVolumes.Volume> Volumes, long RamTotal, long RamFree, double? CpuPercent, int AgeSeconds, string? Stale)
{
    private const double Gb = 1024.0 * 1024 * 1024;
    private readonly Lazy<IReadOnlyList<DriveStatusViewModel>> drives = new(() => [.. Volumes.Select(v =>
        new DriveStatusViewModel(v.Letter, v.Free / Gb, v.Size > 0 ? 100.0 * (v.Size - v.Free) / v.Size : null, v.Aliases))]);

    /// <summary>A <c>mesh_resources</c> row, as its machine measured it.</summary>
    public static MeshSidebarPc From(MeshResources.Row row, string? stale) =>
        new(row.Volumes, row.RamTotal, row.RamFree, row.CpuPercent, row.AgeSeconds, stale);

    /// <summary>A <c>mesh_machine_stats</c> row (no CPU), for a machine that publishes no <c>mesh_resources</c> row.</summary>
    public static MeshSidebarPc From(MeshStats.Row row, string? stale) =>
        new([.. row.Drives.Select(d => new DiskVolumes.Volume(d.Letter, d.Letter, [], d.Free, d.Size, d.Label))],
            row.RamTotal, row.RamTotal - row.RamUsed, null, row.AgeSeconds, stale);

    public IReadOnlyList<DriveStatusViewModel> Drives => drives.Value;
    public double? RamPercent => RamTotal > 0 ? 100.0 * (RamTotal - RamFree) / RamTotal : null;
    public double RamUsedPercent => Math.Max(0, RamPercent ?? 0);
    public System.Windows.Media.Brush RamUsedBrush => MainViewModel.BandBrush(RamPercent);
    public string RamText => RamPercent is { } p ? MainViewModel.RamFreeLine(RamFree / Gb, 100 - p) : "";
    public string RamToolTip => RamTotal > 0 ? $"Physical RAM free: {RamFree / Gb:0.0} of {RamTotal / Gb:0.0} GB; the bar shows the share in use." : "RAM not reported.";
    public bool HasCpu => CpuPercent is not null;
    public double CpuUsedPercent => Math.Clamp(CpuPercent ?? 0, 0, 100);
    public System.Windows.Media.Brush CpuUsedBrush => MainViewModel.BandBrush(CpuPercent);
    public string CpuText => CpuPercent is { } c ? $"{c:0}% busy" : "";
    public string CpuToolTip => "Processor load over that machine's last measuring interval.";
    public bool IsStale => Stale is not null;
    public double Opacity => IsStale ? 0.5 : 1.0;
    /// <summary>Why the reading is greyed, or empty: a live reading is taken as current, so its age isn't shown (M.ORCH-T2846).</summary>
    public string Why => Stale ?? "";
    internal string Key => $"{RamFree}|{RamTotal}|{CpuPercent:0}|{Why}|" + string.Join(",", Volumes.Select(v => $"{v.Letter}:{v.Free}/{v.Size}/{string.Join("+", v.Aliases)}"));
}

/// <summary>Another mesh machine's pane in the sidebar, titled <see cref="Name"/> ("Omni", M.ORCH-T2674): under a Users heading every
/// login on its roster (M.ORCH-T3541) and their CLIs, and under a Resources heading its drives and RAM when it publishes them (<see cref="Pc"/>).
/// <see cref="Problem"/> greys it (lost, on another protocol, or its gateway not answering) and says why; <see cref="Note"/> only
/// explains. <see cref="Mirror"/> (M.ORCH-T2655) says the whole pane is a stale copy, and how old, once this dashboard hasn't read the
/// mesh for a while.</summary>
public sealed record MeshSidebarMachine(string Machine, string Name, string? Problem, string? Note, IReadOnlyList<MeshSidebarLogin> Logins,
    MeshSidebarPc? Pc = null, string? Mirror = null, System.Windows.Media.Brush? Tint = null, string? Colour = null, MeshNodeExpansion? Expansion = null)
    : System.ComponentModel.INotifyPropertyChanged
{
    private bool expanded = true;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether the pane is expanded, kept in <see cref="Expansion"/> by machine (M.ORCH-T2937).</summary>
    public bool IsExpanded
    {
        get => Expansion?.IsNodeExpanded(Machine) ?? expanded;
        set
        {
            if (IsExpanded == value) return;
            expanded = value;
            Expansion?.SetNode(Machine, value);
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    /// <summary>Re-reads <see cref="IsExpanded"/> after its shared row changed on another node.</summary>
    internal void RefreshExpanded() => PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));

    /// <summary>The node's presence colour (<see cref="MeshNodeColours"/>, M.ORCH-T2957) as the small swatch on its row; null without one.</summary>
    public System.Windows.Media.Brush? Swatch => MeshSidebar.Swatch(Colour);
    public string SwatchTip => $"{Name}'s colour on every dashboard";
    public bool IsMirrorStale => Mirror is not null;
    public string MirrorText => Mirror ?? "";
    public bool HasPc => Pc is not null;
    public bool IsDimmed => Problem is not null;
    public double Opacity => IsDimmed || IsMirrorStale ? 0.65 : 1.0;
    public string Why => Problem ?? Note ?? "";
}

/// <summary>The sidebar's per-machine panes (M.ORCH-T2613, one per machine since M.ORCH-T2674): this machine's first (the dashboard's
/// own tree), then one per other mesh machine built from <c>mesh_logins</c>, <c>mesh_members</c> and the peer gateways' session
/// lists.</summary>
public static class MeshSidebar
{
    /// <summary>The alpha of a machine pane's tint (M.ORCH-T2773): very subtle, just enough to tell two panes apart.</summary>
    public const byte TintAlpha = 0x18;

    /// <summary>Whether a peer CLI's tab keeps attaching again after its stream drops (M.ORCH-T2873): <see cref="SidebarRules.KeepReattaching"/>.</summary>
    public static bool KeepReattaching(bool sourceKnown, bool online, bool listed) => SidebarRules.KeepReattaching(sourceKnown, online, listed);

    /// <summary>Whether a tab opened from this machine's own peer start still waits for a sidebar read to list its CLI
    /// (M.ORCH-T3529): <see cref="SidebarRules.StartPending"/>.</summary>
    public static bool StartPending(DateTime? startedUtc, DateTime? readUtc) => SidebarRules.StartPending(startedUtc, readUtc);

    /// <summary>A machine's tint hue in degrees (M.ORCH-T2773): <see cref="SidebarRules.TintHue"/>.</summary>
    public static double TintHue(string machine, IEnumerable<string> machines) => SidebarRules.TintHue(machine, machines);

    /// <summary>The pane's background (M.ORCH-T2773): <see cref="TintHue"/> at <see cref="TintAlpha"/>, frozen.</summary>
    public static System.Windows.Media.Brush Tint(string machine, IEnumerable<string> machines)
    {
        var (r, g, b) = Hsl(TintHue(machine, machines), 0.65, 0.6);
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(TintAlpha, r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>A node colour (<c>#RRGGBB</c>) as a frozen brush, or null when it isn't one.</summary>
    public static System.Windows.Media.Brush? Swatch(string? colour)
    {
        if (!MeshNodeColours.IsColour(colour)) return null;
        var c = Convert.FromHexString(colour![1..]);
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(c[0], c[1], c[2]));
        brush.Freeze();
        return brush;
    }

    internal static (byte R, byte G, byte B) Hsl(double hue, double s, double l) => SidebarRules.Hsl(hue, s, l);

    /// <summary><see cref="SidebarRules.DropMachinePrefix"/> (M.ORCH-T3351).</summary>
    public static string? DropMachinePrefix(string? title, string machineName) => SidebarRules.DropMachinePrefix(title, machineName);

    /// <summary>The key a login's last remote start or stop answer is kept under: its machine and login.</summary>
    public static string SaidKey(string machine, string login) => SidebarRules.SaidKey(machine, login);

    /// <summary>The line a remote start or stop leaves under its login (<see cref="SidebarRules.SaidLine"/>).</summary>
    public static string SaidLine(bool stop, string what, int exitCode, string output) => SidebarRules.SaidLine(stop, what, exitCode, output);

    /// <summary>The tab another machine's CLI opens as here (M.ORCH-T2656): <see cref="SidebarRules.TabRequest"/>.</summary>
    public static PaneRequest TabRequest(WallSession session, string machineName) => SidebarRules.TabRequest(session, machineName);

    /// <summary>This computer's name in its own casing (the DNS host name keeps it; Environment.MachineName is upper case).</summary>
    public static string HereName() => MeshMembers.HereDisplayName();

    /// <summary>A mesh machine's display name (<see cref="SidebarRules.Name(string, string?, string, string?)"/>).</summary>
    public static string Name(string machine, string? here, string hereName, string? displayName = null) =>
        SidebarRules.Name(machine, here, hereName, displayName);

    /// <summary>Every mesh machine but <paramref name="here"/>, laid out by Core's <see cref="SidebarModel.Read"/> (M.ORCH-T3683): the
    /// members and any machine with <c>mesh_logins</c> rows, each with every login on its roster and any its gateway lists a CLI for.
    /// Each machine's <paramref name="resources"/> row, else its <paramref name="stats"/> row, is its Resources section
    /// (<see cref="Pc"/>), stale once older than <paramref name="staleSeconds"/>; <paramref name="displayNames"/> are the members' own
    /// names.
    /// <para>Remote controls (M.ORCH-T2627), only on a machine whose paired gateway answers: <paramref name="add"/> (machine, login) for
    /// each login signed in there, <paramref name="stop"/> and <paramref name="openHere"/> (M.ORCH-T2656) for each CLI; <paramref name="said"/> holds each login's last answer by
    /// <see cref="SaidKey"/>.</para>
    /// <para>Every login node is expandable as this machine's own are (M.ORCH-T2908), its state kept in <paramref name="expansion"/>.</para></summary>
    public static IReadOnlyList<MeshSidebarMachine> Remotes(string? here, string hereName, IEnumerable<string> members,
        IReadOnlyList<MeshLogins.Row> rows, IReadOnlyList<MeshPeers.Peer> peers, IReadOnlyList<WallSource> sources,
        Func<string, MainViewModel?> tabOf, Func<WallSession, ICommand?> open,
        IReadOnlyDictionary<string, string?>? displayNames = null, IReadOnlyList<MeshStats.Row>? stats = null, int staleSeconds = 0,
        Func<string, string, ICommand?>? add = null, Func<WallSession, ICommand?>? stop = null, IReadOnlyDictionary<string, string>? said = null,
        Func<WallSession, ICommand?>? openHere = null, bool selfLate = false, string? mirror = null,
        IReadOnlyList<MeshResources.Row>? resources = null, bool symbols = true, MeshNodeExpansion? expansion = null, string? nodeColours = null,
        Func<string, IReadOnlyList<PresenceMark>>? viewers = null)
    {
        var read = new SidebarRead(here, hereName, [.. members], rows, peers, sources, displayNames, selfLate, nodeColours);
        return [.. SidebarModel.Read(read, login => tabOf(login)?.TabFaceTitle, expansion).Select(m => new MeshSidebarMachine(m.Machine, m.Name, m.Problem, m.Note,
            [.. m.Logins.Select(l => new MeshSidebarLogin(l.Login, l.Login.Length == 0 ? null : tabOf(l.Login), [.. l.Sessions
                    .Select(s => new MeshSidebarCli(s, open(s), m.Online ? stop?.Invoke(s) : null, m.Online && s.Streamable ? openHere?.Invoke(s) : null)
                        { Viewers = viewers?.Invoke(s.Key) ?? [], MachineName = m.Name })],
                l.Offered ? add?.Invoke(m.Machine, l.Login) : null,
                said is not null && said.TryGetValue(SaidKey(m.Machine, l.Login), out var line) ? line : null,
                l.Published, l.Published is { } u ? UsageStale(u, staleSeconds) : null, symbols, m.Machine, expansion, l.Status, l.SignedInThere))],
            Pc(m.Machine, m.Name, here, hereName, resources, stats, staleSeconds), mirror, Tint(m.Machine, m.Mesh), m.Colour, expansion))];
    }

    /// <summary>How a machine's logins are listed by default (M.ORCH-T3540): <see cref="SidebarRules.LoginOrder"/>.</summary>
    public static IReadOnlyList<string> LoginOrder(IEnumerable<string> logins, Func<string, string> nameOf) => SidebarRules.LoginOrder(logins, nameOf);

    /// <summary>A machine's logins laid out by the order the people of the mesh moved them into (M.ORCH-T2947):
    /// <see cref="SidebarRules.ArrangeLogins"/>.</summary>
    public static IReadOnlyList<string> ArrangeLogins(string machine, IReadOnlyList<string> logins, MeshNodeExpansion? expansion) =>
        SidebarRules.ArrangeLogins(machine, logins, expansion);

    /// <summary>Shares a move of a machine's login (M.ORCH-T2947, M.ORCH-T3552): <see cref="SidebarRules.MoveLogin"/>.</summary>
    public static void MoveLogin(string machine, IReadOnlyList<string> logins, string moved, MeshNodeExpansion expansion, string? globalEmail = null) =>
        SidebarRules.MoveLogin(machine, logins, moved, expansion, globalEmail);

    /// <summary>How a login's CLIs are listed under it (M.ORCH-T2913): <see cref="SidebarRules.CliOrder"/>.</summary>
    public static readonly IComparer<WallSession> CliOrder = SidebarRules.CliOrder;

    /// <summary>A login's published name and usage (M.ORCH-T2814): <see cref="SidebarRules.Published"/>.</summary>
    public static MeshLogins.Usage? Published(string login, string machine, IReadOnlyList<MeshLogins.Row> rows) => SidebarRules.Published(login, machine, rows);

    /// <summary>A login's status on its machine (M.ORCH-T3541): <see cref="SidebarRules.StatusOf"/>.</summary>
    public static string? StatusOf(string login, IReadOnlyList<MeshLogins.Row> roster) => SidebarRules.StatusOf(login, roster);

    /// <summary>Whether a login is signed in on its machine (M.ORCH-T3556): <see cref="SidebarRules.SignedInThere"/>.</summary>
    public static bool SignedInThere(string login, IReadOnlyList<MeshLogins.Row> roster) => SidebarRules.SignedInThere(login, roster);

    /// <summary>Why a published usage reading is greyed: <see cref="SidebarRules.UsageStale"/>.</summary>
    public static string? UsageStale(MeshLogins.Usage usage, int staleSeconds) => SidebarRules.UsageStale(usage, staleSeconds);

    /// <summary>Another machine's Resources section (M.ORCH-T2813): its own <c>mesh_resources</c> row, else its <c>mesh_machine_stats</c>
    /// row, else none. Never this machine's (by key or by name): its pane shows its own figures, measured here.</summary>
    public static MeshSidebarPc? Pc(string machine, string name, string? here, string hereName,
        IReadOnlyList<MeshResources.Row>? resources, IReadOnlyList<MeshStats.Row>? stats, int staleSeconds)
    {
        if ((here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase)) || machine.Equals(hereName, StringComparison.OrdinalIgnoreCase))
            return null;
        if (resources?.FirstOrDefault(r => r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)) is { } row)
            return MeshSidebarPc.From(row, Stale(name, row.AgeSeconds, staleSeconds));
        return stats?.FirstOrDefault(s => s.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)) is { } stat
            ? MeshSidebarPc.From(stat, Stale(name, stat.AgeSeconds, staleSeconds)) : null;
    }

    /// <summary>Why a Resources reading is greyed: <see cref="SidebarRules.Stale"/>.</summary>
    public static string? Stale(string name, int ageSeconds, int staleSeconds) => SidebarRules.Stale(name, ageSeconds, staleSeconds);

    /// <summary>"12 s", "4 min", "3 h".</summary>
    public static string Age(int seconds) => SidebarRules.Age(seconds);

    /// <summary>The stale-copy label (M.ORCH-T2655): <see cref="SidebarRules.Mirror"/>.</summary>
    public static string? Mirror(DateTime? readUtc, DateTime nowUtc, int staleSeconds) => SidebarRules.Mirror(readUtc, nowUtc, staleSeconds);

    /// <summary>Whether two builds of the groups show the same thing, so an unchanged read doesn't redraw the sidebar.</summary>
    public static bool Same(IReadOnlyList<MeshSidebarMachine> a, IReadOnlyList<MeshSidebarMachine> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Machine == p.Second.Machine && p.First.Name == p.Second.Name && p.First.Why == p.Second.Why
            && p.First.Mirror == p.Second.Mirror && p.First.Tint?.ToString() == p.Second.Tint?.ToString() && p.First.Colour == p.Second.Colour
            && p.First.Pc?.Key == p.Second.Pc?.Key
            && p.First.Logins.Count == p.Second.Logins.Count && p.First.Logins.Zip(p.Second.Logins).All(l => l.First.Login == l.Second.Login
                && ReferenceEquals(l.First.Tab, l.Second.Tab) && l.First.CanAdd == l.Second.CanAdd && l.First.Said == l.Second.Said
                && l.First.UsageKey == l.Second.UsageKey && l.First.Status == l.Second.Status && l.First.SignedInThere == l.Second.SignedInThere
                && l.First.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere, c.Activity, c.Session.Subagents, ViewersKey(c)))
                    .SequenceEqual(l.Second.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere, c.Activity, c.Session.Subagents, ViewersKey(c))))));

    private static string ViewersKey(MeshSidebarCli cli) => string.Join(",", cli.Viewers.Select(v => $"{v.Machine}={v.Name}={v.Colour}"));
}
