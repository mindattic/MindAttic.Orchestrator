using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>NAT traversal's numbers as a live node runs them (M.ORCH-T3793, docs/electron/mesh-transport.md section 13): the
/// rendezvous addresses (<c>MeshRendezvous</c>, in order, comma-separated; empty for none) and port, how often the node registers,
/// how long one of several may take to answer and how often the earlier ones are tried again (M.ORCH-T5477), LAN discovery, and the
/// path selector's numbers. Each is a bounded setting.</summary>
public sealed record MeshTraversalOptions(string Rendezvous, int RendezvousPort, TimeSpan Register, TimeSpan RendezvousAnswer, TimeSpan RendezvousReturn, bool LanDiscovery, TimeSpan LanAnnounce, PathOptions Paths)
{
    /// <summary>The longest rendezvous address taken (a DNS name's limit).</summary>
    public const int MaxRendezvousLength = 253;

    public static MeshTraversalOptions From(OrchestratorSettings s) => new(
        s.MeshRendezvous ?? "",
        s.MeshRendezvousPort,
        TimeSpan.FromSeconds(s.MeshRendezvousRegisterSeconds),
        TimeSpan.FromSeconds(s.MeshRendezvousAnswerSeconds),
        TimeSpan.FromSeconds(s.MeshRendezvousReturnSeconds),
        s.MeshLanDiscovery,
        TimeSpan.FromSeconds(s.MeshLanAnnounceSeconds),
        PathOptions.From(s));

    public static MeshTraversalOptions Default { get; } = From(new OrchestratorSettings());

    /// <summary>The rendezvous https addresses in order; empty when none is set or any entry isn't one.</summary>
    public IReadOnlyList<Uri> RendezvousUris => RendezvousAddresses(Rendezvous, RendezvousPort);

    /// <summary>The entries of a <c>MeshRendezvous</c> value, in order.</summary>
    public static IReadOnlyList<string> RendezvousEntries(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Each of <paramref name="text"/>'s entries as <see cref="RendezvousAddress"/> reads it, repeats left out; empty when
    /// any entry isn't an address, so a mistyped one isn't silently skipped.</summary>
    public static IReadOnlyList<Uri> RendezvousAddresses(string? text, int port)
    {
        var uris = RendezvousEntries(text).Select(e => RendezvousAddress(e, port)).ToList();
        return uris.Contains(null) ? [] : [.. uris.OfType<Uri>().Distinct()];
    }

    /// <summary><paramref name="text"/> (<c>host</c>, <c>host:port</c> or <c>https://host[:port]</c>) as the rendezvous's https
    /// address, at <paramref name="port"/> when it names none; null when it is empty or anything else.</summary>
    public static Uri? RendezvousAddress(string? text, int port)
    {
        var t = (text ?? "").Trim().TrimEnd('/');
        if (t.Length == 0 || t.Length > MaxRendezvousLength + 14) return null;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || uri.PathAndQuery != "/" || uri.Fragment.Length > 0 || uri.Host.Length > MaxRendezvousLength
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return null;
        var named = Regex.IsMatch(t, @":\d+$");
        if (!named && port is < 1 or > 65535) return null;
        return new UriBuilder(Uri.UriSchemeHttps, uri.Host, named ? uri.Port : port, "/").Uri;
    }
}

/// <summary>What <see cref="MeshTraversal"/> needs of the rendezvous (<see cref="RendezvousClient"/>, or a fake in tests).</summary>
public interface IRendezvousClient : IDisposable
{
    /// <summary>The rendezvous's certificate as its TLS handshake proved it (its key signs the reflexive echo); null before one.</summary>
    X509Certificate2? ServerCertificate { get; }

    /// <summary>The signed roster the last <c>/presence</c> answer carried; null when it carried none.</summary>
    RevocationList? Roster { get; }

    /// <summary>The address of the host this node is with; null when the client doesn't say.</summary>
    Uri? Address => null;

    Task<IPEndPoint?> RegisterAsync(IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel = default);

    /// <summary>Offers <paramref name="roster"/> at <c>POST /roster</c>; null when kept, else why not.</summary>
    Task<string?> OfferRosterAsync(RevocationList roster, CancellationToken cancel = default);

    Task<PunchSignal?> PunchAsync(string peerNodeId, CancellationToken cancel = default);

