using System.Windows.Input;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;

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

/// <summary>Whether each machine's login nodes and each other machine's pane are expanded (M.ORCH-T2908), so the state outlives the
/// sidebar's rebuilds. With a <see cref="MeshUiReplica"/> it is the shared UI state (M.ORCH-T2937): <c>sidebar/expand/{machine}|{login}</c>
/// and <c>sidebar/expand-node/{machine}</c>, lower-cased, <c>true</c>/<c>false</c>, so a toggle on one node shows on every node, and
/// <see cref="Changed"/> names the node whose row changed (on the thread that applied it) so the tree re-reads it without a rebuild.
/// Without one, or for a name no key can hold, it is kept here. A node no one has toggled is expanded.
/// <para>It also holds where each login sits among its machine's logins (M.ORCH-T2947): <c>sidebar/login-order/{machine}|{login}</c>,
/// a fractional order key as a JSON string, <see cref="LoginOrderChanged"/>.</para></summary>
public sealed class MeshNodeExpansion
{
    private readonly Dictionary<string, string> local = new(StringComparer.Ordinal);
    private readonly MeshUiReplica? replica;

    public MeshNodeExpansion(MeshUiReplica? replica = null)
    {
        this.replica = replica;
        if (replica is not null)
            replica.Changed += (_, change) =>
            {
                if (Node(change.Key) is { } node) Changed?.Invoke(this, node);
                else if (OrderNode(change.Key) is { } machine) LoginOrderChanged?.Invoke(this, machine);
            };
    }

    /// <summary>A node's shared row changed: its machine, and its login (null for the machine's pane).</summary>
    public event EventHandler<(string Machine, string? Login)>? Changed;

    /// <summary>Where a login sits in a machine's group changed: that machine (M.ORCH-T2947).</summary>
    public event EventHandler<string>? LoginOrderChanged;

    public bool IsExpanded(string machine, string login) => Shared(machine, login) ?? true;

    /// <summary>What was last chosen for the login node, null when nothing was.</summary>
    public bool? Shared(string machine, string login) => Read(MeshUiKeys.SidebarExpand(Key(machine), Key(login)));

    /// <summary><see cref="Shared(string, string)"/>, and for <paramref name="globalEmail"/> (the global login of
    /// <paramref name="machine"/>) the key with no login while its email has none (M.ORCH-T3555), as <see cref="LoginOrder(string, string, string?)"/>.</summary>
    public bool? Shared(string machine, string login, string? globalEmail) =>
        Shared(machine, login)
        ?? (globalEmail is { Length: > 0 } global && login.Equals(global, StringComparison.OrdinalIgnoreCase) ? Shared(machine, "") : null);

    public void Set(string machine, string login, bool open) => Write(MeshUiKeys.SidebarExpand(Key(machine), Key(login)), open);

    public bool IsNodeExpanded(string machine) => Read(MeshUiKeys.SidebarExpandNode(Key(machine))) ?? true;

    public void SetNode(string machine, bool open) => Write(MeshUiKeys.SidebarExpandNode(Key(machine)), open);

    /// <summary>The order key <paramref name="login"/> sits at among <paramref name="machine"/>'s logins (M.ORCH-T2947); null when
    /// no one has moved it.</summary>
    public string? LoginOrder(string machine, string login) => TabOrder.OrderFrom(Raw(MeshUiKeys.SidebarLoginOrder(Key(machine), Key(login))));

    /// <summary><see cref="LoginOrder(string, string)"/>, and for <paramref name="globalEmail"/> (the global login of
    /// <paramref name="machine"/>) the key with no login its own node once kept that tab's order under, while its email has none
    /// (M.ORCH-T3552), so an order set before still holds.</summary>
    public string? LoginOrder(string machine, string login, string? globalEmail) =>
        LoginOrder(machine, login)
        ?? (globalEmail is { Length: > 0 } global && login.Equals(global, StringComparison.OrdinalIgnoreCase) ? LoginOrder(machine, "") : null);

    public void SetLoginOrder(string machine, string login, string order) =>
        WriteRaw(MeshUiKeys.SidebarLoginOrder(Key(machine), Key(login)), TabOrder.ValueOf(order));

    private static string Key(string name) => name.Trim().ToLowerInvariant();

