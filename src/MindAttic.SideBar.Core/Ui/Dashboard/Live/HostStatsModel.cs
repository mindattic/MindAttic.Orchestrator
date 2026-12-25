using System.Globalization;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Ui.Dashboard.Live;

/// <summary>
/// The menu bar's and sidebar's host readout (M.ORCH-T1499, M.ORCH-T3688): this machine's own drives and RAM, not any login's, read
/// off the UI thread with each refresh (<see cref="ReadDrives"/>, <see cref="ReadRam"/>) and applied on it (<see cref="Apply"/>), plus
/// every mesh node's RAM and CPU (<see cref="SetNodes"/>). The words each readout shows are worked out here, so any UI shows the same.
/// <see cref="Current"/> is what a host publishes as the hostStats slice (<see cref="IUiSliceSource"/>, M.ORCH-T3772).
/// </summary>
public sealed class HostStatsModel : IUiSliceSource
{
    private volatile HostStatsSlice current = HostStatsSlice.Empty;

    /// <summary>What was applied last.</summary>
    public HostStatsSlice Current => current;

    /// <summary>Raised after <see cref="Apply"/> or <see cref="SetNodes"/>, on the caller's thread.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.HostStats;

    object IUiSliceSource.Slice() => current;

    /// <summary>Every ready local drive, fixed or removable (M.ORCH-T2169, M.ORCH-T2687), found anew on each call rather than from a
    /// fixed list, so one added or removed later just appears or disappears. Reads the disk: call it off the UI thread.</summary>
    public static IReadOnlyList<DriveStat> ReadDrives() =>
        [.. DiskWatch.LocalRoots().Select(root => new DriveStat(root, DiskWatch.Read([root]) is [{ } drive, ..] ? drive.FreeGb : 0, DiskWatch.UsedPercent(root)))];

    /// <summary><paramref name="volume"/> as <see cref="ReadDrives"/> gives it.</summary>
    internal static DriveStat DriveOf(DiskVolumes.Volume volume) =>
        new(volume.Letter + "\\", volume.Free / (1024.0 * 1024 * 1024), volume.Size > 0 ? 100.0 * (1 - (double)volume.Free / volume.Size) : null);

    /// <summary>This machine's RAM in use and free right now; null when Windows can't say.</summary>
    public static (double UsedPercent, double FreeGb)? ReadRam() => MachineHealth.Ram();

