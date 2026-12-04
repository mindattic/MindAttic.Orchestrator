using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using MindAttic.Orchestrator.Activity;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One drive's own usage bar (M.ORCH-T2169, beside the menu bar's drive letters): every ready local drive, fixed or removable (M.ORCH-T2687),
/// found on this machine gets one, discovered anew each refresh rather than a fixed list, so a drive added or removed
/// later just appears or disappears.</summary>
public sealed class DriveStatusViewModel
{
    public DriveStatusViewModel(string root, double freeGb, double? usedPercent, IReadOnlyList<string>? aliases = null)
    {
        Label = root.TrimEnd('\\', '/');
        var free = usedPercent is { } used ? $" ({Math.Clamp(100 - used, 0, 100).ToString("0", CultureInfo.InvariantCulture)}%)" : "";
        FreeText = $"{freeGb.ToString("0.00", CultureInfo.InvariantCulture)} GB{free} free";
        UsedPercent = Math.Max(0, usedPercent ?? 0);
        UsedBrush = MainViewModel.BandBrush(usedPercent);
        var also = aliases is { Count: > 0 } ? $" ({string.Join(", ", aliases)} {(aliases.Count == 1 ? "is a folder" : "are folders")} on it)" : "";
        ToolTip = $"Free space on {Label}{also}";
        Key = $"{root}|{freeGb:0.00}|{usedPercent}|{also}";
    }

    /// <summary>The drive's own letter, "C:".</summary>
    public string Label { get; }
    /// <summary>Free space, two decimals, and the share of the drive it is (M.ORCH-T2222): "16.45 GB (12%) free". The letter
    /// is already in its own column beside the bar.</summary>
    public string FreeText { get; }
    /// <summary>What a screen reader says for the row: the letter as well, since <see cref="FreeText"/> no longer carries it.</summary>
    public string SpokenText => $"{Label} {FreeText}";
    /// <summary>This bar's own value (M.ORCH-T1875): the same MaProgressBar the login strip's Sigma/Lambda bars use. 0
    /// when it can't be read, so the bar just sits empty rather than binding to null.</summary>
    public double UsedPercent { get; }
    /// <summary>That bar's colour: the same band <see cref="MainViewModel.BandBrush"/> already gives the Sigma/Lambda bars.</summary>
    public Brush UsedBrush { get; }
    /// <summary>What the bar and its free-space text say in their tooltip.</summary>
    public string ToolTip { get; }
    /// <summary>What names it across refreshes: everything it shows.</summary>
    internal string Key { get; }
}

public sealed partial class MainViewModel
{
    // The menu bar's host readout (M.ORCH-T1499): this machine's own local drives' free space and RAM load, not any
    // login's: read once a refresh (RefreshAsync, every 5s) off the UI thread, alongside the snapshot build, then set
    // here on the root tab only. MainWindow.xaml binds the menu bar to the root tab's DataContext (like OrgStrip), so
    // these figures show the same regardless of which login tab is selected.

    private readonly ObservableCollection<DriveStatusViewModel> driveRows = [];

    /// <summary>Every ready local drive on this machine, fixed or removable (M.ORCH-T2169, M.ORCH-T2687): one bar each, discovered anew at every refresh
    /// rather than from a fixed list, so a drive added or removed later just appears or disappears.</summary>
    public ObservableCollection<DriveStatusViewModel> Drives => driveRows;

    private void ShowDrives(IReadOnlyList<DriveStatusViewModel> rows)
    {
        if (driveRows.Select(r => r.Key).SequenceEqual(rows.Select(r => r.Key), StringComparer.Ordinal)) return;
        driveRows.Clear();
        foreach (var row in rows) driveRows.Add(row);
    }

    private double? ramUtilizationPercent;
    private double? ramFreeGb;

    /// <summary>Physical RAM free right now, Windows' own reading (M.ORCH-T2686): "31.3 GB (5%) Free". Empty before the
    /// first read, or when Windows can't say.</summary>
    public string RamUtilizationText => ramUtilizationPercent is { } p && ramFreeGb is { } free ? RamFreeLine(free, 100 - p) : "";

    /// <summary>A Resources RAM row's words, this machine's or another mesh machine's: free GB to one decimal and free percent
    /// whole, "31.3 GB (5%) Free" (M.ORCH-T2686).</summary>
    internal static string RamFreeLine(double freeGb, double freePercent) =>
        $"{Math.Max(0, freeGb).ToString("0.0", CultureInfo.InvariantCulture)} GB ({Math.Clamp(freePercent, 0, 100).ToString("0", CultureInfo.InvariantCulture)}%) Free";