    private bool? Read(string key) => Raw(key) switch { "true" => true, "false" => false, _ => null };

    private void Write(string key, bool open)
    {
        if (Read(key) != open) WriteRaw(key, open ? "true" : "false");
    }

    private string? Raw(string key)
    {
        if (replica is not null && MeshUiKeys.IsShared(key)) return replica.Value(key);
        return local.TryGetValue(key, out var value) ? value : null;
    }

    private void WriteRaw(string key, string value)
    {
        if (replica is not null && MeshUiKeys.IsShared(key))
        {
            if (replica.Value(key) != value) replica.Edit(key, value);
        }
        else local[key] = value;
    }

    /// <summary>The machine a <c>sidebar/login-order</c> key's login sits under; null for any other key.</summary>
    internal static string? OrderNode(string key)
    {
        var prefix = MeshUiKeys.Sidebar + "login-order/";
        return key.StartsWith(prefix, StringComparison.Ordinal) && key[prefix.Length..].Split('|') is [var machine, _] ? machine : null;
    }

    /// <summary>The node a <c>sidebar/expand</c> key names; null for any other key.</summary>
    internal static (string Machine, string? Login)? Node(string key)
    {
        if (key.StartsWith(MeshUiKeys.SidebarExpandNode(""), StringComparison.Ordinal))
            return (key[MeshUiKeys.SidebarExpandNode("").Length..], null);
        if (key.StartsWith(MeshUiKeys.Sidebar + "expand/", StringComparison.Ordinal)
            && key[(MeshUiKeys.Sidebar.Length + "expand/".Length)..].Split('|') is [var machine, var login])
            return (machine, login);
        return null;
    }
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
        published?.DisplayName is { Length: > 0 } name ? name
        : tab?.TabFaceTitle is { Length: > 0 } title ? title
        : Billing.ApiKeyPerson.Is(login) ? Billing.ApiKeyPerson.Name
        : LoginLook.DefaultAlias(login) is { Length: > 0 } alias ? alias : login.Length > 0 ? login : "Unknown login";

    /// <summary>Its icon as its own node's section draws it (M.ORCH-T3541, from <see cref="Status"/>, the status its node published
    /// for it there): the person icon, the red lock box over it while locked, or in its place the small lock (past a cutoff) or the
    /// blocked icon (signed out). An unknown status (an older node) draws the person icon alone.</summary>
    public bool ShowsLockedBadge => Status == MeshLogins.StatusLocked;
    public bool ShowsDisabledIcon => Status is MeshLogins.StatusPastCutoff or MeshLogins.StatusSignedOut;
    public string DisabledGlyph => MainViewModel.DisabledGlyphOf(Status != MeshLogins.StatusSignedOut);
    /// <summary>The icon in words, so it's never only a picture.</summary>
    public string StatusWord => Status switch
    {
        MeshLogins.StatusLocked => "Locked",
        MeshLogins.StatusPastCutoff => Billing.ApiKeyPerson.Is(Login) ? "Disabled: its API credit is spent" : "Disabled: past its cutoff",
        MeshLogins.StatusSignedOut => Billing.ApiKeyPerson.Is(Login) ? "Disabled: no key in the Vault" : "Disabled: signed out",
        _ => Name,
    };
    public bool HasUsage => HasPublished || ShowsTabUsage;
    /// <summary>Whether it draws bars at all, by its own node's row's rule (ShowsTabUsageBars, M.ORCH-T3556): only while signed in
    /// there (<see cref="SignedInThere"/>), and never for the API key, whose row shows money.</summary>
    public bool ShowsUsage => SignedInThere && !Billing.ApiKeyPerson.Is(Login);
    /// <summary>Whether its node published figures for it; a name published before any usage is known (M.ORCH-T3540) draws no bars.</summary>
    public bool HasPublished => ShowsUsage && Published is { WeeklyPercent: not null } or { FiveHourPercent: not null };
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
    public bool CanAdd => Add is not null && Status is not (MeshLogins.StatusLocked or MeshLogins.StatusSignedOut);
    /// <summary>"+ Add" dims while disabled, as its own node's leaf does (AddCliOpacity).</summary>
    public double AddOpacity => CanAdd ? 1.0 : 0.35;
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

