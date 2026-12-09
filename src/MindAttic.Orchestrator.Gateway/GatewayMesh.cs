using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary><c>POST /mesh/join</c>'s body (M.ORCH-T2589): the joiner's machine name, the nonce it wrote on its own
/// <c>mesh_members</c> row, and the peer key it minted for this machine.</summary>
internal sealed record MeshJoinRequest(
    [property: JsonPropertyName("machine")] string? Machine,
    [property: JsonPropertyName("nonce")] string? Nonce,
    [property: JsonPropertyName("peerKeyForYou")] string? PeerKeyForYou);

/// <summary><c>POST /mesh/remove</c>'s body (M.ORCH-T2591): the machine to cut off.</summary>
internal sealed record MeshRemoveRequest([property: JsonPropertyName("machine")] string? Machine);

/// <summary><c>POST /mesh/db-credential</c>'s body (M.ORCH-T2718): a database login the sending host granted this machine.</summary>
internal sealed record MeshDbCredentialRequest(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("host")] string? Host,
    [property: JsonPropertyName("database")] string? Database,
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("password")] string? Password)
{
    public override string ToString() => $"MeshDbCredentialRequest {{ Name = {Name}, Host = {Host}, Database = {Database}, Login = {Login}, Password = *** }}";
}

/// <summary><c>POST /mesh/poke</c>'s body (M.ORCH-T2693): what changed on the peer, <c>members</c>, <c>sessions</c>, <c>stats</c> or
/// <c>ui</c>, the last with the shared UI state's revision and restore epoch (M.ORCH-T3021).</summary>
internal sealed record MeshPokeRequest(
    [property: JsonPropertyName("what")] string? What,
    [property: JsonPropertyName("rev")] long? Rev = null,
    [property: JsonPropertyName("epoch")] long? Epoch = null);

/// <summary><c>POST /mesh/allocate</c>'s body (M.ORCH-T4293): /allocate on or off in this machine's CLIs, those of the sessions
/// named, with target <c>others</c> every one but those, with <c>all</c> every one.</summary>
internal sealed record MeshAllocateRequest(
    [property: JsonPropertyName("sessionIds")] IReadOnlyList<string>? SessionIds,
    [property: JsonPropertyName("target")] string? Target = null,
    [property: JsonPropertyName("on")] bool? On = null);

/// <summary><c>POST /mesh/join</c>'s answer: the peer key this machine minted for the joiner.</summary>
internal sealed record MeshJoinResponse([property: JsonPropertyName("peerKey")] string PeerKey);

/// <summary>What <c>/mesh/join</c> asks of this machine (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2589): Tailscale whois for the caller
/// and for itself, and the admission itself (nonce check, key minting, the joiner kept as a peer remote).</summary>
internal interface IMeshJoin
{
    /// <summary>The Tailscale user this machine's node belongs to; null when Tailscale isn't up.</summary>
    string? SelfUser();

    /// <summary>The Tailscale user the node at <paramref name="address"/> belongs to; null when it isn't a node of this tailnet.</summary>
    string? UserOf(string address);

    /// <summary>Admits <paramref name="machine"/>: exit 0 with the key minted for it as the output's last line, else why not.</summary>
    Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct);

    /// <summary>Cuts <paramref name="machine"/> off here (M.ORCH-T2591): revokes its peer key and drops its peer remote. False when it
    /// held no live key.</summary>
    Task<bool> RemoveAsync(string machine, CancellationToken ct);
}

