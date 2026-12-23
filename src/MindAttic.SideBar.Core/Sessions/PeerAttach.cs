using System.Net.WebSockets;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>A CLI on another mesh machine, as <c>orchestrator attach &lt;machine&gt;:&lt;session&gt;</c> names it (M.ORCH-T5479).</summary>
/// <param name="Machine">The machine, as the mesh roster names it.</param>
/// <param name="Id">The session's id there.</param>
public sealed record PeerSession(string Machine, string Id)
{
    /// <summary>The longest machine name or session id taken from another machine.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Whether <paramref name="name"/>, a machine's name or a session's id, may go on a command line (M.ORCH-T5570): ASCII
    /// letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, not starting with <c>-</c>. Windows Terminal starts a new command at a
    /// <c>;</c> however it is quoted, and a peer chooses its own session ids.</summary>
    public static bool IsSafeName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && name[0] != '-' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>Whether <paramref name="target"/>, a session's id or a peer's <see cref="Address"/>, may go on a command line.</summary>
    public static bool IsSafeTarget(string? target) => IsSafeName(target) || Parse(target) is not null;

    /// <summary>What names this CLI on this machine: its viewer slot, its window's closing mark and its attach's argument. The
    /// machine in lower case, so every way of naming it takes the same slot.</summary>
    public string Address => $"{Machine.ToLowerInvariant()}:{Id}";

    /// <summary>The CLI behind sidebar tab <paramref name="tabId"/> when it is another machine's ("gateway/session",
    /// <see cref="TeamWall.KeyOf"/>); null for this machine's own, whose tab ids have no slash, and for a name <see cref="IsSafeName"/>
    /// refuses.</summary>
    public static PeerSession? OfTab(string? tabId)
    {
        var at = tabId?.IndexOf('/') ?? -1;
        return at > 0 && IsSafeName(tabId![..at]) && IsSafeName(tabId[(at + 1)..]) ? new PeerSession(tabId[..at], tabId[(at + 1)..]) : null;
    }

    /// <summary>What names tab <paramref name="tabId"/>'s viewer slot and window here: a peer's <see cref="Address"/>, else the tab id.</summary>
    public static string SlotOf(string tabId) => OfTab(tabId)?.Address ?? tabId;

    /// <summary>Whether it names this machine itself, whose CLIs are attached to by their id alone.</summary>
    public bool IsHere => string.Equals(Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="text"/> as <c>machine:session</c>; null when it isn't one (a session id has no colon) or
    /// <see cref="IsSafeName"/> refuses either.</summary>
    public static PeerSession? Parse(string? text)
    {
        var at = text?.IndexOf(':') ?? -1;
        if (at <= 0) return null;
        var (machine, id) = (text![..at].Trim(), text[(at + 1)..].Trim());
        return IsSafeName(machine) && IsSafeName(id) ? new PeerSession(machine, id) : null;
    }
}

/// <summary>Where a peer's CLI stands, as its machine answered over the mesh link.</summary>
public enum PeerSessionState
{
    /// <summary>Its machine lists it as running.</summary>
    Running,
    /// <summary>Its machine answered and doesn't list it, or lists it as exited.</summary>
    Gone,
    /// <summary>Its machine couldn't be asked: no link, or no gateway here.</summary>
    Unreachable,
    /// <summary>This machine's mesh doesn't name its machine, or that one refuses this: revoked, removed or never a member.</summary>
    Refused,
}

/// <summary>How a supervised attach waits out a lost link (M.ORCH-T5572): each wait twice the last, up to <paramref name="most"/>, until
/// <paramref name="giveUp"/> has passed since it was lost, or its machine is refused twice running (once can be a gateway starting).</summary>
public sealed class PeerReattach(TimeSpan first, TimeSpan most, TimeSpan giveUp)
{
    private DateTime? since;
    private TimeSpan wait;
    private int refusals;

    /// <summary>The attach ended after it ran for <paramref name="ran"/>: longer than the longest wait, it was attached, and the waits
    /// start over.</summary>
    public void Ended(TimeSpan ran)
    {
        if (ran <= most) return;
        (since, wait, refusals) = (null, TimeSpan.Zero, 0);
    }