    /// <summary>Whether a peer CLI's tab keeps attaching again after its stream drops (M.ORCH-T2873): while the last sidebar read
    /// knows the CLI's machine (<paramref name="sourceKnown"/>), and either its gateway still lists the CLI (<paramref name="listed"/>)
    /// or the gateway didn't answer (<paramref name="online"/> false), so an unreachable gateway keeps the tab reattaching with
    /// backoff instead of ending it. Only a gateway that answers without the CLI, or a machine no longer read, ends it.</summary>
    public static bool KeepReattaching(bool sourceKnown, bool online, bool listed) => sourceKnown && (listed || !online);

    /// <summary>Whether a tab opened from this machine's own peer start still waits for a sidebar read to list its CLI
    /// (M.ORCH-T3529): the CLI started at <paramref name="startedUtc"/> (null for any other tab) and no read taken at or after that
    /// moment (<paramref name="readUtc"/>, null before the first) has had the chance to list it. Until then the tab keeps
    /// reattaching, as <see cref="KeepReattaching"/> would end it for a CLI the last read didn't list yet.</summary>
    public static bool StartPending(DateTime? startedUtc, DateTime? readUtc) => startedUtc is { } started && (readUtc is not { } read || read < started);

    /// <summary>A machine's tint hue in degrees (M.ORCH-T2773): its place among every mesh machine's key in name order, spread by the
    /// golden angle, so any two machines differ by at least 137.5° mod 360 and each machine gets the same hue on every node
    /// (every node reads the same members). A machine missing from <paramref name="machines"/> takes the next place.</summary>
    public static double TintHue(string machine, IEnumerable<string> machines)
    {
        var keys = machines.Append(machine).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim().ToLowerInvariant())
            .Distinct().Order(StringComparer.Ordinal).ToList();
        var index = keys.IndexOf(machine.Trim().ToLowerInvariant());
        return (200.0 + index * 137.508) % 360.0;
    }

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

    internal static (byte R, byte G, byte B) Hsl(double hue, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var h = hue / 60.0;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = h switch { < 1 => (c, x, 0.0), < 2 => (x, c, 0.0), < 3 => (0.0, c, x), < 4 => (0.0, x, c), < 5 => (x, 0.0, c), _ => (c, 0.0, x) };
        var m = l - c / 2;
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return (B(r + m), B(g + m), B(b + m));
    }

    /// <summary><paramref name="title"/> without a leading "<paramref name="machineName"/>: " (M.ORCH-T3351), case-insensitive, since the
    /// machine's own section already names the node; unchanged when it has no such prefix or nothing would be left.</summary>
    public static string? DropMachinePrefix(string? title, string machineName)
    {
        if (title is null || machineName.Length == 0) return title;
        var prefix = machineName + ": ";
        return title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && title.Length > prefix.Length
            ? title[prefix.Length..].TrimStart() : title;
    }

    /// <summary>The key a login's last remote start or stop answer is kept under: its machine and login.</summary>
    public static string SaidKey(string machine, string login) => machine.ToLowerInvariant() + "|" + login.ToLowerInvariant();

    /// <summary>The line a remote start or stop leaves under its login: what was done when the machine did it, else its refusal or
    /// problem as the machine (or GatewayClient) worded it, on one line.</summary>
    public static string SaidLine(bool stop, string what, int exitCode, string output)
    {
        if (exitCode == 0) return (stop ? "Stopped " : "Started ") + what + ".";
        var why = string.Join(" ", (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return $"Couldn't {(stop ? "stop" : "start")} {what}" + (why.Length > 0 ? ": " + why : ".");
    }

    /// <summary>The tab another machine's CLI opens as here (M.ORCH-T2656): named "Omni: Repo", on the login it runs on there, in no
    /// folder of this machine's, so nothing here takes it for one of its own CLIs (a General Prompt, a Launcher).</summary>
    public static PaneRequest TabRequest(WallSession session, string machineName)
    {
        var what = !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo! : session.Name ?? session.Id;
        return new($"{machineName}: {what}", $"{machineName}:{what}")
        {
            Repo = what,
            Email = session.Login,
            CustomName = $"{machineName}: {what}",
        };
    }

    /// <summary>This computer's name in its own casing (the DNS host name keeps it; Environment.MachineName is upper case).</summary>
    public static string HereName() => MeshMembers.HereDisplayName();

    /// <summary>A mesh machine's display name: this machine's own casing for its key, the name the machine published on
    /// <c>mesh_members.display_name</c> (M.ORCH-T2615), else a key kept in some casing as it is, and an all-lower-case key (the
    /// default mesh key) with its first letter raised.</summary>
    public static string Name(string machine, string? here, string hereName, string? displayName = null)
    {
        if (here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase)) return hereName;
        if (machine.Equals(hereName, StringComparison.OrdinalIgnoreCase)) return hereName;
        if (!string.IsNullOrWhiteSpace(displayName)) return displayName.Trim();
        return machine.Length > 0 && machine == machine.ToLowerInvariant() ? char.ToUpperInvariant(machine[0]) + machine[1..] : machine;
    }

    /// <summary>Every mesh machine but <paramref name="here"/>, by name: the members and any machine with <c>mesh_logins</c> rows. A
    /// machine's logins are every one on its roster (its <c>mesh_logins</c> rows, signed in or not, M.ORCH-T3541) and any its gateway
    /// lists a CLI for, each with its status there (<see cref="StatusOf"/>); a CLI with no login goes under "Unknown login".
    /// The same login may be under several machines. Each machine's <paramref name="resources"/> row, else its <paramref name="stats"/> row,
    /// is its Resources section (<see cref="Pc"/>), stale once older than <paramref name="staleSeconds"/>; <paramref name="displayNames"/>
    /// are the members' own names.
    /// <para>A peer whose heartbeat is stale is lost only when its gateway doesn't answer either; it is cut off from the shared
    /// database while its gateway answers, and not marked lost at all while <paramref name="selfLate"/> (M.ORCH-T2640).</para>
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
        var every = members.Concat(rows.Select(r => r.Machine)).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        var colours = MeshNodeColours.Assign(here is null ? every : every.Append(here), nodeColours);
        var machines = every
            .Where(m => here is null || !m.Equals(here, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var list = new List<MeshSidebarMachine>();
        foreach (var machine in machines)
        {
            var name = Name(machine, here, hereName, displayNames?.FirstOrDefault(d => d.Key.Equals(machine, StringComparison.OrdinalIgnoreCase)).Value);
            var peer = peers.FirstOrDefault(p => p.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var source = sources.FirstOrDefault(s => s.Gateway.Equals(machine, StringComparison.OrdinalIgnoreCase));
            var reach = peer is null ? MeshPeers.Reach.Fine : MeshPeers.Judge(peer, source?.Online, selfLate);
            var problem = (reach switch
                {
                    MeshPeers.Reach.CutOff => MeshPeers.CutOff(machine, peer!.LastSeenUtc),
                    MeshPeers.Reach.Unsure => peer!.NeedsUpdate ? MeshCompat.NeedsUpdate(machine) : null,
                    _ => peer?.Label,
                })
                ?? (reach != MeshPeers.Reach.Unsure && source is { Online: false } ? $"{name}'s gateway isn't answering: {source.Problem ?? "no answer"}" : null);
            var note = reach == MeshPeers.Reach.Unsure ? MeshPeers.Unsure(machine)
                : source is null ? $"No gateway to {name} is paired here, so its CLIs can't be listed" : null;
            var online = source is { Online: true };
            var sessions = online ? source!.Sessions.Where(s => !s.IsMenu).ToList() : [];
            var roster = rows.Where(r => r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).ToList();
            var signedIn = roster.Where(r => r.SignedIn).Select(r => r.Login).ToList();
            var logins = LoginOrder(roster.Select(r => r.Login).Concat(sessions.Select(s => s.Login ?? "")).Distinct(StringComparer.OrdinalIgnoreCase),
                login => MeshSidebarLogin.NameOf(login, Published(login, machine, rows), login.Length == 0 ? null : tabOf(login)));
            var placed = ArrangeLogins(machine, logins, expansion)
                .Select(login => (Published(login, machine, rows), new MeshSidebarLogin(login, login.Length == 0 ? null : tabOf(login), [.. sessions
                    .Where(s => (s.Login ?? "").Equals(login, StringComparison.OrdinalIgnoreCase))
                    .Order(CliOrder)
                    .Select(s => new MeshSidebarCli(s, open(s), online ? stop?.Invoke(s) : null, online && s.Streamable ? openHere?.Invoke(s) : null)
                        { Viewers = viewers?.Invoke(s.Key) ?? [], MachineName = name })],
                    online && login.Length > 0 && signedIn.Contains(login, StringComparer.OrdinalIgnoreCase) ? add?.Invoke(machine, login) : null,
                    said is not null && said.TryGetValue(SaidKey(machine, login), out var line) ? line : null)))
                .Select(p => p.Item2 with { Published = p.Item1, UsageStale = p.Item1 is { } u ? UsageStale(u, staleSeconds) : null, Symbols = symbols,
                    Machine = machine, Expansion = expansion, Status = StatusOf(p.Item2.Login, roster), SignedInThere = SignedInThere(p.Item2.Login, roster) })
                .ToList();
            var pc = Pc(machine, name, here, hereName, resources, stats, staleSeconds);
            list.Add(new(machine, name, problem, note, placed, pc, mirror, Tint(machine, here is null ? every : every.Append(here)),
                colours.TryGetValue(machine, out var colour) ? colour : null, expansion));
        }
        return list;
    }

    /// <summary>How a machine's logins are listed by default (M.ORCH-T3540), as that machine's own section lists its tabs
    /// (LoginScope.Tabs, M.ORCH-T752): by the name each shows, case-insensitive, ties by email; the API key's person after them
    /// (M.ORCH-T906) and the CLIs with no login last. <see cref="ArrangeLogins"/> then applies the order people moved them into.</summary>
    public static IReadOnlyList<string> LoginOrder(IEnumerable<string> logins, Func<string, string> nameOf) =>
        [.. logins
            .OrderBy(l => l.Length == 0)
            .ThenBy(l => Billing.ApiKeyPerson.Is(l))
            .ThenBy(nameOf, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l, StringComparer.OrdinalIgnoreCase)];

    /// <summary><paramref name="logins"/> (as listed by default) laid out by the order the people of the mesh moved them into
    /// (M.ORCH-T2947): <see cref="TabOrder.Arrange"/> over each login's shared <c>sidebar/login-order/{machine}|{login}</c> key, so a
    /// login moved on one node sits there on every node; a login no one moved, and the unnamed one, keep their slots.</summary>
    public static IReadOnlyList<string> ArrangeLogins(string machine, IReadOnlyList<string> logins, MeshNodeExpansion? expansion) =>
        expansion is null ? logins
            : TabOrder.Arrange(logins, login => login.Length > 0 ? login : null, login => expansion.LoginOrder(machine, login));

    /// <summary>Shares a move of <paramref name="moved"/> among <paramref name="machine"/>'s logins, now listed as
    /// <paramref name="logins"/> (M.ORCH-T2947): writes the order keys <see cref="TabOrder.Moved"/> picks, one row when the move fits
    /// between its neighbours' keys, so every node lists that machine's logins the same way. <paramref name="globalEmail"/> is
    /// <paramref name="machine"/>'s global login when this is that machine, listed by its email as every node lists it (M.ORCH-T3552).</summary>
    public static void MoveLogin(string machine, IReadOnlyList<string> logins, string moved, MeshNodeExpansion expansion, string? globalEmail = null)
    {
        var keys = logins.Select(l => l.Length > 0 ? l.ToLowerInvariant() : null).ToList();
        foreach (var (login, order) in TabOrder.Moved(keys, moved.ToLowerInvariant(), l => expansion.LoginOrder(machine, l, globalEmail)))
            expansion.SetLoginOrder(machine, login, order);
    }

    /// <summary>How a login's CLIs are listed under it (M.ORCH-T2913): the mesh-wide tab rule (<see cref="TabOrder"/>), so every
    /// repo family's CLIs (Dissertation.*, REA.*, GTFO.*) sit together, each family by start time, the same on every node.</summary>
    public static readonly IComparer<WallSession> CliOrder = Comparer<WallSession>.Create((a, b) =>
        TabOrder.Compare(new TabOrder.Place(a.Login, a.StartedUtc, a.Key, a.Repo), new TabOrder.Place(b.Login, b.StartedUtc, b.Key, b.Repo)));

    /// <summary>A login's published name and usage (M.ORCH-T2814): the figures from <paramref name="machine"/>'s own row for it when
    /// that has some, else the freshest figures any node published; with no figures anywhere, the name alone (a node publishes its
    /// name before its usage is known, M.ORCH-T3540). The name is that row's, else <paramref name="machine"/>'s, else the freshest
    /// any node published, so a login known on any node shows by its name everywhere; null when none published anything.</summary>
    public static MeshLogins.Usage? Published(string login, string machine, IReadOnlyList<MeshLogins.Row> rows)
    {
        if (login.Length == 0) return null;
        var mine = rows.Where(r => r.Usage is not null && r.Login.Equals(login, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => !r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).ThenBy(r => r.Usage!.AgeSeconds)
            .Select(r => r.Usage!).ToList();
        var chosen = mine.FirstOrDefault(u => u.WeeklyPercent is not null || u.FiveHourPercent is not null) ?? mine.FirstOrDefault();
        return chosen is { DisplayName: null or "" } && mine.Select(u => u.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) is { } name
            ? chosen with { DisplayName = name } : chosen;
    }

    /// <summary>A login's status on its machine (M.ORCH-T3541): what that machine published for it, else signed out when its row there
    /// says so, else null (unknown: a node or schema older than <see cref="MeshLogins.StatusSchemaVersion"/>, or a CLI's login with no
    /// row there, or a roster row with no status, whose flag says nothing, M.ORCH-T3548).</summary>
    public static string? StatusOf(string login, IReadOnlyList<MeshLogins.Row> roster) =>
        roster.FirstOrDefault(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is not { } row ? null
            : row.Usage?.Status is { Length: > 0 } status ? status
            : row.SignedIn || row.IsRoster ? null : MeshLogins.StatusSignedOut;

    /// <summary>Whether a login is signed in on its machine, so its row there draws bars (M.ORCH-T3556): that machine's own row
    /// published figures for it (a node publishes them only while signed in), else that row is signed in, not a roster row and not
    /// published as signed out; a CLI's login with no row there is taken as signed in.</summary>
    public static bool SignedInThere(string login, IReadOnlyList<MeshLogins.Row> roster) =>
        roster.FirstOrDefault(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is not { } row
        || row.Usage is { WeeklyPercent: not null } or { FiveHourPercent: not null }
        || row.SignedIn && !row.IsRoster && row.Usage?.Status != MeshLogins.StatusSignedOut;

    /// <summary>Why a published usage reading is greyed ("Published 12 min ago"), or null while it's within
    /// <paramref name="staleSeconds"/> (0: never stale).</summary>
    public static string? UsageStale(MeshLogins.Usage usage, int staleSeconds) =>
        staleSeconds <= 0 || usage.AgeSeconds <= staleSeconds ? null : $"Published {Age(usage.AgeSeconds)} ago";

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

    /// <summary>Why a Resources reading <paramref name="ageSeconds"/> old is greyed ("Omni's Resources reading is 12 min old"), or null while
    /// it's within <paramref name="staleSeconds"/> (0: never stale).</summary>
    public static string? Stale(string name, int ageSeconds, int staleSeconds) =>
        staleSeconds <= 0 || ageSeconds <= staleSeconds ? null : $"{name}'s Resources reading is {Age(ageSeconds)} old";

    /// <summary>"12 s", "4 min", "3 h".</summary>
    public static string Age(int seconds) => seconds >= 7200 ? $"{seconds / 3600} h" : seconds >= 120 ? $"{seconds / 60} min" : $"{seconds} s";

    /// <summary>The stale-copy label every other machine's group carries once this dashboard's last good read of the mesh
    /// (<paramref name="readUtc"/>) is older than <paramref name="staleSeconds"/> (M.ORCH-T2655): "Stale: as last read at 14:02, 4 min
    /// ago". Null while fresh, before any read, or with 0 (never labelled).</summary>
    public static string? Mirror(DateTime? readUtc, DateTime nowUtc, int staleSeconds)
    {
        if (readUtc is not { } read || staleSeconds <= 0) return null;
        var age = (int)Math.Max(0, (nowUtc - read).TotalSeconds);
        return age <= staleSeconds ? null : $"Stale: as last read at {read.ToLocalTime():HH:mm}, {Age(age)} ago";
    }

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