    /// <summary>RAM's own usage bar (M.ORCH-T1875, beside the menu bar's "RAM" label, upper left).</summary>
    public double RamUsedPercent => Math.Max(0, ramUtilizationPercent ?? 0);

    /// <summary>That bar's colour: the same band <see cref="BandBrush"/> already gives the Sigma/Lambda bars.</summary>
    public Brush RamUsedBrush => BandBrush(ramUtilizationPercent);

    private MemoryState? memory;

    /// <summary>The RAM readout while the memory guard (M.ORCH-T1498) is at ok, in the muted style; empty otherwise.</summary>
    public string RamCalmText => memory is { Level: > MemoryLevel.Ok } ? "" : RamUtilizationText;

    /// <summary>The RAM readout and the guard's level while it holds new work (tight), shown in MaWarn; empty otherwise.</summary>
    public string RamWarnText => memory is { Level: MemoryLevel.Tight } ?$"{RamUtilizationText} · holding new work".TrimStart(' ', '·') : "";

    /// <summary>The RAM readout and the guard's level while it sheds subagents or refuses tool calls, shown in MaBad; empty otherwise.</summary>
    public string RamBadText => memory is { Level: >= MemoryLevel.Critical } m
        ? $"{RamUtilizationText} · RAM {m.Key}".TrimStart(' ', '·') : "";

    /// <summary>The sidebar's RAM row value while the guard holds new work, in MaWarn: the readout only (M.ORCH-T2703), its message
    /// goes on the line under the last bar.</summary>
    public string RamWarnValue => memory is { Level: MemoryLevel.Tight } ? RamUtilizationText : "";

    /// <summary>The sidebar's RAM row value while the guard sheds work or refuses tool calls, in MaBad (M.ORCH-T2703).</summary>
    public string RamBadValue => memory is { Level: >= MemoryLevel.Critical } ? RamUtilizationText : "";

    /// <summary>The sidebar's resource messages, on one line under the last bar (M.ORCH-T2703): the memory guard's warning, MaWarn.</summary>
    public string ResourceWarnMessage => memory is { Level: MemoryLevel.Tight } ? "Holding new work" : "";

    /// <summary>The same line's MaBad part: the memory guard past tight, then the disk floor's hold, joined with " · ".</summary>
    public string ResourceBadMessage => string.Join(" · ", new[]
    {
        memory is { Level: >= MemoryLevel.Critical } m ? $"RAM {m.Key}" : "",
        DiskHoldText,
    }.Where(s => s.Length > 0));

    /// <summary>" · " between the line's two parts when both show, else nothing.</summary>
    public string ResourceSeparator => ResourceWarnMessage.Length > 0 && ResourceBadMessage.Length > 0 ? " · " : "";

    /// <summary>Whether the resource-message line shows at all.</summary>
    public bool HasResourceMessages => ResourceWarnMessage.Length > 0 || ResourceBadMessage.Length > 0;

    /// <summary>That line's tooltip: the disk hold's when it's the disk holding, else the memory guard's.</summary>
    public string ResourceMessagesToolTip => diskHold is not null && memory is not { Level: > MemoryLevel.Ok } ? DiskHoldToolTip : RamToolTip;

    /// <summary>What the RAM readout's tooltip says: the use, and what the memory guard is doing about it.</summary>
    public string RamToolTip => memory switch
    {
        null => "Physical RAM in use on this machine.",
        { Level: MemoryLevel.Ok } m => $"Physical RAM in use on this machine ({m.Reading.Describe()}). The memory guard holds new work under {m.Lines.TightGb:0.#} GB free.",
        { Level: MemoryLevel.Tight } m => $"{m.Reading.Describe()}: no new subagents, CLIs or test runs start; running work finishes. New work resumes once it's {m.Lines.TightGb + m.Lines.ResumeMarginGb:0.#} GB free for a minute.",
        { Level: MemoryLevel.Critical } m => $"{m.Reading.Describe()}: nothing new starts, and the newest /allocate subagent is stopped each minute (its ticket requeued) until it recovers.",
        var m => $"{m.Reading.Describe()}: every agent's tool calls are refused so turns end, until memory recovers. Close what you can.",
    };

    private DiskHold? diskHold;

    /// <summary>The menu bar's banner while the disk floor (M.ORCH-T1679/T1692) holds new work, shown in MaBad beside the free-space
    /// readout: which drive and how little is free. Empty while the disk has room or the floor is off.</summary>
    public string DiskHoldText => DiskHoldLine(diskHold);