    Task<IReadOnlyList<PunchSignal>> SignalsAsync(TimeSpan wait, CancellationToken cancel = default);
}

/// <summary>
/// NAT traversal wired into a live node (M.ORCH-T3793, docs/electron/mesh-transport.md sections 6 to 8). With a rendezvous set
/// (one of several through <see cref="RendezvousList"/>),
/// <see cref="MeshLinkHost"/> dials each roster member through <see cref="DialAsync"/>: <see cref="PathSelector.Dialer"/> over the
/// member's LAN hint (<see cref="Hint"/>, from <see cref="LanDiscovery"/>), the rendezvous's punch signal and its overlay address.
/// <see cref="Start"/> registers this node every <see cref="MeshTraversalOptions.Register"/> (its LAN addresses and the public
/// address the rendezvous's echo saw its punch port at, <see cref="Candidates.Registration"/>), keeps the roster in step with the
/// rendezvous's (the newer one is kept here or offered there, M.ORCH-T3792), and long-polls <c>/signals</c>, answering each punch
/// the other side asked for with <see cref="PathSelector.AnswerAsync"/>. Nothing logged is key material.
/// </summary>
public sealed class MeshTraversal(
    MeshTraversalOptions options,
    int quicPort,
    IRendezvousClient? rendezvous,
    Func<string, Func<PeerCandidate, CancellationToken, Task<IPeerLink>>> dialVia,
    Func<string, IPeerLink?> current,
    Action<IPeerLink> adopt,
    Func<CancellationToken, Task<IPEndPoint?>> observe,
    Func<IReadOnlyList<IPAddress>> lanAddresses,
    Func<string, CancellationToken, Task<IReadOnlyList<IPEndPoint>>> overlay,
    Func<RevocationList?> heldRoster,
    Func<RevocationList, string?> keepRoster,
    Func<Task> rosterKept,
    Action<string> log) : IDisposable
{
    private readonly PathSelector selector = new(options.Paths, log);
    private readonly ConcurrentDictionary<string, LanPeerHint> hints = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> refusedTold = new(StringComparer.Ordinal);
    private string? lastProblem;
    private bool echoMissed;
    private volatile RendezvousStatus? status;

    public MeshTraversalOptions Options => options;

    /// <summary>The traversal of a node whose links <paramref name="manager"/> keeps, through the first of
    /// <paramref name="rendezvousUris"/> that answers; a newer roster from it is kept in <paramref name="store"/> (checked against
    /// <paramref name="root"/>) and <paramref name="rosterKept"/> runs.</summary>
    public static MeshTraversal For(MeshTraversalOptions options, IReadOnlyList<Uri> rendezvousUris, PeerConnectionManager manager, RosterStore store,
        X509Certificate2 root, Func<Task> rosterKept, Action<string> log)
    {
        var link = manager.Options;
        var client = new RendezvousList(
            [.. rendezvousUris.Select(uri => new RendezvousHost(uri, new RendezvousClient(uri, manager.Self, options.Register + options.Register + link.Handshake)))],
            options.RendezvousAnswer, options.RendezvousReturn, log);
        var punch = new PunchPort(options.Paths.PunchPort);
        var selector = new PathSelector(options.Paths, log);
        return new MeshTraversal(options, link.QuicPort, client,
            peer => selector.Dial(peer, manager.Self, link, punch, client.Address),
            manager.Link,
            l => manager.Adopt(l),
            cancel => ObserveAsync(client, punch, client.Address, options.Paths.PunchTimeout, cancel),
            LocalAddresses,
            (machine, cancel) => OverlayAsync(machine, link.QuicPort, cancel),
            () => store.Signed,
            incoming => store.Offer(incoming, root, DateTimeOffset.UtcNow),
            rosterKept,
            log);
    }

    /// <summary>The traversal of a node with no rendezvous set (M.ORCH-T4475): each member is dialled on its LAN hint from
    /// <see cref="LanDiscovery"/>, then on its overlay address; nothing registers, punches or relays.</summary>
    public static MeshTraversal LanOnly(MeshTraversalOptions options, PeerConnectionManager manager, Action<string> log)
    {
        var link = manager.Options;
        var selector = new PathSelector(options.Paths, log);
        return new MeshTraversal(options, link.QuicPort, null,
            peer => selector.Dial(peer, manager.Self, link, null, null),
            manager.Link,
            l => manager.Adopt(l),
            _ => Task.FromResult<IPEndPoint?>(null),
            LocalAddresses,
            (machine, cancel) => OverlayAsync(machine, link.QuicPort, cancel),
            () => null,
            _ => "no rendezvous is set",
            () => Task.CompletedTask,
            log);
    }

    /// <summary>Whether a rendezvous is set; without one only the LAN hint and the overlay address are dialled.</summary>
    public bool HasRendezvous => rendezvous is not null;

    /// <summary>How the last registration went (M.ORCH-T5182); null without a rendezvous.</summary>
    public RendezvousStatus? Status => rendezvous is null ? null
        : status ?? new RendezvousStatus(rendezvous.Address?.Authority, false, DateTimeOffset.UtcNow, Problem: "the first registration hasn't been answered yet");

    /// <summary>A LAN announcement heard from a member: its addresses are tried first the next time it is dialled.</summary>
    public void Hint(LanPeerHint hint) => hints[hint.NodeId] = hint;

    /// <summary>The member's LAN hint while it is fresh.</summary>
    public LanPeerHint? HintFor(string nodeId) =>
        hints.TryGetValue(nodeId, out var hint) && DateTimeOffset.UtcNow - hint.SeenAt <= LanDiscovery.MaxAge ? hint : null;

    /// <summary>The dial <see cref="PeerConnectionManager.Keep"/> runs for <paramref name="member"/>.</summary>
    public Task<IPeerLink> DialAsync(RosterMember member, CancellationToken cancel) =>
        selector.Dialer(c => CandidatesAsync(member, c), dialVia(member.NodeId), adopt)(cancel);

    /// <summary>The member's candidates now: its LAN hint, the rendezvous's punch signal (which also has the member punch toward
    /// this node) and its overlay address; whichever can't be had is left out.</summary>
    public async Task<IReadOnlyList<PeerCandidate>> CandidatesAsync(RosterMember member, CancellationToken cancel)
    {
        PunchSignal? signal = null;
        if (rendezvous is not null)
            try { signal = await rendezvous.PunchAsync(member.NodeId, cancel).ConfigureAwait(false); }
            catch (Exception e) when (!cancel.IsCancellationRequested) { log($"mesh rendezvous: no punch toward {Short(member.NodeId)} ({e.Message})"); }
        IReadOnlyList<IPEndPoint> overlayAt = [];
        try { overlayAt = await overlay(member.Machine, cancel).ConfigureAwait(false); }
        catch (Exception e) when (!cancel.IsCancellationRequested && e is SocketException or ArgumentException) { }
        var hint = HintFor(member.NodeId);
        if (Candidates.RefusesAny(hint, signal, overlayAt) && refusedTold.TryAdd(member.NodeId, 0))
            log($"mesh links: Tailscale is forbidden; {Short(member.NodeId)}'s Tailscale addresses and the overlay aren't dialled");
        return Candidates.Order(hint, signal, overlayAt, options.Paths.MaxCandidates);
    }

    /// <summary>Runs the registration and signal loops until <paramref name="stop"/>; nothing without a rendezvous.</summary>
    public void Start(CancellationToken stop)
    {
        if (rendezvous is null) return;
        _ = RegisterLoopAsync(stop);
        _ = SignalLoopAsync(stop);
    }

    /// <summary>One registration: this node's candidates (with the echo's view of its punch port, registered again when that
    /// changed), then the roster brought in step; <see cref="Status"/> says how it went. Returns the reflexive address registered.</summary>
    public async Task<IPEndPoint?> RegisterOnceAsync(IPEndPoint? reflexive, CancellationToken cancel)
    {
        if (rendezvous is null) return reflexive;
        var asked = Stopwatch.StartNew();
        try { await rendezvous.RegisterAsync(Candidates.Registration(lanAddresses(), quicPort, reflexive), null, cancel).ConfigureAwait(false); }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            status = new RendezvousStatus(rendezvous.Address?.Authority, false, DateTimeOffset.UtcNow, HeldRosterVersion: heldRoster()?.Read()?.Version, Problem: e.Message);
            throw;
        }
        var registered = new RendezvousStatus(rendezvous.Address?.Authority, true, DateTimeOffset.UtcNow, asked.Elapsed.TotalMilliseconds,
            status?.Reflexive, rendezvous.Roster?.Read()?.Version, heldRoster()?.Read()?.Version);
        status = registered;
        await SyncRosterAsync(cancel).ConfigureAwait(false);
        var seen = await observe(cancel).ConfigureAwait(false);
        // One lost datagram isn't a silent echo: the address goes only when two rounds in a row had no answer.
        var known = seen?.ToString() ?? (echoMissed ? null : registered.Reflexive);
        echoMissed = seen is null;
        status = registered with { Reflexive = known, HeldRosterVersion = heldRoster()?.Read()?.Version };
        if (seen is not null && !seen.Equals(reflexive))
        {
            reflexive = seen;
            await rendezvous.RegisterAsync(Candidates.Registration(lanAddresses(), quicPort, reflexive), null, cancel).ConfigureAwait(false);
        }
        return reflexive;
    }

