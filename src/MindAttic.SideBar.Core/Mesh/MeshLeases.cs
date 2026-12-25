using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Where the local claim paths (<c>orchestrator next --claim</c>, <c>orchestrator claim</c>) meet the shared mesh database
/// (M.ORCH-T2565), and the daemon's side of a claim's lease: renewing what this machine holds, releasing what it no longer works,
/// and the post-outage <c>recovered_at</c> mark. A machine with no mesh config gets nulls and no-ops: a mesh of one.
/// </summary>
public static class MeshLeases
{
    /// <summary>This node's claims as it reaches them (M.ORCH-T5649): through the hub when it is a spoke, where no SQL is opened, else
    /// the shared database's SQL; null when this machine isn't in a mesh.</summary>
    public static INodeClaims? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is not { } c ? null
            : c.Store(settings) is HubMeshStore hub ? new HubClaims(hub, c.Machine, settings.ClaimLeaseMinutes)
            : MeshClaims.For(settings, c);

    /// <summary>Whether <paramref name="ex"/> is the shared data being unreachable: the database, or the hub or its database. The hub
    /// refusing, or being over its call rate, isn't: it answered.</summary>
    internal static bool IsOutage(Exception ex) =>
        ex is SqlException or InvalidOperationException or MeshStoreException { Reason: MeshStoreException.Unavailable };

    private static string FirstLine(Exception ex) => ex.Message.Split('\n')[0].Trim();

    /// <summary>The check a claim path makes once its local claim is recorded: null when the shared database granted it to this
    /// CLI, else why not (held on another machine, or the database unreachable, when no claim may be made anywhere). Null itself
    /// when this machine isn't in a mesh.</summary>
    public static Func<QueueItem, string?>? ClaimFor(OrchestratorSettings settings, int? cli, string? session, string? login) =>
        For(settings) is { } mesh ? item => Claim(mesh, item.Id, item.Repo, cli, session, login) : null;

    /// <summary>Claims <paramref name="ticket"/> in the shared database for this machine's CLI: null when granted, else why not.</summary>
    public static string? Claim(INodeClaims mesh, string ticket, string? repo, int? cli, string? session, string? login)
    {
        try
        {
            var grant = mesh.Claim(ticket, repo, cli, session, login);
            if (grant.Granted) return null;
            if (grant.Refused is { } refused) return refused;
            return $"{ticket} is claimed on {grant.Holder ?? "another machine"}" + (grant.HolderCli is { } c ? $" (CLI {c})" : "") +
                (grant.Expires is { } e ? $", its lease running to {e.ToLocalTime():HH:mm}" : "");
        }
        catch (Exception ex) when (IsOutage(ex))
        {
            return $"{Unreachable} ({FirstLine(ex)}), so no ticket is claimed on any machine until it's back";
        }
        catch (Transport.PeerRpcException ex)
        {
            return ex is MeshStoreException { Reason: MeshStoreException.Busy or MeshStoreException.Schema }
                ? $"{HubTakesNone} ({FirstLine(ex)}), so no ticket is claimed here until it does"
                : $"{ticket} isn't claimed: the mesh hub refused it ({FirstLine(ex)})";
        }
    }

    private const string Unreachable = "the shared mesh database is unreachable", HubTakesNone = "the mesh hub takes no claims from this machine now";

    /// <summary>Whether a <see cref="Claim"/> refusal is the shared database being unreachable, or the hub taking no claim from this
    /// machine at all, when asking again for another ticket would only wait out the connect timeout, or be refused, once more.</summary>
    public static bool IsUnreachable(string refusal) =>
        refusal.StartsWith(Unreachable, StringComparison.Ordinal) || refusal.StartsWith(HubTakesNone, StringComparison.Ordinal);

    /// <summary>The <c>mesh_claims</c> key prefix of a repo's <c>dump_commit</c> lease (M.ORCH-T2569): not a ticket, so the
    /// daemon's lease pass neither releases nor renews it.</summary>
    public const string DumpCommitPrefix = "DUMP_COMMIT:";

    public static string DumpCommitKey(string repo) => DumpCommitPrefix + repo;