    internal static string DiskHoldLine(DiskHold? hold) => hold is null ? ""
        : $"Disk full · holding new work ({hold.Drive.Root} {hold.Drive.FreeGb.ToString("0.0", CultureInfo.InvariantCulture)} GB free)";

    /// <summary>What the banner's tooltip says: why nothing new starts and how much space lifts it.</summary>
    public string DiskHoldToolTip => diskHold is { } h
        ? $"{h.Why}: no new subagents, CLIs, tickets or test runs start until then. orchestrator disk-cleanup frees agent temp; the floor is the Disk floor setting in MindAttic Vault's Orchestrator page."
        : "";

    private bool allocatePaused;

    /// <summary>The menu bar's banner while allocation is paused globally (<c>orchestrator settings --allocate false</c>,
    /// M.ORCH-T1491), shown in MaWarn beside the memory guard's readout: every CLI's /allocate stays recorded, but
    /// orchestrator next hands none of them anything. Empty while it's on.</summary>
    public string AllocatePausedText => AllocatePausedLine(allocatePaused);

    internal static string AllocatePausedLine(bool paused) => paused ? MindAttic.Orchestrator.Scheduling.Allocate.PausedGlobally : "";

    /// <summary>What the banner's tooltip says: why nothing is handed out, and how to resume it.</summary>
    public string AllocatePausedToolTip =>
        "The master switch for /allocate is off: the CLIs that typed /allocate keep it, but orchestrator next hands none of them a ticket. " +
        "orchestrator settings --allocate true resumes it, or the Allocate setting in MindAttic Vault's Orchestrator page.";

    // ── Connected members (hub phase 1, M.ORCH-T1640) ──────────────────────
    // On the host, the org members whose own PCs are connected to its gateway with their member keys: read with the rest of
    // the refresh, off the UI thread (ConnectedMembersNow), from the gateway's members-seen.json. Empty on every other machine.

    private volatile IReadOnlyList<string> connectedMembersRead = [];
    private IReadOnlyList<string> connectedMembers = [];