    /// <summary>How long to wait before asking again, its machine being <paramref name="state"/> now; or why to stop.</summary>
    public (TimeSpan Wait, string? Stop) Next(PeerSessionState state, DateTime nowUtc)
    {
        refusals = state == PeerSessionState.Refused ? refusals + 1 : 0;
        if (refusals > 1) return (default, "its machine isn't in this machine's mesh any more, or refuses it");
        since ??= nowUtc;
        if (nowUtc - since.Value >= giveUp) return (default, $"its machine couldn't be reached for {giveUp.TotalMinutes:0} min");
        wait = wait == TimeSpan.Zero ? first : wait * 2 < most ? wait * 2 : most;
        return (wait, null);
    }
}

/// <summary>
/// <c>orchestrator attach &lt;machine&gt;:&lt;session&gt;</c>'s other end (M.ORCH-T5479, docs/plans/MESH-ELECTRON-LINK.md): the CLI's
/// CliHost frames come over its machine's mesh link through this machine's own gateway
/// (<c>/mesh/peers/{machine}/sessions/{id}/stream</c>), opened with the owner's interact token, which this process mints and only
/// ever puts in the request's header. Everything after the stream is <see cref="TermAttach.RunAsync"/>, as for a local CLI.
/// </summary>
public static class PeerAttach
{
    /// <summary>What was found for a <see cref="PeerSession"/>: its state, the listing's entry when it runs, and why not otherwise.</summary>
    public sealed record Found(PeerSessionState State, RemoteSessionInfo? Session, string Problem);

    /// <summary>Asks <paramref name="peer"/>'s machine for its CLI by id, or by the start of one. Never throws but on
    /// cancellation. <paramref name="list"/> stands in for the gateway in tests.</summary>
    public static async Task<Found> FindAsync(PeerSession peer, CancellationToken ct, Func<string, CancellationToken, Task<GatewayListing>>? list = null)
    {
        var listing = await (list ?? ListAsync)(peer.Machine, ct).ConfigureAwait(false);
        if (!listing.Online) return new Found(listing.Refused ? PeerSessionState.Refused : PeerSessionState.Unreachable, null, $"{peer.Machine} can't be asked over its mesh link: {listing.Problem}.");
        var running = listing.Sessions.Where(s => s.State != TermSessionStates.Exited).ToList();
        if (running.FirstOrDefault(s => string.Equals(s.Id, peer.Id, StringComparison.OrdinalIgnoreCase)) is { } exact) return new Found(PeerSessionState.Running, exact, "");
        var matches = running.Where(s => s.Id.StartsWith(peer.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => new Found(PeerSessionState.Running, matches[0], ""),
            0 => new Found(PeerSessionState.Gone, null, $"{peer.Machine} has no running CLI {peer.Id} it shares with this machine."),
            _ => new Found(PeerSessionState.Gone, null, $"{peer.Id} matches {matches.Count} CLIs on {peer.Machine}: name more of it."),
        };
    }

    private static async Task<GatewayListing> ListAsync(string machine, CancellationToken ct)
    {
        if (GatewayClient.LocalRemote() is not { } local) return GatewayListing.Offline("this machine's gateway isn't running");
        using var client = new GatewayClient(local);
        return await client.ListPeerAsync(machine, ct).ConfigureAwait(false);
    }

    /// <summary>Attaches to <paramref name="peer"/>'s CLI as <see cref="TermAttach.AttachAsync"/> does to one here. A link that
    /// can't be opened or that drops is an <see cref="TermAttach.Ended"/> without an exit code. <paramref name="connect"/> stands
    /// in for the gateway in tests.</summary>
    public static async Task<TermAttach.Ended> AttachAsync(PeerSession peer, Stream console, Stream keys, Func<(ushort Cols, ushort Rows)> size,
        Action<string>? title, CancellationToken ct, Func<PeerSession, CancellationToken, Task<Stream>>? connect = null)
    {
        Stream stream;
        try { stream = await (connect ?? ((p, c) => PeerStreams.OverLinkAsync(p.Machine, p.Id, watch: false, c)))(peer, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            return new TermAttach.Ended(null, $"Couldn't open {peer.Address} over its mesh link: {ex.Message}");
        }
        await using (stream.ConfigureAwait(false))
        {
            try { return await TermAttach.RunAsync(stream, console, keys, size, title, ct).ConfigureAwait(false); }
            catch (WebSocketException ex) { return new TermAttach.Ended(null, $"The mesh link to {peer.Machine} dropped: {ex.Message}"); }
        }
    }
}