    /// <summary>The members connected to this host now, by email (hub phase 1, M.ORCH-T1640), from the gateway's members-seen.json;
    /// empty unless this machine is the host. Never throws.</summary>
    public static IReadOnlyList<string> ReadConnectedMembers(Settings.OrchestratorSettings? settings)
    {
        try
        {
            if (!Setup.MachineTopology.Current.IsHost) return [];
            var minutes = settings?.MemberConnectedMinutes ?? Settings.OrchestratorSettings.DefaultMemberConnectedMinutes;
            return Term.TermMemberKeys.Connected(DateTime.UtcNow, TimeSpan.FromMinutes(Math.Max(0.1, minutes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Takes this machine's latest readings; the nodes stay as they were, and so does the daemon's state when
    /// <paramref name="daemonRunning"/> is null.</summary>
    public HostStatsSlice Apply(IReadOnlyList<DriveStat> drives, (double UsedPercent, double FreeGb)? ram, MemoryState? memory,
        bool allocatePaused, DiskHold? diskHold, IReadOnlyList<string> connectedMembers, bool? daemonRunning = null) =>
        Set(current with
        {
            Drives = drives, RamUsedPercent = ram?.UsedPercent, RamFreeGb = ram?.FreeGb, Memory = memory,
            AllocatePaused = allocatePaused, DiskHold = diskHold, ConnectedMembers = connectedMembers,
            DaemonRunning = daemonRunning ?? current.DaemonRunning,
        });

    /// <summary>Takes every mesh node's latest <c>mesh_resources</c> row, by machine; none (outside a mesh) clears them.</summary>
    public HostStatsSlice SetNodes(IEnumerable<MeshResources.Row>? rows) =>
        Set(current with
        {
            Nodes = rows is null ? [] : [.. rows.Select(NodeHostStats.From).OrderBy(n => n.Machine, StringComparer.OrdinalIgnoreCase)],
        });

    private HostStatsSlice Set(HostStatsSlice next)
    {
        current = next;
        Changed?.Invoke();
        return next;
    }

    /// <summary><paramref name="machine"/>'s RAM and CPU; null when no row for it has been read.</summary>
    public NodeHostStats? Node(string machine) =>
        current.Nodes.FirstOrDefault(n => string.Equals(n.Machine, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Physical RAM free right now (M.ORCH-T2686): "31.3 GB (5%) Free". Empty before the first read, or when Windows can't say.</summary>
    public string RamUtilizationText => current is { RamUsedPercent: { } p, RamFreeGb: { } free } ? RamFreeLine(free, 100 - p) : "";

    /// <summary>A Resources RAM row's words, this machine's or another mesh machine's: free GB to one decimal and free percent whole,
    /// "31.3 GB (5%) Free" (M.ORCH-T2686).</summary>
    public static string RamFreeLine(double freeGb, double freePercent) =>
        $"{Math.Max(0, freeGb).ToString("0.0", CultureInfo.InvariantCulture)} GB ({Math.Clamp(freePercent, 0, 100).ToString("0", CultureInfo.InvariantCulture)}%) Free";

    /// <summary>RAM's own usage bar (M.ORCH-T1875): 0 before the first read.</summary>
    public double RamUsedPercent => Math.Max(0, current.RamUsedPercent ?? 0);

    /// <summary>The RAM readout while the memory guard (M.ORCH-T1498) is at ok; empty otherwise.</summary>
    public string RamCalmText => current.Memory is { Level: > MemoryLevel.Ok } ? "" : RamUtilizationText;

    /// <summary>The RAM readout and the guard's level while it holds new work (tight); empty otherwise.</summary>
    public string RamWarnText => current.Memory is { Level: MemoryLevel.Tight } ? $"{RamUtilizationText} · holding new work".TrimStart(' ', '·') : "";

    /// <summary>The RAM readout and the guard's level while it sheds subagents or refuses tool calls; empty otherwise.</summary>
    public string RamBadText => current.Memory is { Level: >= MemoryLevel.Critical } m ? $"{RamUtilizationText} · RAM {m.Key}".TrimStart(' ', '·') : "";

    /// <summary>The sidebar's RAM row value while the guard holds new work: the readout only (M.ORCH-T2703).</summary>
    public string RamWarnValue => current.Memory is { Level: MemoryLevel.Tight } ? RamUtilizationText : "";

    /// <summary>The sidebar's RAM row value while the guard sheds work or refuses tool calls (M.ORCH-T2703).</summary>
    public string RamBadValue => current.Memory is { Level: >= MemoryLevel.Critical } ? RamUtilizationText : "";

    /// <summary>The sidebar's resource line's warning part (M.ORCH-T2703): the memory guard holding new work.</summary>
    public string ResourceWarnMessage => current.Memory is { Level: MemoryLevel.Tight } ? "Holding new work" : "";

    /// <summary>The same line's bad part: the memory guard past tight, then the disk floor's hold, joined with " · ".</summary>
    public string ResourceBadMessage => string.Join(" · ", new[]
    {
        current.Memory is { Level: >= MemoryLevel.Critical } m ? $"RAM {m.Key}" : "",
        DiskHoldText,
    }.Where(s => s.Length > 0));

    /// <summary>" · " between the line's two parts when both show, else nothing.</summary>
    public string ResourceSeparator => ResourceWarnMessage.Length > 0 && ResourceBadMessage.Length > 0 ? " · " : "";

    /// <summary>Whether the resource-message line shows at all.</summary>
    public bool HasResourceMessages => ResourceWarnMessage.Length > 0 || ResourceBadMessage.Length > 0;

    /// <summary>That line's tooltip: the disk hold's when it's the disk holding, else the memory guard's.</summary>
    public string ResourceMessagesToolTip => current.DiskHold is not null && current.Memory is not { Level: > MemoryLevel.Ok } ? DiskHoldToolTip : RamToolTip;

    /// <summary>What the RAM readout's tooltip says: the use, and what the memory guard is doing about it.</summary>
    public string RamToolTip => current.Memory switch
    {
        null => "Physical RAM in use on this machine.",
        { Level: MemoryLevel.Ok } m => $"Physical RAM in use on this machine ({m.Reading.Describe()}). The memory guard holds new work under {m.Lines.TightGb:0.#} GB free.",
        { Level: MemoryLevel.Tight } m => $"{m.Reading.Describe()}: no new subagents, CLIs or test runs start; running work finishes. New work resumes once it's {m.Lines.TightGb + m.Lines.ResumeMarginGb:0.#} GB free for a minute.",
        { Level: MemoryLevel.Critical } m => $"{m.Reading.Describe()}: nothing new starts, and the newest /allocate subagent is stopped each minute (its ticket requeued) until it recovers.",
        var m => $"{m.Reading.Describe()}: every agent's tool calls are refused so turns end, until memory recovers. Close what you can.",
    };

    /// <summary>The banner while the disk floor (M.ORCH-T1679/T1692) holds new work: which drive and how little is free. Empty otherwise.</summary>
    public string DiskHoldText => DiskHoldLine(current.DiskHold);

    public static string DiskHoldLine(DiskHold? hold) => hold is null ? ""
        : $"Disk full · holding new work ({hold.Drive.Root} {hold.Drive.FreeGb.ToString("0.0", CultureInfo.InvariantCulture)} GB free)";

    /// <summary>What the disk banner's tooltip says: why nothing new starts and how much space lifts it.</summary>
    public string DiskHoldToolTip => current.DiskHold is { } h
        ? $"{h.Why}: no new subagents, CLIs, tickets or test runs start until then. orchestrator disk-cleanup frees agent temp; the floor is the Disk floor setting in MindAttic Vault's Orchestrator page."
        : "";

    /// <summary>The banner while allocation is paused globally (M.ORCH-T1491); empty while it's on.</summary>
    public string AllocatePausedText => AllocatePausedLine(current.AllocatePaused);

    public static string AllocatePausedLine(bool paused) => paused ? Scheduling.Allocate.PausedGlobally : "";

    /// <summary>The host's chip (M.ORCH-T1640): "2 members connected"; empty when none is.</summary>
    public string ConnectedMembersText => ConnectedMembersLine(current.ConnectedMembers);

    public static string ConnectedMembersLine(IReadOnlyList<string> members) => members.Count switch
    {
        0 => "",
        1 => "1 member connected",
        var n => $"{n} members connected",
    };

    /// <summary>Who they are, for the chip's tooltip.</summary>
    public string ConnectedMembersToolTip => current.ConnectedMembers.Count == 0 ? ""
        : $"Connected to this host from their own PCs: {string.Join(", ", current.ConnectedMembers)}. They watch their org's shared CLIs, read-only " +
          "(orchestrator machine members lists every invited member; orchestrator machine revoke cuts one off).";
}