    /// <summary>The members connected to this host now, by email; empty unless this machine is the host. Never throws.</summary>
    internal static IReadOnlyList<string> ConnectedMembersNow(MindAttic.Orchestrator.Settings.OrchestratorSettings? settings)
    {
        try
        {
            if (!MindAttic.Orchestrator.Setup.MachineTopology.Current.IsHost) return [];
            var minutes = settings?.MemberConnectedMinutes ?? MindAttic.Orchestrator.Settings.OrchestratorSettings.DefaultMemberConnectedMinutes;
            return MindAttic.Orchestrator.Term.TermMemberKeys.Connected(DateTime.UtcNow, TimeSpan.FromMinutes(Math.Max(0.1, minutes)));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
    }

    /// <summary>The menu bar's chip on the host: "2 members connected"; empty when none is (or this isn't the host).</summary>
    public string ConnectedMembersText => ConnectedMembersLine(connectedMembers);

    internal static string ConnectedMembersLine(IReadOnlyList<string> members) => members.Count switch
    {
        0 => "",
        1 => "1 member connected",
        var n => $"{n} members connected",
    };

    /// <summary>Who they are, for the chip's tooltip.</summary>
    public string ConnectedMembersToolTip => connectedMembers.Count == 0 ? ""
        : $"Connected to this host from their own PCs: {string.Join(", ", connectedMembers)}. They watch their org's shared CLIs, read-only " +
          "(orchestrator machine members lists every invited member; orchestrator machine revoke cuts one off).";

    // ── Consent toasts (hub phase 2, M.ORCH-T1641) ─────────────────────────
    // On a member's own PC connected to the host: every HubConsentPollSeconds (Vault), read with the rest of the refresh, off the
    // UI thread (ConsentsNow), the host's consent requests on this member's CLIs; each new one is a toast naming who asks and the
    // command that answers it. No answer within the host's consent wait leaves them watching. Nothing on any other machine.

    private volatile IReadOnlyList<MindAttic.Orchestrator.Sessions.RemoteConsent> consentsRead = [];
    private readonly HashSet<string> consentsToasted = new(StringComparer.Ordinal);
    private MindAttic.Orchestrator.Sessions.GatewayClient? consentClient;
    private DateTime consentsPolledUtc = DateTime.MinValue;

    /// <summary>The host's consent requests waiting on this member, when a look is due; the last ones read otherwise, and none on
    /// any machine but a member's client. Never throws; bounded to a few seconds.</summary>
    internal IReadOnlyList<MindAttic.Orchestrator.Sessions.RemoteConsent> ConsentsNow(MindAttic.Orchestrator.Settings.OrchestratorSettings? settings)
    {
        try
        {
            if (!MindAttic.Orchestrator.Setup.MachineTopology.Current.IsMemberClient) return [];
            var every = TimeSpan.FromSeconds(Math.Max(1, settings?.HubConsentPollSeconds ?? MindAttic.Orchestrator.Settings.OrchestratorSettings.DefaultHubConsentPollSeconds));
            if (DateTime.UtcNow - consentsPolledUtc < every) return consentsRead;
            consentsPolledUtc = DateTime.UtcNow;
            consentClient ??= MindAttic.Orchestrator.Setup.MachineSetup.HostClient();
            if (consentClient is null) return [];
            using var bounded = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return consentClient.ConsentsAsync(bounded.Token).GetAwaiter().GetResult() ?? [];
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Text.Json.JsonException or System.Net.Http.HttpRequestException) { return []; }
    }

    /// <summary>The toast for a consent request: who asks to type into which CLI, and how to answer.</summary>
    internal static (string Title, string Body) ConsentToast(MindAttic.Orchestrator.Sessions.RemoteConsent c) =>
        ($"{c.Viewer} asks to type into your CLI",
         $"Session {c.Session} on the host. orchestrator machine consent {c.Id} allow (or deny). No answer by {c.DeadlineUtc.ToLocalTime():HH:mm:ss} leaves them watching.");

    private void ShowConsentToasts()
    {
        var now = DateTime.UtcNow;
        foreach (var c in consentsRead)
        {
            if (c.DeadlineUtc <= now || !consentsToasted.Add(c.Id)) continue;
            var (title, body) = ConsentToast(c);
            Toasts.Insert(0, new ToastViewModel(title, body, Palette.Waiting, null) { Lifetime = c.DeadlineUtc - now });
        }
        // Trimmed down to the newest half rather than Clear()'d outright (M.ORCH-T2325): a Clear() dropped every id at
        // once, including ones from requests still pending, so the next poll saw them as new again and re-toasted a
        // consent the member had already been shown.
        if (consentsToasted.Count > 512) consentsToasted.ExceptWith(consentsToasted.Take(consentsToasted.Count - 256).ToList());
    }

    /// <summary>Releases the host connection opened for consent polling (<see cref="ConsentsNow"/>), once at app
    /// shutdown (M.ORCH-T2325): <see cref="consentClient"/> is a <see cref="MindAttic.Orchestrator.Sessions.GatewayClient"/>,
    /// made once and reused for the dashboard's whole life, so it was never otherwise disposed.</summary>
    internal void DisposeConsentClient() => consentClient?.Dispose();

    private void SetHostStats(IReadOnlyList<(string Root, double FreeGb, double? UsedPercent)> drives, (double UsedPercent, double FreeGb)? ram, MemoryState? memoryNow = null, bool allocatePausedNow = false, DiskHold? diskHoldNow = null)
    {
        ShowConsentToasts();
        ApplyMesh();
        ShowDrives([.. drives.Select(d => new DriveStatusViewModel(d.Root, d.FreeGb, d.UsedPercent))]);
        ramUtilizationPercent = ram?.UsedPercent;
        ramFreeGb = ram?.FreeGb;
        memory = memoryNow;
        allocatePaused = allocatePausedNow;
        diskHold = diskHoldNow;
        Raise(nameof(DiskHoldText));
        Raise(nameof(DiskHoldToolTip));
        connectedMembers = connectedMembersRead;
        Raise(nameof(ConnectedMembersText));
        Raise(nameof(ConnectedMembersToolTip));
        Raise(nameof(AllocatePausedText));
        Raise(nameof(RamUtilizationText));
        Raise(nameof(RamUsedPercent));
        Raise(nameof(RamUsedBrush));
        Raise(nameof(RamCalmText));
        Raise(nameof(RamWarnText));
        Raise(nameof(RamBadText));
        Raise(nameof(RamWarnValue));
        Raise(nameof(RamBadValue));
        Raise(nameof(ResourceWarnMessage));
        Raise(nameof(ResourceBadMessage));
        Raise(nameof(ResourceSeparator));
        Raise(nameof(HasResourceMessages));
        Raise(nameof(ResourceMessagesToolTip));
        Raise(nameof(RamToolTip));
    }
}