    /// <summary>Keeps the rendezvous's roster here when it is newer, or offers this node's there when this one is.</summary>
    public async Task SyncRosterAsync(CancellationToken cancel)
    {
        if (rendezvous is null) return;
        var held = heldRoster();
        var heldVersion = held?.Read()?.Version ?? 0;
        if (rendezvous.Roster is { } theirs)
        {
            var version = theirs.Read()?.Version ?? 0;
            if (version > heldVersion)
            {
                if (keepRoster(theirs) is { } problem) Problem($"mesh rendezvous: its roster v{version} wasn't kept ({problem})");
                else
                {
                    log($"mesh rendezvous: kept its roster v{version}");
                    await rosterKept().ConfigureAwait(false);
                }
                return;
            }
            if (version == heldVersion) return;
        }
        if (held is null || heldVersion == 0) return;
        if (await rendezvous.OfferRosterAsync(held, cancel).ConfigureAwait(false) is { } refused)
            Problem($"mesh rendezvous: it didn't keep roster v{heldVersion} ({refused})");
        else log($"mesh rendezvous: offered it roster v{heldVersion}");
    }

    /// <summary>Answers one punch signal the other side asked for.</summary>
    public async Task AnswerAsync(PunchSignal signal, CancellationToken cancel)
    {
        try
        {
            await selector.AnswerAsync(signal, HintFor(signal.PeerNodeId), current(signal.PeerNodeId), dialVia(signal.PeerNodeId), adopt, cancel)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested) { log($"mesh rendezvous: answering {Short(signal.PeerNodeId)}'s punch failed: {e.Message}"); }
    }

