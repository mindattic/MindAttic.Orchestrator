using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>One mesh peer's key to this machine's gateway (M.ORCH-T2556): the peer's name, the SHA-256 of the key (never the key
/// itself), when it was minted and when it was revoked (null while it works).</summary>
public sealed record TermPeerKey
{
    /// <summary>The peer's name (its machine name), lower case.</summary>
    [JsonPropertyName("peer")] public string Peer { get; init; } = "";

    /// <summary>The key's SHA-256, base64url: what a presented key is checked against.</summary>
    [JsonPropertyName("hash")] public string Hash { get; init; } = "";

    /// <summary>When the key was minted (UTC).</summary>
    [JsonPropertyName("createdUtc")] public DateTime CreatedUtc { get; init; }

    /// <summary>When it was revoked (UTC); null while it works.</summary>
    [JsonPropertyName("revokedUtc")] public DateTime? RevokedUtc { get; init; }

    /// <summary>When a newer key for the same peer replaced this one (UTC, M.ORCH-T2849); null for the peer's current key.</summary>
    [JsonPropertyName("supersededUtc")] public DateTime? SupersededUtc { get; init; }

    /// <summary>Until when a superseded key still mints tokens (UTC); null with <see cref="SupersededUtc"/>.</summary>
    [JsonPropertyName("graceUntilUtc")] public DateTime? GraceUntilUtc { get; init; }

    /// <summary>Whether it is the peer's current key: not revoked and not superseded.</summary>
    [JsonIgnore] public bool IsLive => RevokedUtc is null && SupersededUtc is null;

    /// <summary>Whether it is a key a newer one replaced.</summary>
    [JsonIgnore] public bool IsSuperseded => SupersededUtc is not null;

    /// <summary>Whether it still mints tokens at <paramref name="nowUtc"/>: the current key, or a superseded one inside its grace.</summary>
    public bool Accepts(DateTime nowUtc) => RevokedUtc is null && (SupersededUtc is null || GraceUntilUtc is { } g && g > nowUtc);
}

/// <summary>The peer keys file's contents.</summary>
public sealed record TermPeerKeyFile
{
    /// <summary>One entry per peer ever admitted: minting again replaces the older key.</summary>
    [JsonPropertyName("keys")] public List<TermPeerKey> Keys { get; init; } = [];
}

/// <summary>
/// Per-peer keys to this machine's gateway (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2556). Admission mints one key per peer; the peer
/// keeps it DPAPI-sealed (<c>GatewayRemote.SealedPeerKey</c>) and trades it at <c>POST /auth/token</c> for 60-minute tokens whose
/// subject is the owner and whose scope is <see cref="TermGatewayTokens.Peer"/>, so its link renews itself. Only the key's SHA-256 is
/// kept, in <see cref="KeysFile"/> beside <c>owner.key</c> in the gateway's data folder. Revoking one peer leaves the owner key and
/// every other peer untouched.
/// </summary>
public static class TermPeerKeys
{
    /// <summary>The peer keys file, in the gateway's data folder.</summary>
    public const string KeysFile = "peers.json";

    /// <summary>What every peer key starts with, so it is never mistaken for an owner or member key.</summary>
    public const string Prefix = "pk1_";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>The keys file's path.</summary>
    public static string KeysPath(string? directory = null) => Path.Combine(directory ?? TermGateway.DefaultDirectory, KeysFile);

    /// <summary>A peer's name as keys are filed under it: trimmed, lower case.</summary>
    public static string Normalize(string? peer) => peer?.Trim().ToLowerInvariant() ?? "";

