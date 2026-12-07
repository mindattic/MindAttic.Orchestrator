using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using Sessions = MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One cell of the machine x login grid (M.ORCH-T2593): signed in, or "Sign in" (a button on this machine, guidance on
/// another, since a login is only ever signed in by hand on its own machine).</summary>
public sealed record MeshLoginCell(string Machine, string Login, bool SignedIn, bool Here, ICommand? SignIn)
{
    public string Text => SignedIn ? "Signed in" : "Sign in";
    public bool ShowButton => !SignedIn && Here;
    public string ToolTip => SignedIn ? $"{Login} is signed in on {Machine.ToUpperInvariant()}."
        : Here ? $"{Login} isn't signed in on this machine: sign it in here (orchestrator login --account {Login})."
        : $"{Login} isn't signed in on {Machine.ToUpperInvariant()}: on that machine, run orchestrator login --account {Login} (or Sign in on its dashboard).";
}

/// <summary>One login's row of the grid: its cells in the machines' order.</summary>
public sealed record MeshLoginRow(string Login, IReadOnlyList<MeshLoginCell> Cells);

public sealed partial class MainViewModel
{
    // ── The mesh's machine x login grid (M.ORCH-T2593) ──────────────────────
    // Read every MeshDashboardReadSeconds (Vault) on a background task, started from the refresh and from the mesh's own timer
    // (M.ORCH-T2692: the refresh stops while the daemon's status stream is up), so neither the refresh nor the UI thread ever
    // waits on the shared database; each read is applied on the UI thread as it lands. Nothing without a mesh config.

    private readonly Lock meshReadLock = new();
    private Task? meshReadTask;
    private DateTime meshReadUtc = DateTime.MinValue;
    private volatile MeshLogins.Grid? meshGridRead;
    /// <summary>Every mesh node's account readings from the last mesh read (M.ORCH-T2877); null outside a mesh.</summary>
    private volatile IReadOnlyList<AccountRow>? meshAccountsRead;
    private string? meshMachineRead;
    private Timer? meshTimer;

    /// <summary>Starts a read of the shared mesh database when one is due and none is running. Never waits on it.</summary>
    internal void MeshTick(OrchestratorSettings settings)
    {
        if (MeshConfig.Load() is not { } config)
        {
            meshGridRead = null;
            meshAccountsRead = null;
            meshSidebarRead = null;
            meshSchemaRead = null;
            Interlocked.Exchange(ref meshDownSinceTicks, 0);
            return;
        }
        lock (meshReadLock)
        {
            meshTimer ??= new Timer(_ => OnMeshTimer(), null, TimeSpan.FromSeconds(Math.Max(1, settings.MeshDashboardReadSeconds)), Timeout.InfiniteTimeSpan);
            if ((meshReadTask is not null && !meshReadTask.IsCompleted) ||
                DateTime.UtcNow - meshReadUtc < TimeSpan.FromSeconds(Math.Max(1, settings.MeshDashboardReadSeconds))) return;
            meshReadUtc = DateTime.UtcNow;
            meshReadAgain = false;
            meshReadTask = Task.Run(() =>
            {
                MeshUi.Tick();
                ReadMesh(config, settings);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(ApplyMesh), System.Windows.Threading.DispatcherPriority.Background);
            });
            // A poke that came while this read ran (M.ORCH-T2693) may name a change it missed: one more read straight after.
            _ = meshReadTask.ContinueWith(_ =>
            {
                if (meshReadAgain && Store.TryLoadSettings(out var again)) MeshTick(again);
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Reads the shared mesh database now, whatever the interval, and shows what it read once it lands; never waits on
    /// it. The mesh's timer reads when due; a push that a peer or its CLIs changed calls this for a read at once.</summary>
    public void RequestMeshRefresh()
    {
        if (root is not null) { root.RequestMeshRefresh(); return; }
        lock (meshReadLock)
        {
            meshReadUtc = DateTime.MinValue;
            meshReadAgain = true;
        }
        _ = Task.Run(() => { if (Store.TryLoadSettings(out var s)) MeshTick(s); });
    }

    private volatile bool meshReadAgain;

    // M.ORCH-T3021: the dashboard's copy of the shared UI state, caught up on each peer's mesh-ui hint and on every mesh read.
    private MeshUiFollower? meshUi;

    /// <summary>The shared UI state as this dashboard holds it (one, on the root).</summary>
    internal MeshUiFollower MeshUi => root?.MeshUi ?? LazyInitializer.EnsureInitialized(ref meshUi, NewMeshUi);

    private bool meshUiOffline;

    /// <summary>The "shared UI offline" badge (M.ORCH-T3024) while the shared UI state's store can't be reached: edits keep working
    /// on this dashboard's replica and replay once it answers. Empty while it answers, and outside a mesh.</summary>
    public string MeshUiOfflineText => MeshUiOfflineLine(Root.meshUiOffline);

    internal static string MeshUiOfflineLine(bool offline) => offline ? "Shared UI offline - edits queue here and replay once it's back" : "";

    /// <summary>The root's follower, wired to the badge and to a "not applied" toast for each replayed edit the store refused.</summary>
    private MeshUiFollower NewMeshUi()
    {
        var replica = new MeshUiReplica(Store);
        replica.OfflineChanged += (_, offline) => OnUiThread(() =>
        {
            if (meshUiOffline == offline) return;
            meshUiOffline = offline;
            RaiseOnEveryTab(nameof(MeshUiOfflineText));
        });
        // Not for a shared toast's own row (M.ORCH-T3118): two nodes clearing the same toast isn't a fight worth a toast of its own.
        replica.NotApplied += (_, refusal) => { if (ToastsOnFight(refusal.Op.Key)) OnUiThread(() => Toasts.Insert(0, NotAppliedToast(refusal))); };
        replica.Overwritten += (_, loss) => { if (ToastsOnFight(loss.Key)) OnUiThread(() => Toasts.Insert(0, LostEditToast(loss))); };
        return new(replica, Store.LoadSettings, new MeshUiLatency(Store));
    }

    /// <summary>Whether losing <paramref name="key"/> to another machine is worth a toast: only a field a person set. Not a shared
    /// toast's own row (M.ORCH-T3118), and not banner/last-seen, which every dashboard on screen writes by itself about once a minute
    /// with newest-wins, so two nodes open side by side "fought" over it and raised a lost-edit toast on every flip (M.ORCH-T3539).</summary>
    internal static bool ToastsOnFight(string key) => !SharedToasts.IsKey(key) && !string.Equals(key, LastSeenKey, StringComparison.Ordinal);

    /// <summary>The toast a lost hot key fight raises (M.ORCH-T3026): which field this dashboard set moments before, and the machine and
    /// time whose later write now stands.</summary>
    internal static ToastViewModel LostEditToast(MeshUiReplica.LostEdit loss) =>
        new($"{loss.Key} {loss.Text}", "You changed this field moments ago; another machine changed it right after, so its value stands on every node.", Palette.Waiting, null);

    /// <summary>The toast a refused replay raises: which field, and the machine and time that changed it meanwhile.</summary>
    internal static ToastViewModel NotAppliedToast(MeshUiReplica.Refusal refusal) =>
        new($"{refusal.Op.Key} {refusal.Text}", "This edit was made while the shared UI state was out of reach; another machine changed the field meanwhile, so its newer value stands.", Palette.Waiting, null);

    private static void OnUiThread(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher) dispatcher.BeginInvoke(action);
        else action();
    }

    /// <summary>A peer wrote revision <paramref name="rev"/> of the shared UI state in epoch <paramref name="epoch"/>: catches up
    /// off the UI thread unless that's held already.</summary>
    public void OnMeshUiHint(long? rev, long? epoch) => MeshUi.Hinted(rev, epoch);

    /// <summary>The mesh's own timer, run whether or not the refresh is: a read when one is due, then armed again for the next.</summary>
    private void OnMeshTimer()
    {
        var settings = Store.TryLoadSettings(out var s) ? s : null;
        try { if (settings is not null) MeshTick(settings); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Dashboard").Error(ex, "The mesh read's timer failed; contained"); }
        var every = TimeSpan.FromSeconds(Math.Max(1, settings?.MeshDashboardReadSeconds ?? new OrchestratorSettings().MeshDashboardReadSeconds));
        TimeSpan due;
        lock (meshReadLock) due = meshReadUtc + every - DateTime.UtcNow;
        meshTimer?.Change(due > TimeSpan.Zero && due <= every ? due : every, Timeout.InfiniteTimeSpan);
    }

    private void ReadMesh(MeshConfig config, OrchestratorSettings settings)
    {
        var timeoutSeconds = settings.MeshConnectTimeoutSeconds;
        try
        {
            var logins = new MeshLogins(config, timeoutSeconds);
            if (meshUsageOut is { Count: > 0 } usage) logins.PublishUsage(usage);
            var rows = logins.Read();
            var mesh = new MeshMembers(config, timeoutSeconds);
            var members = mesh.List().Select(m => m with { LastSeen = DateTime.SpecifyKind(m.LastSeen, DateTimeKind.Utc) }).ToList();
            var now = DateTime.SpecifyKind(mesh.DbNow(), DateTimeKind.Utc);
            var peers = MeshPeers.Build(config.Machine, members, [], now, settings.MeshPeerStaleSeconds, 0, null).Peers;
            var stats = new MeshStats(config, timeoutSeconds).Read();
            var resources = new MeshResources(config, timeoutSeconds).Read();
            // Each node's roster readings (M.ORCH-T2877): this machine's own local roster goes out (never a merged one), and every
            // node's comes back for ReadAccounts, so a login's bars show the newest reading any node has.
            var accounts = new MeshAccounts(config, timeoutSeconds);
            IReadOnlyList<AccountRow>? local = null;
            try { local = AccountRoster.Load(aggregator.Db); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Data.Common.DbException and not Microsoft.Data.SqlClient.SqlException) { }
            if (local is not null) accounts.Publish(local);
            meshAccountsRead = [.. accounts.Read().Select(r => r.Reading)];
            meshMachineRead = config.Machine;
            meshGridRead = MeshLogins.Grid.From(rows, members.Select(m => m.Machine));
            meshSidebarRead = new(rows, [.. members.Select(m => m.Machine)], peers, ReadPeerGateways(settings),
                members.ToDictionary(m => m.Machine, m => m.DisplayName, StringComparer.OrdinalIgnoreCase), stats, settings.MeshPeerStaleSeconds,
                MeshPeers.SelfLate(config.Machine, members, now, settings.MeshPeerStaleSeconds), DateTime.UtcNow, settings.MeshMirrorStaleSeconds,
                settings.MeshMirrorPeerTabs, settings.MeshMirrorRetrySeconds, resources, settings.MeshNodeColours);
            meshSchemaRead = MeshSchema.Behind(config.ConnectionString);
            Interlocked.Exchange(ref meshDownSinceTicks, 0);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Interlocked.CompareExchange(ref meshDownSinceTicks, DateTime.Now.Ticks, 0);
        }
    }

    // ── The sidebar's per-machine Users groups (M.ORCH-T2613) ───────────────
    // The same background read also asks every peer gateway the Team Wall merges for its sessions, so the sidebar can list each other
    // machine's CLIs under its logins; opening one goes through the Team Wall's pop-out (the peer path, one keyboard holder).

    private sealed record MeshSidebarRead(IReadOnlyList<MeshLogins.Row> Rows, IReadOnlyList<string> Members,
        IReadOnlyList<MeshPeers.Peer> Peers, IReadOnlyList<Sessions.WallSource> Sources,
        IReadOnlyDictionary<string, string?> DisplayNames, IReadOnlyList<MeshStats.Row> Stats, int StaleSeconds,
        bool SelfLate, DateTime ReadUtc, int MirrorStaleSeconds, bool MirrorTabs, int MirrorRetrySeconds,
        IReadOnlyList<MeshResources.Row> Resources, string NodeColours);

    private volatile MeshSidebarRead? meshSidebarRead;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> startedHere = new();
    private IReadOnlyList<MeshSidebarMachine> meshSidebarMachines = [];
    private static readonly Lazy<string> hereName = new(MeshSidebar.HereName);

    /// <summary>This machine's sidebar pane's title (M.ORCH-T2674): its name, "SnowCrash", in a mesh or not; the pane holds its
    /// Users and Resources, as each other machine's pane holds that machine's.</summary>
    public string HereName => hereName.Value;

    /// <summary>Every other mesh machine's pane, in name order after this machine's own; empty outside a mesh.</summary>
    public IReadOnlyList<MeshSidebarMachine> MeshSidebarMachines => meshSidebarMachines;

    public bool HasMeshSidebarMachines => meshSidebarMachines.Count > 0;

    private System.Windows.Media.Brush? hereTint;

    /// <summary>This machine's pane's subtle tint (M.ORCH-T2773), the same one every other node gives it; transparent outside a mesh.</summary>
    public System.Windows.Media.Brush HereTint => hereTint ?? System.Windows.Media.Brushes.Transparent;

    private string? hereColour;

    /// <summary>This machine's presence colour (M.ORCH-T2957) as its pane's swatch, the same one every other node shows for it; null
    /// outside a mesh.</summary>
    public System.Windows.Media.Brush? HereSwatch => MeshSidebar.Swatch(hereColour);

    public bool HasHereSwatch => hereColour is not null;

    private static IReadOnlyList<Sessions.WallSource> ReadPeerGateways(OrchestratorSettings settings)
    {
        var remotes = settings.Gateway.Remotes.Where(r => GatewayRemotes.IsValidName(r.Name)).ToList();
        if (remotes.Count == 0) return [];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, settings.MeshConnectTimeoutSeconds)));
        return Task.WhenAll(remotes.Select(r => ReadPeerGatewayAsync(r, cts.Token))).GetAwaiter().GetResult();
    }

    private static async Task<Sessions.WallSource> ReadPeerGatewayAsync(GatewayRemote remote, CancellationToken ct)
    {
        try
        {
            using var client = new Sessions.GatewayClient(remote);
            var listing = await client.ListAsync(ct).ConfigureAwait(false);
            return listing.Online
                ? new(remote.Name, remote.Who, true, null, [.. listing.Sessions.Select(s => Sessions.TeamWall.FromRemote(remote, s))])
                : new(remote.Name, remote.Who, false, listing.Problem, []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(remote.Name, remote.Who, false, ex.Message.Split('\n')[0].Trim(), []);
        }
    }

    // ── Each signed-in login's usage and name, published for the other nodes (M.ORCH-T2814) ──
    // Taken from this dashboard's own tabs on the UI thread as each mesh read lands; the next read writes them onto this machine's
    // mesh_logins rows, adding a roster row for a tab with none (M.ORCH-T3548), so every node lists the same users in this machine's pane.

    private volatile IReadOnlyList<MeshLogins.LocalUsage>? meshUsageOut;

    /// <summary>What this tab shows for its login: its title, the weekly and 5-hour figures and their resets; null with no login. A
    /// login whose figures aren't known yet still publishes its title (M.ORCH-T3540), so other nodes name it as this one does, and a
    /// signed-out one its title and status alone (M.ORCH-T3541), with the status its own row here shows. The global login's tab
    /// publishes as that login's email (M.ORCH-T3548), so other nodes name it as this one does.</summary>
    internal MeshLogins.LocalUsage? MeshUsage() =>
        MeshLogin is { Length: > 0 } email
            ? IsTabSignedIn
                ? new(email, TabFaceTitle, WeekUsed, FiveHourUsed, WeekReset, FiveHourResetUtc, MeshStatus)
                : new(email, TabFaceTitle, null, null, null, null, MeshStatus)
            : null;

    /// <summary>The login the mesh knows this tab by: its own email, else for the global login's tab that login's email
    /// (M.ORCH-T3548), what it publishes as and what its shared sidebar order is kept under (M.ORCH-T3552); null with neither.</summary>
    internal string? MeshLogin => ScopeEmail ?? (tab.IsGlobal ? Root.workspace?.GlobalEmail : null);

    private string MeshStatus => MeshLogins.StatusOf(IsTabLocked, IsTabDisabled, IsTabSignedIn);

    private MainViewModel? OrgTabFor(string login) =>
        OrgTabs.FirstOrDefault(t => t.ScopeEmail is { } email && email.Equals(login, StringComparison.OrdinalIgnoreCase));

    // ── Starting and stopping CLIs on another mesh machine (M.ORCH-T2627) ────
    // Through that machine's gateway and this machine's peer key (GatewayClient.StartOnPeerAsync / StopOnPeerAsync, M.ORCH-T2616); the
    // machine runs its own checks and its answer (a refusal and why) stays under the login until the next start or stop there.

    private readonly Dictionary<string, string> meshSaid = new(StringComparer.Ordinal);

    /// <summary>Opens the repo picker for another machine's "+ Add" (machine, its name, login); set by the window.</summary>
    internal Action<string, string, string>? PickPeerRepo { get; set; }

    /// <summary>Starts a CLI in <paramref name="repo"/> on <paramref name="login"/> on mesh machine <paramref name="machine"/>, with
    /// <paramref name="prompt"/> as its opening prompt when given. Once the machine names the session it started (M.ORCH-T3488), it
    /// opens here as a selected tab, from that answer until the next sidebar read lists it; a machine too old to name it leaves only
    /// the line under the login. Which tabs are open stays this machine's own. Returns the machine's answer, so the New CLI dialog
    /// can show its refusal (M.ORCH-T3490).</summary>
    internal async Task<Sessions.PeerStart> StartOnPeerAsync(string machine, string login, string repo, string? prompt = null)
    {
        var (started, found) = await OnPeerAsync(machine, login, false, repo, (client, ct) => client.StartOnPeerAsync(repo, login, prompt, ct));
        if (started.ExitCode != 0 || string.IsNullOrWhiteSpace(started.Session)) return started;
        if (found is not { } remote) return started;
        var session = new Sessions.WallSession
        {
            Key = Sessions.TeamWall.KeyOf(remote.Name, started.Session!),
            Gateway = remote.Name,
            Person = remote.Who,
            Id = started.Session!,
            Login = login,
            Repo = repo,
            StartedUtc = DateTime.UtcNow,
            CanInteract = true,
            Agent = started.Agent,
        };
        startedHere[session.Key] = session.StartedUtc;
        OpenPeerTab(session, MeshSidebar.Name(remote.Name, meshMachineRead, hereName.Value,
            meshSidebarRead?.DisplayNames.TryGetValue(remote.Name, out var display) == true ? display : null));
        return started;
    }

    private async Task StopOnPeerAsync(string machine, Sessions.WallSession session)
    {
        var title = !string.IsNullOrWhiteSpace(session.Title) ? session.Title! : session.Repo ?? session.Id;
        if (MindAttic.Components.Wpf.Controls.MaMessageBox.Show(System.Windows.Application.Current?.MainWindow,
                $"End {title} on {MeshSidebar.Name(machine, meshMachineRead, hereName.Value)}? Its CLI closes there.", "Stop CLI?",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
        await OnPeerAsync(machine, session.Login ?? "", true, title, async (client, ct) =>
        {
            var (exit, output) = await client.StopOnPeerAsync(session.Id, ct);
            return new Sessions.PeerStart(exit, output);
        });
    }

    private async Task<(Sessions.PeerStart Answer, GatewayRemote? Remote)> OnPeerAsync(string machine, string login, bool stop, string what,
        Func<Sessions.GatewayClient, CancellationToken, Task<Sessions.PeerStart>> call)
    {
        var key = MeshSidebar.SaidKey(machine, login);
        meshSaid[key] = (stop ? "Stopping " : "Starting ") + what + "...";
        ApplyMeshSidebar();
        Sessions.PeerStart answer;
        GatewayRemote? remote = null;
        try
        {
            remote = GatewayRemotes.Find((await Task.Run(Store.LoadSettings)).Gateway, machine);
            if (remote is null) answer = new(1, $"no gateway to {machine} is paired here");
            else
            {
                using var client = new Sessions.GatewayClient(remote, () => GatewayRemotes.Find(Store.LoadSettings().Gateway, remote.Name),
                    () => MeshJoin.NoteRefused(Store, remote.Name));
                answer = await call(client, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { answer = new(1, ex.Message); }
        meshSaid[key] = MeshSidebar.SaidLine(stop, what, answer.ExitCode, answer.Output);
        meshReadUtc = DateTime.MinValue;
        ApplyMeshSidebar();
        return (answer, remote);
    }

    /// <summary>Opens another mesh machine's CLI as a tab of this dashboard (M.ORCH-T2656), streamed through that machine's gateway on
    /// this machine's peer key, as the Team Wall's pop-out is; it attaches again while that gateway still lists the CLI at the last
    /// sidebar read. A machine with no gateway paired here says so under the login instead.</summary>
    private TerminalPaneViewModel? OpenPeerTab(Sessions.WallSession session, string machineName, bool show = true)
    {
        try
        {
            var settings = Store.LoadSettings();
            if (GatewayRemotes.Find(settings.Gateway, session.Gateway) is not { } remote)
            {
                meshSaid[MeshSidebar.SaidKey(session.Gateway, session.Login ?? "")] = $"Couldn't open {session.Repo ?? session.Id} here: no gateway to {machineName} is paired here.";
                ApplyMeshSidebar();
                return null;
            }
            var client = new Sessions.GatewayClient(remote, () => GatewayRemotes.Find(Store.LoadSettings().Gateway, remote.Name),
                () => MeshJoin.NoteRefused(Store, remote.Name));
            var id = session.Id;
            var key = session.Key;
            var watch = !session.CanInteract;
            var gateway = session.Gateway;
            // An unreachable gateway keeps the tab reattaching (M.ORCH-T2873); one that answers without the CLI ends it.
            bool Alive()
            {
                if (startedHere.TryGetValue(key, out var startedUtc))
                {
                    if (MeshSidebar.StartPending(startedUtc, meshSidebarRead?.ReadUtc)) return true;
                    startedHere.TryRemove(key, out _);
                }
                var source = meshSidebarRead?.Sources.FirstOrDefault(s => string.Equals(s.Gateway, gateway, StringComparison.OrdinalIgnoreCase));
                return MeshSidebar.KeepReattaching(source is not null, source?.Online == true, source?.Sessions.Any(x => x.Key == key) == true);
            }
            return Root.AllTerminals.OpenRemote(session, MeshSidebar.TabRequest(session, machineName), ct => client.ConnectAsync(id, watch, ct),
                Alive, client, machineName, show, settings.MirrorPendingInputMaxBytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Opening {Key:l} as a tab failed; contained", session.Key);
            return null;
        }
    }

    // ── Peers' CLIs mirrored as tabs (M.ORCH-T2694) ──────────────────────────
    // On each mesh read (timed or poked), with MeshMirrorPeerTabs on: every running CLI another mesh machine's gateway lists gets a
    // tab here through the same path as "Open as a tab here", opened without being brought up. A mirrored tab closes once its
    // machine's gateway answers without it or the machine is lost or leaves the mesh. One the person closes stays closed until that
    // CLI is gone from its machine's list (a restarted CLI has a new id, so it opens again).

    private readonly HashSet<string> mirrorOpened = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> mirrorShut = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> mirrorRetried = new(StringComparer.Ordinal);
    private bool mirrorClosing, mirrorWatching;

    private void MirrorPeerTabs(MeshSidebarRead read)
    {
        try
        {
            var terminals = Root.AllTerminals;
            if (!mirrorWatching)
            {
                mirrorWatching = true;
                terminals.Panes.CollectionChanged += OnMirrorPanesChanged;
            }
            var members = read.Members.Where(m => !string.Equals(m, meshMachineRead, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var online = read.Sources.Where(s => s.Online).Select(s => s.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paired = read.Sources.Select(s => s.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var lost = read.Peers.Where(p => MeshPeers.Judge(p, paired.Contains(p.Machine) ? online.Contains(p.Machine) : null, read.SelfLate) == MeshPeers.Reach.Lost)
                .Select(p => p.Machine).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var live = read.Sources.Where(s => s.Online && members.Contains(s.Gateway) && !lost.Contains(s.Gateway))
                .SelectMany(s => s.Sessions).Where(s => !s.IsMenu && s.State == Term.TermSessionStates.Running).ToList();
            var liveKeys = live.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
            bool Gone(string key, string gateway) =>
                !members.Contains(gateway) || lost.Contains(gateway) || (online.Contains(gateway) && !liveKeys.Contains(key));

            foreach (var (key, gateway) in mirrorShut.ToList())
                if (Gone(key, gateway)) mirrorShut.Remove(key);
            foreach (var key in mirrorRetried.Keys.Where(k => !liveKeys.Contains(k)).ToList()) mirrorRetried.Remove(key);
            foreach (var pane in terminals.Panes.Where(p => p.Remote is { } r && mirrorOpened.Contains(r.Key)).ToList())
            {
                if (!Gone(pane.Remote!.Key, pane.Remote.Gateway)) continue;
                mirrorOpened.Remove(pane.Remote.Key);
                mirrorClosing = true;
                try { terminals.Close(pane); }
                finally { mirrorClosing = false; }
            }
            var listed = read.Sources.Where(s => s.Online).SelectMany(s => s.Sessions).GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var pane in terminals.Panes.Where(p => p.Remote is not null && !p.Ended))
                if (listed.TryGetValue(pane.Remote!.Key, out var now)) pane.ApplyRemoteActivity(now, read.ReadUtc);
            if (!read.MirrorTabs) return;
            foreach (var session in live)
            {
                if (mirrorShut.ContainsKey(session.Key) ||
                    terminals.Panes.Any(p => p.Remote?.Key == session.Key && (!p.Ended || !mirrorOpened.Contains(session.Key)))) continue;
                // A mirrored tab whose stream ended while its CLI still runs there is replaced, never doubled: at most once per
                // MirrorRetrySeconds, and never while it's the tab on screen.
                var ended = terminals.Panes.Where(p => p.Ended && p.Remote?.Key == session.Key).ToList();
                if (ended.Count > 0)
                {
                    if ((terminals.SelectedPane is { } shown && ended.Contains(shown)) || (mirrorRetried.TryGetValue(session.Key, out var at) &&
                        read.ReadUtc - at < TimeSpan.FromSeconds(Math.Max(1, read.MirrorRetrySeconds)))) continue;
                    mirrorRetried[session.Key] = read.ReadUtc;
                    foreach (var pane in ended)
                    {
                        mirrorClosing = true;
                        try { terminals.Close(pane); }
                        finally { mirrorClosing = false; }
                    }
                }
                var name = MeshSidebar.Name(session.Gateway, meshMachineRead, hereName.Value,
                    read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null);
                if (OpenPeerTab(session, name, show: false) is not null) mirrorOpened.Add(session.Key);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Mirroring the mesh peers' CLIs as tabs failed; contained");
        }
    }

    // ── A peer's CLI waiting on you (M.ORCH-T3499) ───────────────────────────
    // The waiting-on-you notice the daemon raises for this machine's own CLIs, for one another mesh machine's gateway lists: raised
    // once as its badge turns Asking, naming machine, repo and what it asks (untrusted plain text, already masked by its gateway), and
    // taken away everywhere once it stops asking. Its id comes from the CLI's key, so two dashboards watching the same CLI share one
    // row (SharedToasts) instead of each adding its own. A machine that doesn't answer leaves its CLIs' notices as they are.

    private HashSet<string>? peersAsking;

    /// <summary>The shared toast id of the notice for peer CLI <paramref name="key"/>.</summary>
    internal static string AskingToastId(string key) =>
        "asking-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant();

    private void AlertPeersAsking(MeshSidebarRead read)
    {
        try
        {
            var online = read.Sources.Where(s => s.Online && !string.Equals(s.Gateway, meshMachineRead, StringComparison.OrdinalIgnoreCase)).ToList();
            var answered = online.Select(s => s.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var asking = online.SelectMany(s => s.Sessions)
                .Where(s => !s.IsMenu && s.Activity == Term.TermActivity.Asking && !string.Equals(s.Gateway, meshMachineRead, StringComparison.OrdinalIgnoreCase))
                .GroupBy(s => s.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
            var now = asking.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
            var before = peersAsking;
            // Keys of a machine that didn't answer this read keep their state until it does.
            if (before is not null)
                foreach (var key in before.Where(k => !now.Contains(k) && !answered.Contains(k[..Math.Max(0, k.IndexOf('/'))])))
                    now.Add(key);
            peersAsking = now;
            // The first read only learns who is already asking: a notice is for a transition seen here.
            if (before is null) return;
            foreach (var key in before.Where(k => !now.Contains(k)))
            {
                var id = AskingToastId(key);
                foreach (var toast in allToasts.Where(t => t.Id == id).ToList()) RemoveToast(toast);
                UnpublishToasts([id]);
            }
            foreach (var session in asking.Where(s => !before.Contains(s.Key)))
            {
                var id = AskingToastId(session.Key);
                if (allToasts.Any(t => t.Id == id)) continue;
                var machine = MeshSidebar.Name(session.Gateway, meshMachineRead, hereName.Value,
                    read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null);
                var repo = session.Repo ?? session.Title ?? session.Id;
                var text = string.IsNullOrWhiteSpace(session.AskingText) ? "The agent finished its turn and is waiting." : session.AskingText!;
                Toasts.Insert(0, new ToastViewModel($"{repo} on {machine} needs you", text, Palette.Waiting, null) { Id = id, PeerKey = session.Key });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Alerting the mesh peers' asking CLIs failed; contained");
        }
    }

    /// <summary>A peer-asking notice's click: opens CLI <paramref name="key"/> as a tab here while its machine's gateway still lists it;
    /// says so in the status line when it doesn't.</summary>
    internal void OpenAskingPeer(string key)
    {
        var read = meshSidebarRead;
        if (read?.Sources.Where(s => s.Online).SelectMany(s => s.Sessions).FirstOrDefault(s => s.Key == key) is not { } session)
        {
            StatusMessage = "That CLI is no longer listed by its machine.";
            return;
        }
        OpenPeerTab(session, MeshSidebar.Name(session.Gateway, meshMachineRead, hereName.Value,
            read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null));
    }

    /// <summary>A mirrored tab the person closed while its CLI still ran: not opened again until that CLI is gone.</summary>
    private void OnMirrorPanesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (mirrorClosing || e.OldItems is null) return;
        foreach (var pane in e.OldItems.OfType<TerminalPaneViewModel>())
            if (pane.Remote is { } r && mirrorOpened.Remove(r.Key) && !pane.Ended) mirrorShut[r.Key] = r.Gateway;
    }

    private void ApplyMeshSidebar()
    {
        var read = meshSidebarRead;
        var marks = PresenceMarks();
        var groups = read is null ? []
            : MeshSidebar.Remotes(meshMachineRead, hereName.Value, read.Members, read.Rows, read.Peers, read.Sources, OrgTabFor,
                session => new RelayCommand(() => Sessions.TeamWall.PopOut(session, session.CanInteract)),
                read.DisplayNames, read.Stats, read.StaleSeconds,
                add: (machine, login) => new RelayCommand(() => PickPeerRepo?.Invoke(machine, MeshSidebar.Name(machine, meshMachineRead, hereName.Value,
                    read.DisplayNames.TryGetValue(machine, out var display) ? display : null), login)),
                stop: session => new RelayCommand(async () => await StopOnPeerAsync(session.Gateway, session)),
                said: meshSaid, selfLate: read.SelfLate, mirror: MeshSidebar.Mirror(read.ReadUtc, DateTime.UtcNow, read.MirrorStaleSeconds),
                openHere: session => new RelayCommand(() => OpenPeerTab(session, MeshSidebar.Name(session.Gateway, meshMachineRead, hereName.Value,
                    read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null))),
                resources: read.Resources, symbols: Root.symbolTabLabels, expansion: MeshExpansion, nodeColours: read.NodeColours,
                viewers: key => marks.TryGetValue(key, out var m) ? m : []);
        foreach (var tab in OrgTabs) tab.ShowSharedExpanded();
        meshUsageOut = [.. OrgTabs.Select(t => t.MeshUsage()).OfType<MeshLogins.LocalUsage>()];
        // This machine's own pane takes its tint from the same members list as every other pane (M.ORCH-T2773), so it matches the
        // tint the other machines give it.
        var tint = read is not null && meshMachineRead is { } self ? MeshSidebar.Tint(self, read.Members) : null;
        if (tint?.ToString() != hereTint?.ToString())
        {
            hereTint = tint;
            Raise(nameof(HereTint));
        }
        var colour = read is not null && meshMachineRead is { } me
            ? MeshNodeColours.Assign(read.Members.Append(me).Concat(read.Rows.Select(r => r.Machine)), read.NodeColours).GetValueOrDefault(me)
            : null;
        if (colour != hereColour)
        {
            hereColour = colour;
            Raise(nameof(HereSwatch));
            Raise(nameof(HasHereSwatch));
        }
        if (MeshSidebar.Same(groups, meshSidebarMachines)) return;
        meshSidebarMachines = groups;
        Raise(nameof(MeshSidebarMachines));
        Raise(nameof(HasMeshSidebarMachines));
    }

    // ── Shared database unreachable (M.ORCH-T2566, docs/MESH_ARCHITECTURE.md f) ──
    // The same background read: the first one that fails starts the banner's clock, the next one that lands clears it.

    // ── Shared schema behind this build (M.ORCH-T2615) ──
    // The node runs on it without the newer features (display names, other machines' Resources) until the owner step updates it.

    private volatile string? meshSchemaRead;
    private string meshSchemaText = "";

    /// <summary>The menu bar's one-line notice while the shared mesh schema is behind this build; empty otherwise.</summary>
    public string MeshSchemaText => meshSchemaText;

    private long meshDownSinceTicks;
    private DateTime? meshDownSince;

    /// <summary>The menu bar's banner while the shared mesh database can't be reached: since when, and that no ticket is claimed
    /// anywhere meanwhile. Empty while it answers, and outside a mesh.</summary>
    public string MeshDownText => MeshDownLine(meshDownSince);

    internal static string MeshDownLine(DateTime? since) => since is { } s ? $"Shared database unreachable since {s:HH:mm} - no new tickets" : "";

    /// <summary>What the banner's tooltip says: what stops, what carries on, and what happens once it's back.</summary>
    public string MeshDownToolTip => meshDownSince is null ? ""
        : "The mesh's shared database (MindAttic.Mesh and MindAttic.Tickets on the shared server) isn't answering. No machine claims, files or closes a " +
          "ticket until it's back; running CLIs carry on, commits and pushes still work, the tickets CLI reads from its Tickets.db copy, and each login " +
          "is paced on the offline fallback. Once it's back, each machine renews its own claims first and sets recovered_at, so no lapsed claim " +
          "is requeued before the grace after that.";

    private IReadOnlyList<string> meshMachines = [];
    private IReadOnlyList<MeshLoginRow> meshLoginRows = [];

    /// <summary>The grid's column heads: every mesh machine, upper case.</summary>
    public IReadOnlyList<string> MeshMachines => meshMachines;

    /// <summary>The grid's rows: one per login any machine has, each machine's cell in <see cref="MeshMachines"/>' order.</summary>
    public IReadOnlyList<MeshLoginRow> MeshLoginRows => meshLoginRows;

    /// <summary>Whether the grid shows: this machine is in a mesh and the shared database has been read.</summary>
    public bool HasMeshLogins => meshLoginRows.Count > 0;

    internal static IReadOnlyList<MeshLoginRow> MeshRows(MeshLogins.Grid grid, string? here, Func<string, ICommand?> signIn) =>
        [.. grid.Logins.Select(login => new MeshLoginRow(login, [.. grid.Machines.Select(machine =>
        {
            var isHere = here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase);
            var signedIn = grid.IsSignedIn(machine, login);
            return new MeshLoginCell(machine, login, signedIn, isHere, isHere && !signedIn ? signIn(login) : null);
        })]))];

    private void ApplyMesh()
    {
        var downTicks = Interlocked.Read(ref meshDownSinceTicks);
        DateTime? downSince = downTicks == 0 ? null : new DateTime(downTicks, DateTimeKind.Local);
        if (meshDownSince != downSince)
        {
            meshDownSince = downSince;
            Raise(nameof(MeshDownText));
            Raise(nameof(MeshDownToolTip));
        }
        if ((meshSchemaRead ?? "") != meshSchemaText)
        {
            meshSchemaText = meshSchemaRead ?? "";
            Raise(nameof(MeshSchemaText));
        }
        ApplyMeshSidebar();
        if (root is null && meshSidebarRead is { } read)
        {
            MirrorPeerTabs(read);
            AlertPeersAsking(read);
        }
        var grid = meshGridRead;
        var machines = grid?.Machines.Select(m => m.ToUpperInvariant()).ToList() ?? [];
        var rows = grid is null ? [] : MeshRows(grid, meshMachineRead, login => new RelayCommand(async () => await SignInOwnAsync(login)));
        if (machines.SequenceEqual(meshMachines) && rows.Select(r => (r.Login, string.Join(",", r.Cells.Select(c => c.SignedIn))))
                .SequenceEqual(meshLoginRows.Select(r => (r.Login, string.Join(",", r.Cells.Select(c => c.SignedIn)))))) return;
        meshMachines = machines;
        meshLoginRows = rows;
        Raise(nameof(MeshMachines));
        Raise(nameof(MeshLoginRows));
        Raise(nameof(HasMeshLogins));
    }
}