    private async Task RegisterLoopAsync(CancellationToken stop)
    {
        IPEndPoint? reflexive = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                reflexive = await RegisterOnceAsync(reflexive, stop).ConfigureAwait(false);
                lastProblem = null;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { Problem($"mesh rendezvous: registering failed: {e.Message}"); }
            try { await Task.Delay(options.Register, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task SignalLoopAsync(CancellationToken stop)
    {
        if (rendezvous is null) return;
        while (!stop.IsCancellationRequested)
        {
            var asked = Stopwatch.StartNew();
            IReadOnlyList<PunchSignal> signals;
            try { signals = await rendezvous.SignalsAsync(options.Register, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception) { signals = []; }
            foreach (var signal in signals) _ = AnswerAsync(signal, stop);
            if (signals.Count > 0 || asked.Elapsed >= options.Register / 2) continue;
            try { await Task.Delay(options.Register, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Problem(string message)
    {
        if (message == lastProblem) return;
        lastProblem = message;
        log(message);
    }

    /// <summary>This machine's unicast addresses on interfaces that are up, loopback and IPv6 link-local left out, and Tailscale's
    /// while Tailscale is forbidden (M.ORCH-T4440), so they are neither registered nor announced.</summary>
    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
                .Where(a => !IPAddress.IsLoopback(a) && !a.IsIPv6LinkLocal && !Candidates.Refused(a))
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private static async Task<IReadOnlyList<IPEndPoint>> OverlayAsync(string machine, int port, CancellationToken cancel) =>
        string.IsNullOrWhiteSpace(machine) ? []
            : (await Dns.GetHostAddressesAsync(machine, cancel).ConfigureAwait(false)).Take(2).Select(a => new IPEndPoint(a, port)).ToList();

    private static async Task<IPEndPoint?> ObserveAsync(IRendezvousClient client, PunchPort punch, Uri rendezvous, TimeSpan timeout, CancellationToken cancel)
    {
        if (client.ServerCertificate is not { } certificate) return null;
        var addresses = await Dns.GetHostAddressesAsync(rendezvous.DnsSafeHost, cancel).ConfigureAwait(false);
        if (addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !Candidates.Refused(a)) is not { } address) return null;
        using var key = certificate.GetECDsaPublicKey();
        return key is null ? null : await punch.ObserveAsync(new IPEndPoint(address, rendezvous.Port), key, timeout, cancel).ConfigureAwait(false);
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;

    public void Dispose() => rendezvous?.Dispose();
}

/// <summary>
/// An issuer's side of the rendezvous's join mailbox (M.ORCH-T4501, docs/electron/mesh-transport.md section 4): while a join code is
/// live in <paramref name="codes"/>, it asks the rendezvous every <paramref name="poll"/> for the letters waiting on that code's handle
/// (<see cref="EnrolWire.Handle"/>), opens each under the code (<see cref="EnrolWire.Open"/>), runs it through
/// <paramref name="enrol"/> (the step <c>POST /mesh/enrol</c> runs, bound to <see cref="EnrolWire.MailboxChainHash"/>) and posts the
/// answer back sealed. A submit only makes the join wait for <c>orchestrator mesh approve</c>, as at the gateway: nothing is issued
/// without a person. A letter that doesn't open under the code is answered 403. Only the handle's first characters, the step and the
/// outcome are logged, never a body.
/// </summary>
public sealed class JoinMailboxIssuer(RendezvousClient rendezvous, string codesFile,
    Func<string, string, string, string, CancellationToken, Task<(int ExitCode, string Output)>> enrol, TimeSpan poll, Action<string> log)
{
    private readonly JoinCodes codes = new(codesFile);

    /// <summary>Runs until <paramref name="stop"/>; a rendezvous that doesn't answer is tried again on the next round.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // A node that never made a code has no file, and gets none from this.
                if (File.Exists(codesFile))
                    foreach (var mailbox in codes.LiveMailboxes(DateTimeOffset.UtcNow))
                        await AnswerAsync(mailbox, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
            {
                log($"join mailbox: the rendezvous didn't answer ({ex.GetType().Name})");
            }
            try { await Task.Delay(poll, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task AnswerAsync(string mailbox, CancellationToken stop)
    {
        var handle = EnrolWire.Handle(mailbox);
        foreach (var letter in await rendezvous.JoinPendingAsync(handle, stop).ConfigureAwait(false))
        {
            var step = letter.Step == JoinStep.Submit ? "submit" : "collect";
            int status;
            string answer;
            byte[]? plain = null, body = null;
            try { body = Convert.FromBase64String(letter.Body); }
            catch (FormatException) { }
            if (body is not null) plain = EnrolWire.Open(mailbox, EnrolWire.FromJoiner, body);
            if (plain is null) (status, answer) = (403, """{"error":"the letter wasn't sealed with this code"}""");
            else
            {
                var (exit, output) = await enrol(step, "rendezvous", Convert.ToHexString(EnrolWire.MailboxChainHash(handle)),
                    System.Text.Encoding.UTF8.GetString(plain), stop).ConfigureAwait(false);
                var json = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.StartsWith('{'));
                (status, answer) = exit switch
                {
                    EnrolWire.Ok when json is not null => (200, json),
                    EnrolWire.Waiting when json is not null => (202, json),
                    EnrolWire.Refused => (403, json ?? """{"error":"refused"}"""),
                    _ => (403, """{"error":"the issuer couldn't run the enrol step"}"""),
                };
            }
            var delivered = await rendezvous.JoinAnswerAsync(handle, letter.Id, status,
                EnrolWire.Seal(mailbox, EnrolWire.FromIssuer, System.Text.Encoding.UTF8.GetBytes(answer), body), stop).ConfigureAwait(false);
            if (status != 202) log($"join mailbox {handle[..7]}: {step} answered {status}{(delivered ? "" : ", but the letter was gone")}");
        }
    }
}
