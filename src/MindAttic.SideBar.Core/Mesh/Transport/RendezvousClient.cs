using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// A node's side of the rendezvous (M.ORCH-T3701, docs/electron/mesh-transport.md section 6): mutual TLS 1.3 with this node's
/// mesh certificate, the rendezvous accepted only when <see cref="PeerLinkSecurity.CheckRendezvous"/> passes it, its name
/// resolved again on every request (<see cref="RendezvousDial"/>, M.ORCH-T5182). <see cref="RegisterAsync"/> posts
/// <c>/presence</c>, <see cref="PeersAsync"/> reads <c>/peers</c>, <see cref="PunchAsync"/> asks <c>/punch</c> for a peer and
/// <see cref="SignalsAsync"/> long-polls <c>/signals</c> for punches the other side asked for. Nothing it sends or logs is key
/// material: candidates, NodeIds and session ids only.
/// </summary>
public sealed class RendezvousClient : IRendezvousClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;
    private volatile string? refused;

    /// <summary>A client for the rendezvous at <paramref name="baseAddress"/> (its https address) presenting <paramref name="self"/>;
    /// <paramref name="resolve"/> stands in for the OS resolver in tests.</summary>
    public RendezvousClient(Uri baseAddress, PeerLinkSecurity self, TimeSpan timeout, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        var handler = RendezvousDial.Handler(self, (cert, check) =>
        {
            refused = check.Ok ? null : check.Reason;
            if (check.Ok) ServerCertificate = X509CertificateLoader.LoadCertificate(cert.RawData);
        }, resolve);
        http = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = timeout };
    }

    /// <summary>The rendezvous's certificate as its last TLS handshake proved it; its key signs the reflexive echo.</summary>
    public X509Certificate2? ServerCertificate { get; private set; }

    /// <summary>The signed roster the last <c>/presence</c> answer carried (M.ORCH-T3792); null when it carried none.</summary>
    public RevocationList? Roster { get; private set; }

    /// <summary>Registers (or refreshes) this node's <paramref name="candidates"/>; returns the address the rendezvous saw the
    /// request come from, when it says.</summary>
    public async Task<IPEndPoint?> RegisterAsync(IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel = default)
    {
        refused = null;
        using var response = await PostPresenceAsync(candidates, natHint, cancel);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<PresenceAnswer>(Json, cancel);
        Roster = body?.Roster;
        return Candidates.Parse(body?.Observed);
    }

    /// <summary>Posts <c>/presence</c>; a refused certificate is said as such, not as a TLS failure.</summary>
    private async Task<HttpResponseMessage> PostPresenceAsync(IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel)
    {
        try { return await http.PostAsJsonAsync("presence", new { candidates, natHint }, Json, cancel); }
        catch (HttpRequestException e) when (refused is { } why) { throw new HttpRequestException($"its certificate was refused: {why}", e); }
    }

    /// <summary>Offers <paramref name="roster"/> at <c>POST /roster</c> (M.ORCH-T3792); null when the rendezvous kept it, else why not.</summary>
    public async Task<string?> OfferRosterAsync(RevocationList roster, CancellationToken cancel = default)
    {
        using var response = await http.PostAsJsonAsync("roster", roster, RevocationList.Json, cancel);
        if (response.IsSuccessStatusCode) return null;
        var why = await response.Content.ReadAsStringAsync(cancel);
        return $"{(int)response.StatusCode} {(why.Length > 200 ? why[..200] : why)}".Trim();
    }

    /// <summary>Every other registered node of this node's mesh.</summary>
    public async Task<IReadOnlyList<RendezvousPresence>> PeersAsync(CancellationToken cancel = default) =>
        await http.GetFromJsonAsync<List<RendezvousPresence>>("peers", Json, cancel) ?? [];

    /// <summary>Asks the rendezvous to have this node and <paramref name="peerNodeId"/> punch toward each other; the signal for this
    /// side, or null when the peer isn't registered.</summary>
    public async Task<PunchSignal?> PunchAsync(string peerNodeId, CancellationToken cancel = default)
    {
        using var response = await http.PostAsJsonAsync("punch", new { peerNodeId }, Json, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PunchSignal>(Json, cancel);
    }

    /// <summary>The punch signals waiting for this node, waiting up to <paramref name="wait"/> for one.</summary>
    public async Task<IReadOnlyList<PunchSignal>> SignalsAsync(TimeSpan wait, CancellationToken cancel = default) =>
        await http.GetFromJsonAsync<List<PunchSignal>>($"signals?waitSeconds={(int)Math.Max(0, wait.TotalSeconds)}", Json, cancel) ?? [];

    /// <summary>The joiners' letters waiting on <paramref name="handle"/> in the rendezvous's join mailbox (M.ORCH-T4501,
    /// <c>GET /join/pending</c>), which this node's mesh keeps once it asks; empty when another mesh keeps the handle.</summary>
    public async Task<IReadOnlyList<JoinLetter>> JoinPendingAsync(string handle, CancellationToken cancel = default)
    {
        using var response = await http.GetAsync($"join/pending?handle={Uri.EscapeDataString(handle)}", cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<JoinLetter>>(Json, cancel) ?? [];
    }

    /// <summary>Answers letter <paramref name="id"/> on <paramref name="handle"/> with <paramref name="status"/> and <paramref name="body"/>
    /// (<c>POST /join/{handle}/answer</c>); false when the letter is gone.</summary>
    public async Task<bool> JoinAnswerAsync(string handle, string id, int status, byte[] body, CancellationToken cancel = default)
    {
        using var response = await http.PostAsJsonAsync($"join/{Uri.EscapeDataString(handle)}/answer",
            new { id, status, body = Convert.ToBase64String(body) }, Json, cancel);
        return response.IsSuccessStatusCode;
    }

    public void Dispose() => http.Dispose();

    private sealed record PresenceAnswer(string? Observed, RevocationList? Roster);
}