    /// <summary>Mints a new key for <paramref name="peer"/> and returns it: the only time it is ever seen. The key it had is replaced;
    /// with a <paramref name="grace"/> above zero it is kept, marked superseded, and still works for that long (M.ORCH-T2849).</summary>
    public static string Mint(string peer, DateTime nowUtc, string? directory = null, TimeSpan grace = default)
    {
        var who = Normalize(peer);
        if (who.Length == 0) throw new ArgumentException("A peer needs a name.", nameof(peer));
        var key = Prefix + TermGatewayTokens.Base64Url(RandomNumberGenerator.GetBytes(32));
        Update(directory, file => file with
        {
            Keys = [.. file.Keys.Where(k => k is not null && Normalize(k.Peer) != who)
                .Concat(grace > TimeSpan.Zero ? file.Keys.Where(k => k is not null && Normalize(k.Peer) == who && k.RevokedUtc is null && k.IsLive)
                    .Select(k => k with { SupersededUtc = nowUtc, GraceUntilUtc = nowUtc + grace }) : [])
                .Append(new TermPeerKey { Peer = who, Hash = TermMemberKeys.Hash(key), CreatedUtc = nowUtc })
                .OrderBy(k => k.Peer, StringComparer.Ordinal)],
        });
        return key;
    }

    /// <summary>Revokes <paramref name="peer"/>'s key; false when it had no live one.</summary>
    public static bool Revoke(string peer, DateTime nowUtc, string? directory = null)
    {
        var who = Normalize(peer);
        var revoked = false;
        Update(directory, file => file with
        {
            Keys = [.. file.Keys.Where(k => k is not null).Select(k =>
            {
                if (Normalize(k.Peer) != who || k.RevokedUtc is not null) return k;
                revoked = true;
                return k with { RevokedUtc = nowUtc };
            })],
        });
        return revoked;
    }

    /// <summary>Every peer key on file (live and revoked); empty when there is none or it can't be read.</summary>
    public static IReadOnlyList<TermPeerKey> List(string? directory = null) =>
        TryRead(directory, out var file) && file is not null ? [.. file.Keys.Where(k => k is not null)] : [];

    /// <summary>Reads the keys file: false when it couldn't be read just now, so a caller keeps what it had. True otherwise, with an
    /// empty file when there is none and null when it isn't one.</summary>
    public static bool TryRead(string? directory, out TermPeerKeyFile? file)
    {
        file = null;
        try
        {
            var path = KeysPath(directory);
            if (!File.Exists(path)) { file = new TermPeerKeyFile(); return true; }
            try { file = JsonSerializer.Deserialize<TermPeerKeyFile>(File.ReadAllText(path), Json); }
            catch (JsonException) { file = null; }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The peer whose key <paramref name="presented"/> is (the current one, or a superseded one inside its grace), or null; every
    /// entry is compared in constant time.</summary>
    public static string? Match(TermPeerKeyFile? file, string? presented, DateTime? nowUtc = null) => Find(file, presented, nowUtc)?.Peer;

    /// <summary><see cref="Match"/> with whether the key matched is a superseded one (M.ORCH-T2849): its token carries a hint to re-read the key.</summary>
    public static (string Peer, bool Superseded)? Find(TermPeerKeyFile? file, string? presented, DateTime? nowUtc = null)
    {
        if (file is null || string.IsNullOrWhiteSpace(presented) || presented.Length > 256 || !presented.Trim().StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var now = nowUtc ?? DateTime.UtcNow;
        var given = Encoding.ASCII.GetBytes(TermMemberKeys.Hash(presented));
        (string, bool)? found = null;
        foreach (var k in file.Keys)
        {
            if (k is null || !k.Accepts(now) || string.IsNullOrEmpty(k.Hash)) continue;
            var expected = Encoding.ASCII.GetBytes(k.Hash);
            if (expected.Length == given.Length && CryptographicOperations.FixedTimeEquals(expected, given)) found ??= (Normalize(k.Peer), k.IsSuperseded);
        }
        return found;
    }

    private static void Update(string? directory, Func<TermPeerKeyFile, TermPeerKeyFile> change)
    {
        using var mutex = new Mutex(false, @"Local\mindattic-orchestrator-peer-keys");
        var owned = false;
        try
        {
            try { owned = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) throw new IOException($"{KeysPath(directory)} is locked by another process; try again.");
            if (!TryRead(directory, out var file)) throw new IOException($"{KeysPath(directory)} can't be read just now; try again.");
            if (!TermMemberKeys.WriteAtomic(KeysPath(directory), JsonSerializer.Serialize(change(file ?? new TermPeerKeyFile()), Json)))
                throw new IOException($"{KeysPath(directory)} couldn't be written.");
        }
        finally { if (owned) mutex.ReleaseMutex(); }
    }
}