    /// <summary>The <c>mesh_claims</c> key prefix of a MindAttic.Scheduler mesh job's lease (M.ORCH-T2675, the Scheduler's
    /// docs/MESH_JOBS.md): not a ticket, so the lease pass neither releases nor renews it; the Scheduler's run wrapper renews and
    /// finishes it.</summary>
    public const string SchedulerJobPrefix = "SCHED_JOB:";

    /// <summary>The <c>mesh_claims</c> key prefix of a repo's Foreman review lease (M.ORCH-T5559), so one machine at a time reviews a
    /// repo's stories: not a ticket, so the lease pass neither releases nor renews it.</summary>
    public const string ForemanReviewPrefix = "FOREMAN_REVIEW:";

    public static string ForemanReviewKey(string repo) => ForemanReviewPrefix + repo;

    /// <summary>Whether <paramref name="key"/> is a lease the mesh holds for something other than a ticket.</summary>
    public static bool IsNonTicketKey(string key) =>
        key.StartsWith(DumpCommitPrefix, StringComparison.OrdinalIgnoreCase) || key.StartsWith(SchedulerJobPrefix, StringComparison.OrdinalIgnoreCase)
        || key.StartsWith(ForemanReviewPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes the <c>dump_commit</c> lease <paramref name="key"/> before this machine stages and commits a shared database
    /// dump (M.ORCH-T2569, docs/MESH_ARCHITECTURE.md f): its generation when granted, else null with why (another machine is
    /// committing it, or the shared database is unreachable, when nothing may be committed).</summary>
    public static long? TakeDumpCommit(INodeClaims mesh, string key, out string? refused) => TakeRepoLease(mesh, key, out refused);

    /// <summary>Takes a lease that isn't a ticket's (<see cref="IsNonTicketKey"/>): its generation when granted, else null with why.</summary>
    public static long? TakeRepoLease(INodeClaims mesh, string key, out string? refused)
    {
        try
        {
            var grant = mesh.Claim(key, null, null, null, null);
            refused = grant.Granted ? null : grant.Refused ?? $"{key} is held by {grant.Holder ?? "another machine"}";
            return grant.Granted ? grant.Generation : null;
        }
        catch (Exception ex) when (IsOutage(ex))
        {
            refused = $"{Unreachable} ({FirstLine(ex)}), so {key} can't be taken";
            return null;
        }
        catch (Transport.PeerRpcException ex)
        {
            refused = $"the mesh hub refused {key} ({FirstLine(ex)})";
            return null;
        }
    }

    /// <summary>Gives the <c>dump_commit</c> lease back once its commit landed or failed; an unreachable database lets it lapse.</summary>
    public static void ReleaseDumpCommit(INodeClaims mesh, string key, long generation) => ReleaseRepoLease(mesh, key, generation);

    /// <summary>Gives back a lease <see cref="TakeRepoLease"/> took; an unreachable database lets it lapse.</summary>
    public static void ReleaseRepoLease(INodeClaims mesh, string key, long generation)
    {
        try { mesh.Release(key, generation); }
        catch (Exception ex) when (IsOutage(ex) || ex is Transport.PeerRpcException) { }
    }

    /// <summary>
    /// Brings <paramref name="repoPath"/>'s checkout up to date with origin's main line before a claimed ticket's work starts
    /// (M.ORCH-T2569: every machine pulls latest before taking on a ticket). Fetch, then a fast-forward; when the checkout has
    /// commits of its own and nothing uncommitted, a merge (aborted on conflict, which a clean tree undoes exactly). Local work
    /// is never discarded: changes in the way leave the checkout as it was, said in the returned line.
    /// </summary>
    public static string SyncCheckout(string repoPath) => SyncCheckout(repoPath, fastForwardOnly: false, out _);

    /// <summary>How <see cref="SyncCheckout(string, bool, out CheckoutSync)"/> left a checkout.</summary>
    public enum CheckoutSync { UpToDate, FastForwarded, Merged, LeftAlone, FetchFailed }

    /// <summary>
    /// <see cref="SyncCheckout(string)"/> with its outcome. With <paramref name="fastForwardOnly"/> (opening a repo, M.ORCH-T3345)
    /// it never merges: a checkout behind origin with uncommitted changes, or with commits of its own (diverged), is left alone.
    /// </summary>
    public static string SyncCheckout(string repoPath, bool fastForwardOnly, out CheckoutSync outcome)
    {
        var fetch = Dispatcher.Git(repoPath, "fetch", "-q", "origin");
        if (fetch.Code != 0)
        {
            outcome = CheckoutSync.FetchFailed;
            return $"{repoPath}: couldn't fetch origin ({FirstLine(fetch.Output)}); working from what's here";
        }
        var mainline = Dispatcher.Mainline(repoPath);
        outcome = CheckoutSync.LeftAlone;
        if (Dispatcher.Git(repoPath, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim() != mainline)
            return $"{repoPath}: not on {mainline}; left as it is";
        if (Dispatcher.Git(repoPath, "merge-base", "--is-ancestor", $"origin/{mainline}", "HEAD").Code == 0)
        {
            outcome = CheckoutSync.UpToDate;
            return $"{repoPath}: up to date with origin/{mainline}";
        }
        var dirty = Dispatcher.Git(repoPath, "status", "--porcelain", "--untracked-files=no").Output.Trim().Length > 0;
        if (fastForwardOnly && dirty)
            return $"{repoPath}: behind origin/{mainline} with uncommitted changes; left as it is";
        if (Dispatcher.Git(repoPath, "merge", "--ff-only", "-q", $"origin/{mainline}").Code == 0)
        {
            outcome = CheckoutSync.FastForwarded;
            return $"{repoPath}: fast-forwarded to origin/{mainline}";
        }
        if (fastForwardOnly)
            return $"{repoPath}: has commits of its own that origin/{mainline} doesn't (diverged); left as it is, fast-forward only";
        if (dirty)
            return $"{repoPath}: behind origin/{mainline} with uncommitted changes in the way; left as it is (the landing merge brings it up)";
        if (Dispatcher.Git(repoPath, "merge", "--no-edit", "-q", $"origin/{mainline}").Code == 0)
        {
            outcome = CheckoutSync.Merged;
            return $"{repoPath}: merged origin/{mainline}";
        }
        Dispatcher.Git(repoPath, "merge", "--abort");
        return $"{repoPath}: merging origin/{mainline} conflicts with local commits; left as it was";
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no output";

    /// <summary>The nudge kind a CLI is told its ticket moved to another machine under.</summary>
    public const string MovedKind = "mesh-moved";

    /// <summary>What a CLI whose claim on <paramref name="ticket"/> went to <paramref name="machine"/> is told.</summary>
    public static string MovedPrompt(string ticket, string machine) =>
        $"{ticket}: this ticket moved to {machine.ToUpperInvariant()}; commit or drop your work. This machine no longer holds its mesh claim, so its close is refused here.";

    /// <summary>The daemon's lease keeper: every <c>ClaimLeaseMinutes / 3</c> it renews each claim this machine holds whose
    /// local assignment still stands, releases the rest, claims any local assignment the mesh doesn't have yet (made on a path
    /// that doesn't ask the mesh), and records this machine on <c>mesh_members</c>. After an outage it renews first, then sets
    /// <c>recovered_at</c>. A CLI whose ticket was granted to another machine is told so in its session (a nudge, as the other
    /// daemon messages are). The pass runs on a background task, never on the daemon's tick: a shared database that can't be
    /// reached (each connect waits at most <c>MeshConnectTimeoutSeconds</c>) never stalls the tick. The local assignments are read
    /// inside the pass, after the held claims, and a claim granted within the last pass interval is never released: a claim path
    /// records its local assignment before the mesh grants it, so neither can look orphaned. The outage mark lives in
    /// <paramref name="outageFile"/> when given, so a daemon restarted mid-outage still sets <c>recovered_at</c>. A claim whose CLI
    /// shows no progress, or that is past the lease cap, is no longer renewed and is reported stalled (M.ORCH-T2633, <see cref="LeaseProgress"/>).</summary>
    public sealed class Keeper(Func<OrchestratorSettings, INodeClaims?>? meshFor = null, Func<int, string, bool>? nudge = null, string? outageFile = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private readonly HashSet<string> told = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> stalled = new(StringComparer.OrdinalIgnoreCase);
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private bool down = outageFile is not null && File.Exists(outageFile);
        private DateTime? downSince = OutageSince(outageFile);

        /// <summary>The default outage mark, beside this machine's mesh config.</summary>
        public static string OutageFilePath => Path.Combine(Path.GetDirectoryName(MeshConfig.FilePath)!, "outage.flag");

        /// <summary>When the passes first found the shared database unreachable (UTC), kept across a daemon restart through the outage
        /// mark; null while it answers.</summary>
        public DateTime? DownSinceUtc { get { lock (gate) return downSince; } }

        private static DateTime? OutageSince(string? file)
        {
            if (file is null || !File.Exists(file)) return null;
            try
            {
                return DateTime.TryParse(File.ReadAllText(file).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                    ? at.ToUniversalTime() : File.GetLastWriteTimeUtc(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.UtcNow; }
        }

        /// <summary>Starts a pass when one is due and none is running, and hands back the log lines finished passes left:
        /// (warning, text). Never waits on the shared database; <paramref name="assignments"/> is read inside the pass.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, Func<IReadOnlyList<Assignment>> assignments, DateTime nowUtc, string? version,
            Func<Assignment, string?>? stall = null)
        {
            if ((meshFor ?? (s => For(s)))(settings) is { } mesh && (pass is null || pass.IsCompleted)
                && nowUtc - last >= TimeSpan.FromMinutes(mesh.LeaseMinutes / 3.0))
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(mesh, assignments, version, stall));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass, run synchronously; its lines are also queued for the next <see cref="Tick"/>.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Pass(INodeClaims mesh, IReadOnlyList<Assignment> assignments, string? version,
            Func<Assignment, string?>? stall = null) =>
            Pass(mesh, () => assignments, version, stall);

        /// <summary>The claims this machine holds whose leases stopped renewing for want of progress or past the lease cap
        /// (M.ORCH-T2633), with why; the lease lapses and the ticket goes back out after the orphan grace.</summary>
        public IReadOnlyList<(string Ticket, string Why)> Stalled
        {
            get { lock (gate) return [.. stalled.Select(p => (p.Key, p.Value))]; }
        }

        /// <summary>One pass, run synchronously, reading the local assignments only after the held claims. A held claim whose
        /// assignment <paramref name="stall"/> gives a reason for is neither renewed nor released (M.ORCH-T2633): its lease lapses.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Pass(INodeClaims mesh, Func<IReadOnlyList<Assignment>> loadAssignments, string? version,
            Func<Assignment, string?>? stall = null)
        {
            var lines = new List<(bool, string)>();
            var moved = new Dictionary<int, List<string>>();
            try
            {
                var held = mesh.HeldHere(mesh.LeaseMinutes * 20);
                IReadOnlyList<Assignment> assignments;
                try { assignments = loadAssignments(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return lines; }
                var stalls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in held)
                {
                    if (IsNonTicketKey(h.Ticket)) continue;
                    var mine = assignments.FirstOrDefault(a => a.TicketId.Equals(h.Ticket, StringComparison.OrdinalIgnoreCase) &&
                        ((h.Cli is { } c && a.Cli == c) || (h.Session is { } s && a.CliSession == s) || (h.Cli is null && h.Session is null)));
                    if (mine is null && h.Fresh) continue;
                    if (mine is null) mesh.Release(h.Ticket, h.Generation);
                    else if (stall?.Invoke(mine) is { } why) stalls[h.Ticket] = why;
                    else if (!mesh.Renew(h.Ticket, h.Generation))
                        lines.Add((true, $"mesh: lost the lease on {h.Ticket}; it was granted elsewhere, so this machine's work on it can't close it (commit or drop it)"));
                }
                var known = held.Select(h => h.Ticket).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var a in assignments.Where(a => a.IsClaim && !known.Contains(a.TicketId)))
                {
                    // A stalled claim isn't taken again here; once another machine holds it, the claim below tells its CLI so.
                    if (stall?.Invoke(a) is { } why)
                    {
                        var owner = mesh.Holder(a.TicketId)?.Machine;
                        if (owner is null || owner.Equals(mesh.Machine, StringComparison.OrdinalIgnoreCase))
                        {
                            stalls[a.TicketId] = why;
                            continue;
                        }
                    }
                    var grant = mesh.Claim(a.TicketId, a.Repo, a.Cli, a.CliSession, a.Account);
                    if (grant.Granted) continue;
                    if (grant.Refused is { } refused)
                    {
                        if (told.Add($"{a.TicketId}|refused")) lines.Add((true, $"mesh: {a.TicketId}: {refused}"));
                        continue;
                    }
                    var holder = grant.Holder ?? "another machine";
                    lines.Add((true, $"mesh: {a.TicketId} is claimed on {holder}; this machine's claim on it isn't exclusive"));
                    if (a.Cli is { } pid && grant.Holder is not null && !grant.Holder.Equals(mesh.Machine, StringComparison.OrdinalIgnoreCase)
                        && told.Add($"{a.TicketId}|{pid}|{grant.Generation}"))
                    {
                        if (!moved.TryGetValue(pid, out var list)) moved[pid] = list = [];
                        list.Add(MovedPrompt(a.TicketId, grant.Holder));
                    }
                }
                lock (gate)
                {
                    foreach (var (ticket, why) in stalls.Where(p => !stalled.ContainsKey(p.Key)))
                        lines.Add((true, $"mesh: {ticket} stalled: {why}; its lease is no longer renewed, so it lapses and the ticket goes back out after the orphan grace"));
                    foreach (var ticket in stalled.Keys.Where(t => !stalls.ContainsKey(t)))
                        lines.Add((false, $"mesh: {ticket} is no longer stalled (progress again, or its claim ended)"));
                    stalled.Clear();
                    foreach (var p in stalls) stalled[p.Key] = p.Value;
                }
                mesh.Heartbeat(version);
                if (down)
                {
                    mesh.MarkRecovered();
                    lines.Add((false, "mesh: the shared database is back; claims renewed and recovered_at set, so no lapsed claim requeues before the grace"));
                }
                SetDown(false);
            }
            catch (Exception ex) when (IsOutage(ex))
            {
                if (!down) lines.Add((true, $"mesh: the shared database is unreachable ({FirstLine(ex)}); no new claims until it's back, running work carries on"));
                SetDown(true);
            }
            catch (Exception ex)
            {
                lines.Add((true, $"mesh: the lease pass failed ({ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()})"));
            }
            var leave = nudge ?? ((pid, text) => CliNudges.Leave(new ContextCycler().Directory, pid, MovedKind, text));
            foreach (var (pid, texts) in moved)
                if (leave(pid, string.Join(Environment.NewLine, texts)))
                    lines.Add((false, $"mesh: told CLI {pid} its ticket moved: {string.Join("; ", texts)}"));
            lock (gate) pending.AddRange(lines);
            return lines;
        }

        private void SetDown(bool value)
        {
            lock (gate)
                if (value != downSince.HasValue) downSince = value ? DateTime.UtcNow : null;
            if (down == value && (outageFile is null || File.Exists(outageFile) == value)) return;
            down = value;
            if (outageFile is null) return;
            try
            {
                if (value)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(outageFile)!);
                    File.WriteAllText(outageFile, DateTime.UtcNow.ToString("O"));
                }
                else File.Delete(outageFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The daemon's pairing pass (M.ORCH-T2592): every <c>MeshPairCheckSeconds</c> it reads <c>mesh_members</c>, logs each
    /// member that went quiet past <c>MeshPeerStaleSeconds</c> (and its return), and pairs with every live member on this protocol that
    /// has a gateway and isn't a peer remote here yet, as <c>orchestrator mesh join</c> does, so a new machine shows on every Team Wall
    /// without a manual step. Only once this machine's own row carries its gateway URL (<c>orchestrator mesh serve</c>), since a peer
    /// admits nobody it can't reach back. Like <see cref="Keeper"/>, the pass runs on a background task, never on the daemon's tick.
    /// A peer that refused this machine's peer key (<paramref name="refusedPeers"/>, M.ORCH-T2602) is paired again with a fresh nonce,
    /// at most once every <c>MeshRepairMinutes</c>, and <paramref name="repairedPeer"/> is told once it is. A refusal is believed only
    /// when the key kept here now is refused too (<paramref name="keyWorks"/>, M.ORCH-T2821): a stale client presenting an older key
    /// never makes this machine pair again, which would re-key the peer and strand every other client.
    /// When <c>mesh.transport</c> includes the MindAttic transport (M.ORCH-T5188) live members are kept by their NodeId on
    /// <paramref name="roster"/> (<see cref="MeshJoin.KeepMembers"/>), with no gateway URL on either row: all of them under
    /// <c>mindattic</c>, where nothing is paired over a URL, and under <c>both</c> those with no URL.</summary>
    public sealed class Pairer(Action<GatewayRemote> keep, Func<OrchestratorSettings, MeshMembers?>? membersFor = null, MeshJoin.JoinCall? call = null,
        string? gatewayDirectory = null, Func<IReadOnlyList<string>>? refusedPeers = null, Action<string>? repairedPeer = null,
        Func<GatewayRemote, Task<bool>>? keyWorks = null, Func<Transport.RosterBody?>? roster = null)
    {
        private readonly Func<Transport.RosterBody?> roster = roster ?? HeldRoster();
        private static Func<Transport.RosterBody?> HeldRoster()
        {
            var store = new Transport.RosterStore(Transport.RosterStore.DefaultFile);
            return () => store.Roster;
        }

        // A peer key makes its holder the owner's own peer, so a kept node, or any machine while the roster can't say, is never paired
        // with (M.ORCH-T5002).
        private readonly Func<bool> rosterUnreadable = roster is null ? () => new Transport.RosterStore(Transport.RosterStore.DefaultFile).Unreadable : () => false;

        private bool saidNoRoster;
        private readonly Dictionary<string, DateTime> repairedAt = new(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private readonly HashSet<string> lost = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> refused = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> waiting = new(StringComparer.OrdinalIgnoreCase);
        private Task? pass;
        private DateTime last = DateTime.MinValue;

        /// <summary>Starts a pass when one is due and none is running, and hands back the lines finished passes left.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((pass is null || pass.IsCompleted) && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshPairCheckSeconds))
                && (membersFor ?? (s => MeshMembers.For(s)))(settings) is { } members)
            {
                last = nowUtc;
                var remotes = settings.Gateway.Remotes.ToList();
                var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.MeshJoinTimeoutSeconds));
                var transport = settings.Gateway.MeshTransport;
                var joinCall = call ?? MeshJoin.Over(transport, MeshJoin.Link(timeout), MeshJoin.Http(timeout));
                pass = Task.Run(() => Pass(members, remotes, joinCall, settings.MeshPeerStaleSeconds, settings.MeshPairYieldSeconds, settings.MeshRepairMinutes, transport));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass; its lines are also queued for the next <see cref="Tick"/>.</summary>
        public async Task<IReadOnlyList<(bool Warn, string Line)>> Pass(MeshMembers members, IReadOnlyList<GatewayRemote> remotes, MeshJoin.JoinCall joinCall, int staleSeconds,
            int yieldSeconds = 0, int repairMinutes = 30, string? transport = null)
        {
            var lines = new List<(bool, string)>();
            try
            {
                var rows = members.List();
                var now = members.DbNow();
                foreach (var r in rows.Where(r => !string.Equals(r.Machine, members.Machine, StringComparison.OrdinalIgnoreCase)))
                {
                    var stale = MeshCompat.IsStale(r.LastSeen, now, staleSeconds);
                    if (stale && lost.Add(r.Machine)) lines.Add((true, $"mesh: {MeshPeers.Unreachable(r.Machine, DateTime.SpecifyKind(r.LastSeen, DateTimeKind.Utc))}"));
                    else if (!stale && lost.Remove(r.Machine)) lines.Add((false, $"mesh: {r.Machine.ToUpperInvariant()} is back"));
                }
                var (link, direct) = Transport.PeerRpc.HttpRoute(transport);
                if (link && roster() is { } nodes)
                {
                    saidNoRoster = false;
                    Report(MeshJoin.KeepMembers(nodes, members.Machine, rows, remotes, linkOnly: !direct, again: false, keep, DateTimeOffset.UtcNow,
                        m => !MeshCompat.IsStale(m.LastSeen, now, staleSeconds)), [], lines);
                }
                else if (link && !direct && !saidNoRoster)
                {
                    saidNoRoster = true;
                    lines.Add((true, "mesh: this machine holds no mesh roster, so it keeps no new peers; enrol it with a join code (orchestrator mesh join <CODE>)"));
                }
                if (direct && rows.FirstOrDefault(r => string.Equals(r.Machine, members.Machine, StringComparison.OrdinalIgnoreCase)) is { GatewayUrl: { Length: > 0 } })
                {
                    // A peer that refused this machine's key leaves the remotes PairAsync sees, so it pairs again with a fresh nonce;
                    // the refusing side starts it whatever the names, as only it knows its key is dead.
                    var refusing = (refusedPeers?.Invoke() ?? []).ToList();
                    if (keyWorks is not null)
                        foreach (var n in refusing.ToList())
                        {
                            if (remotes.FirstOrDefault(r => GatewayRemotes.IsMeshPeer(r) && string.Equals(r.Name, n, StringComparison.OrdinalIgnoreCase)) is not { } held
                                || !await keyWorks(held).ConfigureAwait(false)) continue;
                            refusing.Remove(n);
                            repairedPeer?.Invoke(n);
                            lines.Add((false, $"mesh: {n} still takes this machine's peer key; the refusal came from a client with an older key, so not pairing again"));
                        }
                    var repairing = refusing
                        .Where(n => !repairedAt.TryGetValue(n, out var at) || now - at >= TimeSpan.FromMinutes(Math.Max(1, repairMinutes)))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in repairing) repairedAt[n] = now;
                    var kept = remotes.Where(r => !repairing.Contains(r.Name)).ToList();
                    var results = await MeshJoin.PairAsync(members, kept, false, joinCall, keep, gatewayDirectory, CancellationToken.None,
                        m => !MeshCompat.IsStale(m.LastSeen, now, staleSeconds)
                             && !(roster()?.IsKept(m.Machine, DateTimeOffset.UtcNow) ?? rosterUnreadable())
                             && (repairing.Contains(m.Machine) || Initiates(members.Machine, m.Machine, now, yieldSeconds))).ConfigureAwait(false);
                    Report(results, refusing, lines);
                }
            }
            catch (Exception ex) when (IsOutage(ex))
            {
                // The lease pass reports the shared database being unreachable; pairing waits for the next look.
            }
            catch (Exception ex)
            {
                lines.Add((true, $"mesh: the pairing pass failed ({ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()})"));
            }
            lock (gate) pending.AddRange(lines);
            return lines;
        }

        /// <summary>Adds what <paramref name="results"/> say to <paramref name="lines"/>, a repeated problem once.</summary>
        private void Report(IReadOnlyList<MeshJoin.Paired> results, IReadOnlyList<string> refusing, List<(bool, string)> lines)
        {
            foreach (var p in results)
            {
                if (p.Ok) waiting.Remove(p.Machine);
                if (p.Ok && refusing.Contains(p.Machine, StringComparer.OrdinalIgnoreCase))
                {
                    refused.Remove(p.Machine);
                    repairedPeer?.Invoke(p.Machine);
                    lines.Add((false, $"mesh: paired with {p.Machine} again; it had refused this machine's peer key"));
                }
                else if (p.Ok)
                {
                    refused.Remove(p.Machine);
                    lines.Add((false, $"mesh: paired with {p.Machine}; its CLIs show on the Team Wall"));
                }
                else if (!refused.TryGetValue(p.Machine, out var was) || was != p.Problem)
                {
                    refused[p.Machine] = p.Problem ?? "";
                    lines.Add((true, $"mesh: {p.Machine} refused pairing or didn't answer: {p.Problem}"));
                }
            }
        }

        /// <summary>Whether this machine starts pairing with <paramref name="peer"/> (M.ORCH-T2600): of two unpaired machines only the
        /// one whose name sorts lower does, so they never mint keys at each other at once and leave one direction with a replaced key.
        /// The other waits <paramref name="yieldSeconds"/> (by the database's clock) from when it first found the peer unpaired, then
        /// pairs itself, in case the lower one already holds it as a peer remote and so never will.</summary>
        internal bool Initiates(string self, string peer, DateTime dbNow, int yieldSeconds)
        {
            if (string.Compare(self, peer, StringComparison.OrdinalIgnoreCase) < 0) return true;
            if (!waiting.TryGetValue(peer, out var since)) waiting[peer] = since = dbNow;
            return dbNow - since >= TimeSpan.FromSeconds(Math.Max(0, yieldSeconds));
        }
    }
}
