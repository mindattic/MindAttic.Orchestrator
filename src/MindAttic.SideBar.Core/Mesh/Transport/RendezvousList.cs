using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>One rendezvous of <c>MeshRendezvous</c>: its https address and the client that reaches it.</summary>
public sealed record RendezvousHost(Uri Address, IRendezvousClient Client);

/// <summary>
/// The rendezvous hosts of <c>MeshRendezvous</c> as one (M.ORCH-T5477, docs/electron/mesh-transport.md section 6). The node is with
/// one host at a time, the first at the start, and registration alone moves it: when the current host doesn't take a registration
/// within <paramref name="answer"/>, the others are tried in list order; while it is with a later host, those before it are tried
/// again every <paramref name="returnEvery"/> and the first to take the registration has the node back, so nodes that parted meet
/// again. Punches and signals go to the current host only, since a node is known only where it registered. Every host proves its
/// mesh certificate to its own client; one that doesn't has failed like one that is down. With one host everything passes straight
/// to it.
/// </summary>
public sealed class RendezvousList(IReadOnlyList<RendezvousHost> hosts, TimeSpan answer, TimeSpan returnEvery, Action<string> log) : IRendezvousClient
{
    private sealed record Place(int Index, CancellationTokenSource Left);

    private volatile Place place = new(0, new CancellationTokenSource());
    private long earlierTriedAt = Environment.TickCount64;

    private IRendezvousClient Client => hosts[place.Index].Client;

    /// <summary>The address of the host this node is with.</summary>
    public Uri Address => hosts[place.Index].Address;

    public X509Certificate2? ServerCertificate => Client.ServerCertificate;

    public RevocationList? Roster => Client.Roster;

    /// <summary>Registers with the current host, moving as the type says; throws when no host took it. One caller at a time.</summary>
    public async Task<IPEndPoint?> RegisterAsync(IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel = default)
    {
        if (hosts.Count == 1) return await Client.RegisterAsync(candidates, natHint, cancel).ConfigureAwait(false);
        var from = place.Index;
        var (taken, observed, problem) = await TryAsync(from, candidates, natHint, cancel).ConfigureAwait(false);
        if (taken)
        {
            if (from == 0 || Environment.TickCount64 - earlierTriedAt < returnEvery.TotalMilliseconds) return observed;
            for (var i = 0; i < from; i++)
            {
                var (back, seen, _) = await TryAsync(i, candidates, natHint, cancel).ConfigureAwait(false);
                if (!back) continue;
                Move(i);
                log($"mesh rendezvous: back with {Address.Authority}");
                return seen;
            }
            earlierTriedAt = Environment.TickCount64;
            return observed;
        }
        var problems = new List<string> { $"{hosts[from].Address.Authority}: {problem}" };
        for (var i = 0; i < hosts.Count; i++)
        {
            if (i == from) continue;
            (taken, observed, problem) = await TryAsync(i, candidates, natHint, cancel).ConfigureAwait(false);
            if (taken)
            {
                Move(i);
                log($"mesh rendezvous: now with {Address.Authority} ({string.Join("; ", problems)})");
                return observed;
            }
            problems.Add($"{hosts[i].Address.Authority}: {problem}");
        }
        throw new IOException($"no rendezvous took it ({string.Join("; ", problems)})");
    }

    public Task<string?> OfferRosterAsync(RevocationList roster, CancellationToken cancel = default) => Client.OfferRosterAsync(roster, cancel);

    public Task<PunchSignal?> PunchAsync(string peerNodeId, CancellationToken cancel = default) =>
        AtCurrentAsync((client, c) => client.PunchAsync(peerNodeId, c), cancel);

    public Task<IReadOnlyList<PunchSignal>> SignalsAsync(TimeSpan wait, CancellationToken cancel = default) =>
        AtCurrentAsync((client, c) => client.SignalsAsync(wait, c), cancel);

    private async Task<(bool Taken, IPEndPoint? Observed, string Problem)> TryAsync(int index, IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(answer);
        try { return (true, await hosts[index].Client.RegisterAsync(candidates, natHint, patience.Token).ConfigureAwait(false), ""); }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            return (false, null, e is OperationCanceledException ? $"no answer in {answer.TotalSeconds:0} s" : e.Message);
        }
    }

    /// <summary>Runs <paramref name="call"/> at the current host; when the node moves meanwhile, gives it up and runs it at the new one.</summary>
    private async Task<T> AtCurrentAsync<T>(Func<IRendezvousClient, CancellationToken, Task<T>> call, CancellationToken cancel)
    {
        while (true)
        {
            var at = place;
            using var here = CancellationTokenSource.CreateLinkedTokenSource(cancel, at.Left.Token);
            try { return await call(hosts[at.Index].Client, here.Token).ConfigureAwait(false); }
            catch (Exception) when (!cancel.IsCancellationRequested && at.Left.IsCancellationRequested) { }
        }
    }

    private void Move(int index)
    {
        var left = place.Left;
        place = new Place(index, new CancellationTokenSource());
        earlierTriedAt = Environment.TickCount64;
        left.Cancel();
    }

    public void Dispose()
    {
        foreach (var host in hosts) host.Client.Dispose();
    }
}
