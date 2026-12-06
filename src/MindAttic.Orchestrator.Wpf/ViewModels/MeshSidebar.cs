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
    /// <summary>Its title without the CLI's status glyph or login-initials prefix (M.ORCH-T2847), else its repo, else its id.</summary>
    public string Title => MeshSidebar.DropMachinePrefix(Session.Name, MachineName) ?? (!string.IsNullOrWhiteSpace(Session.Repo) ? Session.Repo! : Session.Id);

    /// <summary>The name of the machine whose section lists it (M.ORCH-T3351): a "SnowCrash: General" title shows as "General" there.</summary>
    public string MachineName { get; init; } = "";
    public string ToolTip => (Session.CanInteract ? "Open and type into " : "Watch ") + $"{Title} ({Session.State})"
        + (ActivityWord.Length > 0 ? $". {ActivityWord}" : "");

    /// <summary>Its badge as a local CLI row draws it (M.ORCH-T2847), from <see cref="WallSession.ShownActivity"/>: none while
    /// unknown, never idle.</summary>
    public string? Activity => Session.ShownActivity;
    public bool ShowsBusyBadge => Activity == Term.TermActivity.Busy;
    public bool ShowsIdleBadge => Activity == Term.TermActivity.Idle;
    public bool ShowsAskingBadge => Activity == Term.TermActivity.Asking;
    /// <summary>Inside the busy ring, the CLI plus its running subagents, as a local row counts them.</summary>
    public string WorkCountText => MainViewModel.CountText(1 + Math.Max(0, Session.Subagents));
    public string WorkWord => MainViewModel.ThinkingWordOf(1, Math.Max(0, Session.Subagents));
    public string ActivityWord => ShowsAskingBadge ? "Blocked waiting on you" : ShowsBusyBadge ? "Busy" : ShowsIdleBadge ? "Idle" : "";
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
/// <para>It also holds the two other shared shapes of a machine's group (M.ORCH-T2947): each repo-family group's expanded state
/// (<c>sidebar/family/{machine}|{login}|{family}</c>, <see cref="FamilyChanged"/>) and where each login sits among its machine's
/// logins (<c>sidebar/login-order/{machine}|{login}</c>, a fractional order key as a JSON string, <see cref="LoginOrderChanged"/>).</para></summary>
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
                else if (FamilyNode(change.Key) is { } family) FamilyChanged?.Invoke(this, family);
                else if (OrderNode(change.Key) is { } machine) LoginOrderChanged?.Invoke(this, machine);
            };
    }

    /// <summary>A node's shared row changed: its machine, and its login (null for the machine's pane).</summary>
    public event EventHandler<(string Machine, string? Login)>? Changed;

    /// <summary>A repo-family group's shared row changed: its machine, login and family (M.ORCH-T2947).</summary>
    public event EventHandler<(string Machine, string Login, string Family)>? FamilyChanged;

    /// <summary>Where a login sits in a machine's group changed: that machine (M.ORCH-T2947).</summary>
    public event EventHandler<string>? LoginOrderChanged;

    public bool IsExpanded(string machine, string login) => Shared(machine, login) ?? true;

    /// <summary>What was last chosen for the login node, null when nothing was.</summary>
    public bool? Shared(string machine, string login) => Read(MeshUiKeys.SidebarExpand(Key(machine), Key(login)));

    public void Set(string machine, string login, bool open) => Write(MeshUiKeys.SidebarExpand(Key(machine), Key(login)), open);

    public bool IsNodeExpanded(string machine) => Read(MeshUiKeys.SidebarExpandNode(Key(machine))) ?? true;

    public void SetNode(string machine, bool open) => Write(MeshUiKeys.SidebarExpandNode(Key(machine)), open);

    /// <summary>Whether the repo family <paramref name="family"/> under <paramref name="machine"/>'s <paramref name="login"/> is
    /// expanded (M.ORCH-T2947); one no one has toggled is.</summary>
    public bool IsFamilyExpanded(string machine, string login, string family) =>
        Read(MeshUiKeys.SidebarFamily(Key(machine), Key(login), Key(family))) ?? true;

    public void SetFamily(string machine, string login, string family, bool open) =>
        Write(MeshUiKeys.SidebarFamily(Key(machine), Key(login), Key(family)), open);

    /// <summary>The order key <paramref name="login"/> sits at among <paramref name="machine"/>'s logins (M.ORCH-T2947); null when
    /// no one has moved it.</summary>
    public string? LoginOrder(string machine, string login) => TabOrder.OrderFrom(Raw(MeshUiKeys.SidebarLoginOrder(Key(machine), Key(login))));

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

    /// <summary>The family group a <c>sidebar/family</c> key names; null for any other key.</summary>
    internal static (string Machine, string Login, string Family)? FamilyNode(string key)
    {
        var prefix = MeshUiKeys.Sidebar + "family/";
        return key.StartsWith(prefix, StringComparison.Ordinal) && key[prefix.Length..].Split('|') is [var machine, var login, var family]
            ? (machine, login, family) : null;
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
    MeshLogins.Usage? Published = null, string? UsageStale = null, bool Symbols = true, string Machine = "", MeshNodeExpansion? Expansion = null)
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

    private IReadOnlyList<MeshSidebarFamily>? families;

    /// <summary>Its CLIs in their repo-family groups (M.ORCH-T2913, M.ORCH-T2947), in <see cref="Clis"/>' order (the tab rule keeps a
    /// family together), each group's expanded state shared through <see cref="Expansion"/>.</summary>
    public IReadOnlyList<MeshSidebarFamily> Families => families ??= MeshSidebar.Families(Machine, Login, Clis, Expansion);

    /// <summary>Re-reads the expanded state of its family group <paramref name="family"/> after its shared row changed on another node.</summary>
    internal void RefreshFamily(string family)
    {
        foreach (var group in Families.Where(f => f.Family.Equals(family, StringComparison.OrdinalIgnoreCase))) group.RefreshExpanded();
    }

    /// <summary>Every other mesh node that has one of its CLIs on screen (M.ORCH-T2962), one mark per node.</summary>
    public IReadOnlyList<PresenceMark> Viewers => [.. Clis.SelectMany(c => c.Viewers).DistinctBy(v => v.Machine).OrderBy(v => v.Machine, StringComparer.OrdinalIgnoreCase)];
    public bool HasViewers => Clis.Any(c => c.HasViewers);

    /// <summary>The name the login's own node published, else this dashboard's own name for it (its tab's), else the email's part
    /// before the @ (M.ORCH-T2773: never a raw email in the tree), else "Unknown login".</summary>
    public string Name => Published?.DisplayName is { Length: > 0 } published ? published
        : Tab?.TabFaceTitle is { Length: > 0 } name ? name
        : LoginLook.DefaultAlias(Login) is { Length: > 0 } alias ? alias : Login.Length > 0 ? Login : "Unknown login";
    public bool HasUsage => HasPublished || Tab is not null;
    public bool HasPublished => Published is not null;
    /// <summary>Whether the bars bind to this dashboard's own tab: only when nothing was published.</summary>
    public bool ShowsTabUsage => Published is null && Tab is not null;
    public double WeeklyPercent => Math.Max(0, Published?.WeeklyPercent ?? 0);
    public double FiveHourPercent => Math.Max(0, Published?.FiveHourPercent ?? 0);
    public System.Windows.Media.Brush WeeklyBrush => MainViewModel.BandBrush(Published?.WeeklyPercent);
    public System.Windows.Media.Brush FiveHourBrush => MainViewModel.BandBrush(Published?.FiveHourPercent);
    public string SigmaLabel => Symbols ? "Σ" : "wk";
    public string LambdaLabel => Symbols ? "λ" : "5h";
    public bool IsUsageStale => UsageStale is not null;
    public double UsageOpacity => IsUsageStale ? 0.5 : 1.0;
    /// <summary>The bars' figures and resets as published, or why they're greyed.</summary>
    public string UsageToolTip => Published is not { } p ? Login
        : $"Weekly {Percent(p.WeeklyPercent)}{Resets(p.WeeklyResetsUtc)}; 5-hour {Percent(p.FiveHourPercent)}{Resets(p.FiveHourResetsUtc)}"
          + (UsageStale is { } stale ? $". {stale}" : "");
    internal string UsageKey => $"{(Published is { } p ? p with { AgeSeconds = 0 } : null)}|{UsageStale}|{Symbols}";

    private static string Percent(double? percent) => percent is { } p ? $"{p:0}% used" : "not known";
    private static string Resets(DateTime? utc) => utc is { } r ? $", resets {r.ToLocalTime():ddd HH:mm}" : "";
    /// <summary>The login's stripe, the same colour as its own node in this machine's tree; muted when this machine has no tab for it.</summary>
    public System.Windows.Media.Brush? Stripe => Tab?.TabBrush ?? System.Windows.Application.Current?.TryFindResource("MaMuted") as System.Windows.Media.Brush;
    public bool CanAdd => Add is not null;
    public string AddToolTip => $"Start a CLI on {Login} on that machine";
    public string SaidText => Said ?? "";
}