/// <summary>No mesh: every join is refused.</summary>
internal sealed class NoMeshJoin : IMeshJoin
{
    public static readonly NoMeshJoin Instance = new();
    public string? SelfUser() => null;
    public string? UserOf(string address) => null;
    public Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct) =>
        Task.FromResult((2, "this gateway isn't a mesh node"));
    public Task<bool> RemoveAsync(string machine, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>The real one: the local tailscaled through its CLI, and <c>orchestrator mesh admit</c>, which holds the shared database
/// connection and the settings the joiner is kept in.</summary>
internal sealed class TailscaleMeshJoin(string dataDir) : IMeshJoin
{
    public string? SelfUser() => TermTailscale.SelfUserId();
    public string? UserOf(string address) => TermTailscale.WhoisUserId(address);
    public Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct) =>
        TicketsRunner.RunMeshAdmitAsync(machine, nonce, peerKeyForYou, ct);

    public async Task<bool> RemoveAsync(string machine, CancellationToken ct)
    {
        var revoked = TermPeerKeys.Revoke(machine, DateTime.UtcNow, dataDir);
        await TicketsRunner.RunRemoteRemoveAsync(machine, ct).ConfigureAwait(false);
        return revoked;
    }
}

/// <summary>The checks <c>/mesh/join</c> makes before it admits anyone.</summary>
internal static class GatewayMesh
{
    /// <summary><c>orchestrator mesh enrol</c>'s steps and exit codes (M.ORCH-T3780, Core's <c>EnrolWire</c>).</summary>
    public const string EnrolSubmit = "submit", EnrolCollect = "collect", EnrolRotate = "rotate";
    public const int EnrolOk = 0, EnrolRefused = 2, EnrolWaiting = 4;

    /// <summary>The most an enrol body may hold.</summary>
    public const int MaxEnrolBody = 16 * 1024;

    /// <summary>An enrol body as one line of JSON (it goes to <c>orchestrator mesh enrol</c> on its standard input), or null when it
    /// is too long or isn't a JSON object.</summary>
    public static async Task<string?> ReadEnrolBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxEnrolBody) return null;
        var buffer = new byte[MaxEnrolBody + 1];
        var read = 0;
        while (read < buffer.Length && await request.Body.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false) is var n and > 0) read += n;
        if (read > MaxEnrolBody) return null;
        try
        {
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, read));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? JsonSerializer.Serialize(doc.RootElement) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The last line of <paramref name="output"/> that is a JSON object, or null.</summary>
    public static string? LastJson(string output) =>
        output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.StartsWith('{') && l.EndsWith('}'));

    /// <summary>Why <paramref name="request"/> isn't even a join request, or null.</summary>
    public static string? Malformed(MeshJoinRequest? request)
    {
        if (request is null) return "no body";
        if (request.Machine is not { Length: > 0 and <= 40 } m || !m.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return "bad machine name";
        if (request.Nonce is not { Length: > 0 and <= 128 } n || !n.All(char.IsAsciiHexDigit)) return "bad nonce";
        if (request.PeerKeyForYou is not { Length: <= 256 } k || !k.StartsWith(TermPeerKeys.Prefix, StringComparison.Ordinal)) return "bad peer key";
        return null;
    }

    /// <summary>Why the caller at <paramref name="from"/> may not join, by Tailscale whois: it must be a node of the same Tailscale
    /// user as this machine. Null when it may. While this node forbids Tailscale (M.ORCH-T4441) every caller is refused and whois is
    /// never asked: joining goes over the mesh link.</summary>
    public static string? WhoisRefusal(IMeshJoin mesh, IPAddress from)
    {
        if (MeshOverlayChoice.ForbidTailscale) return "Tailscale is forbidden on this node (MeshForbidTailscale); join over the mesh link";
        var address = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
        if (mesh.SelfUser() is not { } self) return "Tailscale isn't up on this machine";
        if (mesh.UserOf(address.ToString()) is not { } caller) return $"{address} isn't a node of this tailnet";
        return caller == self ? null : $"{address} belongs to another Tailscale user";
    }

    /// <summary>The peer key in <c>orchestrator mesh admit</c>'s output (its last line), or null.</summary>
    public static string? MintedKey(string output) =>
        output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(l => l.StartsWith(TermPeerKeys.Prefix, StringComparison.Ordinal));
}