/// <summary>One repo family's CLIs under a login (M.ORCH-T2947): <see cref="Family"/> is <see cref="TabOrder.Family"/> (empty for CLIs in
/// no repo), <see cref="Name"/> its prefix as the first CLI's repo spells it. Whether it is expanded is shared by every mesh node through
/// <see cref="Expansion"/> (<c>sidebar/family/{machine}|{login}|{family}</c>); one no one has toggled is expanded.</summary>
public sealed record MeshSidebarFamily(string Machine, string Login, string Family, string Name, IReadOnlyList<MeshSidebarCli> Clis,
    MeshNodeExpansion? Expansion = null) : IExpandableNode, System.ComponentModel.INotifyPropertyChanged
{
    private bool expanded = true;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether its CLIs show; a group with no family (or a login or machine no key can hold) is kept only here.</summary>
    public bool IsExpanded
    {
        get => Family.Length > 0 && Login.Length > 0 && Expansion is { } e ? e.IsFamilyExpanded(Machine, Login, Family) : expanded;
        set
        {
            if (IsExpanded == value) return;
            expanded = value;
            if (Family.Length > 0 && Login.Length > 0) Expansion?.SetFamily(Machine, Login, Family, value);
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    /// <summary>Whether the sidebar draws its collapsible header row (M.ORCH-T3169): a group of CLIs in no repo has none, its
    /// CLIs sitting straight under the login.</summary>
    public bool HasHeader => Family.Length > 0;

    /// <summary>Re-reads <see cref="IsExpanded"/> after its shared row changed on another node.</summary>
    internal void RefreshExpanded() => PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
}

/// <summary>One repo family's panes under one of this machine's own login nodes (M.ORCH-T3169), the local twin of
/// <see cref="MeshSidebarFamily"/>: its expanded state is the same shared key (<c>sidebar/family/{machine}|{login}|{family}</c>)
/// through <see cref="MainViewModel.MeshExpansion"/>, so collapsing it here collapses it on every node's copy of this machine's
/// tree. A group with no family (the Launcher, a CLI in no repo) has no header and always shows.</summary>
public sealed class SidebarPaneFamily : IExpandableNode, System.ComponentModel.INotifyPropertyChanged
{
    private readonly MainViewModel owner;
    private bool expanded = true;

    public SidebarPaneFamily(MainViewModel owner, string family, string name, IReadOnlyList<TerminalPaneViewModel> panes)
    {
        this.owner = owner;
        Family = family;
        Name = name;
        Panes = panes;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary><see cref="TabOrder.Family"/> of its panes' repo; empty for none.</summary>
    public string Family { get; }
    /// <summary>Its prefix as its first pane's repo spells it.</summary>
    public string Name { get; }
    public IReadOnlyList<TerminalPaneViewModel> Panes { get; }
    public bool HasHeader => Family.Length > 0;

    public bool IsExpanded
    {
        get => !HasHeader || (owner.FamilyScope is { } s ? owner.MeshExpansion.IsFamilyExpanded(s.Machine, s.Login, Family) : expanded);
        set
        {
            if (!HasHeader || IsExpanded == value) return;
            expanded = value;
            if (owner.FamilyScope is { } s) owner.MeshExpansion.SetFamily(s.Machine, s.Login, Family, value);
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    /// <summary>Re-reads <see cref="IsExpanded"/> after its shared row changed on another node.</summary>
    internal void RefreshExpanded() => PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));

    /// <summary><paramref name="panes"/> (in their own order) cut into runs of one repo family each, as
    /// <see cref="MeshSidebar.Families"/> cuts another machine's CLIs.</summary>
    public static IReadOnlyList<SidebarPaneFamily> Cut(MainViewModel owner, IEnumerable<TerminalPaneViewModel> panes)
    {
        var list = new List<SidebarPaneFamily>();
        var run = new List<TerminalPaneViewModel>();
        string? family = null;
        void Close()
        {
            if (run.Count == 0) return;
            var repo = (run[0].Request.IsMenu ? "" : run[0].Request.Repo ?? "").Trim();
            var dot = repo.IndexOf('.');
            list.Add(new(owner, family!, dot > 0 ? repo[..dot] : repo, [.. run]));
            run.Clear();
        }
        foreach (var pane in panes)
        {
            var f = pane.Request.IsMenu ? "" : TabOrder.Family(pane.Request.Repo);
            if (family is not null && f != family) Close();
            family = f;
            run.Add(pane);
        }
        Close();
        return list;
    }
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

/// <summary>Another mesh machine's pane in the sidebar, titled <see cref="Name"/> ("Omni", M.ORCH-T2674): under a Users heading its
/// signed-in logins and their CLIs, and under a Resources heading its drives and RAM when it publishes them (<see cref="Pc"/>).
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
    /// machine's logins are those signed in there and any its gateway lists a CLI for; a CLI with no login goes under "Unknown login".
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
            var signedIn = rows.Where(r => r.SignedIn && r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).Select(r => r.Login).ToList();
            var logins = signedIn
                .Concat(sessions.Select(s => s.Login ?? ""))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l.Length == 0)
                .ThenBy(l => l, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var placed = ArrangeLogins(machine, logins, expansion)
                .Select(login => (Published(login, machine, rows), new MeshSidebarLogin(login, login.Length == 0 ? null : tabOf(login), [.. sessions
                    .Where(s => (s.Login ?? "").Equals(login, StringComparison.OrdinalIgnoreCase))
                    .Order(CliOrder)
                    .Select(s => new MeshSidebarCli(s, open(s), online ? stop?.Invoke(s) : null, online && s.Streamable ? openHere?.Invoke(s) : null)
                        { Viewers = viewers?.Invoke(s.Key) ?? [], MachineName = name })],
                    online && login.Length > 0 && signedIn.Contains(login, StringComparer.OrdinalIgnoreCase) ? add?.Invoke(machine, login) : null,
                    said is not null && said.TryGetValue(SaidKey(machine, login), out var line) ? line : null)))
                .Select(p => p.Item2 with { Published = p.Item1, UsageStale = p.Item1 is { } u ? UsageStale(u, staleSeconds) : null, Symbols = symbols,
                    Machine = machine, Expansion = expansion })
                .ToList();
            var pc = Pc(machine, name, here, hereName, resources, stats, staleSeconds);
            list.Add(new(machine, name, problem, note, placed, pc, mirror, Tint(machine, here is null ? every : every.Append(here)),
                colours.TryGetValue(machine, out var colour) ? colour : null, expansion));
        }
        return list;
    }

    /// <summary><paramref name="logins"/> (as listed by default) laid out by the order the people of the mesh moved them into
    /// (M.ORCH-T2947): <see cref="TabOrder.Arrange"/> over each login's shared <c>sidebar/login-order/{machine}|{login}</c> key, so a
    /// login moved on one node sits there on every node; a login no one moved, and the unnamed one, keep their slots.</summary>
    public static IReadOnlyList<string> ArrangeLogins(string machine, IReadOnlyList<string> logins, MeshNodeExpansion? expansion) =>
        expansion is null ? logins
            : TabOrder.Arrange(logins, login => login.Length > 0 ? login : null, login => expansion.LoginOrder(machine, login));

    /// <summary>Shares a move of <paramref name="moved"/> among <paramref name="machine"/>'s logins, now listed as
    /// <paramref name="logins"/> (M.ORCH-T2947): writes the order keys <see cref="TabOrder.Moved"/> picks, one row when the move fits
    /// between its neighbours' keys, so every node lists that machine's logins the same way.</summary>
    public static void MoveLogin(string machine, IReadOnlyList<string> logins, string moved, MeshNodeExpansion expansion)
    {
        var keys = logins.Select(l => l.Length > 0 ? l.ToLowerInvariant() : null).ToList();
        foreach (var (login, order) in TabOrder.Moved(keys, moved.ToLowerInvariant(), l => expansion.LoginOrder(machine, l)))
            expansion.SetLoginOrder(machine, login, order);
    }

    /// <summary>A login's CLIs (in the tab rule's order) cut into runs of one repo family each (M.ORCH-T2947).</summary>
    public static IReadOnlyList<MeshSidebarFamily> Families(string machine, string login, IReadOnlyList<MeshSidebarCli> clis, MeshNodeExpansion? expansion)
    {
        var list = new List<MeshSidebarFamily>();
        var run = new List<MeshSidebarCli>();
        string? family = null;
        void Close()
        {
            if (run.Count == 0) return;
            var repo = (run[0].Session.Repo ?? "").Trim();
            var dot = repo.IndexOf('.');
            list.Add(new(machine, login, family!, dot > 0 ? repo[..dot] : repo, [.. run], expansion));
            run.Clear();
        }
        foreach (var cli in clis)
        {
            var f = TabOrder.Family(cli.Session.Repo);
            if (family is not null && f != family) Close();
            family = f;
            run.Add(cli);
        }
        Close();
        return list;
    }

    /// <summary>How a login's CLIs are listed under it (M.ORCH-T2913): the mesh-wide tab rule (<see cref="TabOrder"/>), so every
    /// repo family's CLIs (Dissertation.*, REA.*, GTFO.*) sit together, each family by start time, the same on every node.</summary>
    public static readonly IComparer<WallSession> CliOrder = Comparer<WallSession>.Create((a, b) =>
        TabOrder.Compare(new TabOrder.Place(a.Login, a.StartedUtc, a.Key, a.Repo), new TabOrder.Place(b.Login, b.StartedUtc, b.Key, b.Repo)));

    /// <summary>A login's published name and usage (M.ORCH-T2814): <paramref name="machine"/>'s own row for it when that has some,
    /// else the freshest any node published, so a login known on any node shows by its name everywhere; null when none did.</summary>
    public static MeshLogins.Usage? Published(string login, string machine, IReadOnlyList<MeshLogins.Row> rows)
    {
        if (login.Length == 0) return null;
        var mine = rows.Where(r => r.Usage is not null && r.Login.Equals(login, StringComparison.OrdinalIgnoreCase)).ToList();
        return (mine.FirstOrDefault(r => r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase))
            ?? mine.OrderBy(r => r.Usage!.AgeSeconds).FirstOrDefault())?.Usage;
    }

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
                && l.First.UsageKey == l.Second.UsageKey
                && l.First.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere, c.Activity, c.Session.Subagents, ViewersKey(c)))
                    .SequenceEqual(l.Second.Clis.Select(c => (c.Session.Key, c.Title, c.Session.State, c.CanStop, c.CanOpenHere, c.Activity, c.Session.Subagents, ViewersKey(c))))));

    private static string ViewersKey(MeshSidebarCli cli) => string.Join(",", cli.Viewers.Select(v => $"{v.Machine}={v.Name}={v.Colour}"));
}
