using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>A push GitHub reported to the webhook receiver (M.ORCH-T3360), on its way from the gateway to its daemon's inbox, which
/// makes it a <c>RepoPushedEvent</c> with source <c>github-webhook</c> (docs/contracts/REPO_PUSHED.md) and hands it to the mesh.</summary>
public sealed record GitHubPushMessage
{
    /// <summary>GitHub's <c>X-GitHub-Delivery</c> GUID: the event's id, so GitHub's own redelivery of the same push dedupes.</summary>
    [JsonPropertyName("delivery")] public string Delivery { get; init; } = "";

    /// <summary>The repo's full name, <c>owner/name</c>.</summary>
    [JsonPropertyName("repo")] public string Repo { get; init; } = "";

    /// <summary>The branch that moved, without <c>refs/heads/</c>.</summary>
    [JsonPropertyName("branch")] public string Branch { get; init; } = "";

    /// <summary>The branch's sha before the push; all zeros when the push created it.</summary>
    [JsonPropertyName("before")] public string Before { get; init; } = "";

    /// <summary>The branch's sha after the push.</summary>
    [JsonPropertyName("after")] public string After { get; init; } = "";
}

/// <summary>
/// The GitHub push webhook receiver's wire (M.ORCH-T3360, epic M.ORCH-T3308). GitHub posts each push of the organization's repos to
/// the gateway at <see cref="Route"/>; the gateway answers only while the webhook's secret is in the Vault (bucket
/// <see cref="VaultBucket"/>, entry <see cref="VaultEntry"/>), refuses a delivery whose <c>X-Hub-Signature-256</c> isn't the body's
/// HMAC-SHA256 under that secret (<see cref="SignatureMatches"/>), and puts each branch push on its daemon's inbox as
/// <see cref="Kind"/> (<see cref="Read"/>). The daemon makes it a repo-pushed event, takes it itself and sends it to every paired
/// peer. A ping, a tag push, a branch deletion and any other event are answered and dropped. The secret is never logged.
/// </summary>
public static class GitHubPushWebhook
{
    /// <summary><c>POST</c>: one GitHub webhook delivery, signed, no bearer token.</summary>
    public const string Route = "/github/push";

    /// <summary>The inbox kind the gateway hands a push to its daemon as.</summary>
    public const string Kind = "github-repo-pushed";

    /// <summary>The payload version of <see cref="GitHubPushMessage"/> on the bus.</summary>
    public const int Version = 1;

    /// <summary>The Vault token bucket holding the webhook's secret (the same bucket as the GitHub token).</summary>
    public const string VaultBucket = "GitHub";

    /// <summary>The entry in <see cref="VaultBucket"/> holding the webhook's secret, which the owner stores (M.ORCH-T3361).</summary>
    public const string VaultEntry = "webhook-secret";

    /// <summary>The header carrying <c>sha256=&lt;hex HMAC&gt;</c> of the raw body.</summary>
    public const string SignatureHeader = "X-Hub-Signature-256";

    /// <summary>The header naming the event (<c>push</c>, <c>ping</c>, ...).</summary>
    public const string EventHeader = "X-GitHub-Event";

    /// <summary>The header carrying the delivery's GUID, the same on GitHub's redelivery.</summary>
    public const string DeliveryHeader = "X-GitHub-Delivery";

    /// <summary>The largest body read (GitHub caps a delivery at 25 MB; a push's, at most 20 commits listed, is far under this).</summary>
    public const int MaxBodyBytes = 5 * 1024 * 1024;

    private const string SignaturePrefix = "sha256=";
    private const string BranchPrefix = "refs/heads/";

    /// <summary>What <see cref="Read"/> made of a signed delivery.</summary>
    public enum Outcome
    {
        /// <summary>A branch push: <see cref="Read"/> returned it.</summary>
        Push,
        /// <summary>GitHub's ping when the webhook is made.</summary>
        Ping,
        /// <summary>Another event, a tag push or a branch deletion: nothing to pull.</summary>
        Ignored,
        /// <summary>A push missing what the contract needs (no delivery id, repo, ref or shas).</summary>
        Malformed,
    }

    /// <summary>Whether <paramref name="header"/> is <c>sha256=</c> and the hex HMAC-SHA256 of <paramref name="body"/> under
    /// <paramref name="secret"/>, compared in fixed time. False for no secret, no header or any other shape.</summary>
    public static bool SignatureMatches(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> body, string? header)
    {
        if (secret.IsEmpty || string.IsNullOrEmpty(header) || !header.StartsWith(SignaturePrefix, StringComparison.Ordinal)) return false;
        var hex = header.AsSpan(SignaturePrefix.Length).Trim();
        if (hex.Length != HMACSHA256.HashSizeInBytes * 2) return false;
        Span<byte> given = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            if (Convert.FromHexString(hex, given, out _, out var written) != System.Buffers.OperationStatus.Done || written != given.Length) return false;
        }
        catch (FormatException) { return false; }
        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(secret, body, expected);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>The signature GitHub would send for <paramref name="body"/> under <paramref name="secret"/>.</summary>
    public static string Sign(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> body) =>
        SignaturePrefix + Convert.ToHexStringLower(HMACSHA256.HashData(secret, body));

    /// <summary>What a delivery whose signature already matched holds: a branch push (<paramref name="eventName"/> <c>push</c>,
    /// <c>ref</c> under <c>refs/heads/</c>, not a deletion), as the message for the daemon; otherwise null and why.</summary>
    public static (GitHubPushMessage? Push, Outcome Outcome) Read(string? eventName, string? delivery, ReadOnlySpan<byte> body)
    {
        if (string.Equals(eventName, "ping", StringComparison.Ordinal)) return (null, Outcome.Ping);
        if (!string.Equals(eventName, "push", StringComparison.Ordinal)) return (null, Outcome.Ignored);
        if (!Guid.TryParse(delivery, out var id) || id == Guid.Empty) return (null, Outcome.Malformed);
        try
        {
            var reader = new Utf8JsonReader(body);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, Outcome.Malformed);
            var reference = Str(root, "ref");
            if (reference is null) return (null, Outcome.Malformed);
            if (!reference.StartsWith(BranchPrefix, StringComparison.Ordinal)) return (null, Outcome.Ignored);
            if (root.TryGetProperty("deleted", out var deleted) && deleted.ValueKind == JsonValueKind.True) return (null, Outcome.Ignored);
            var after = Str(root, "after");
            if (after is not null && after.All(c => c == '0')) return (null, Outcome.Ignored);
            var repo = root.TryGetProperty("repository", out var r) && r.ValueKind == JsonValueKind.Object ? Str(r, "full_name") : null;
            var before = Str(root, "before");
            var branch = reference[BranchPrefix.Length..];
            if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(branch) || string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after))
                return (null, Outcome.Malformed);
            return (new GitHubPushMessage { Delivery = id.ToString("D"), Repo = repo, Branch = branch, Before = before, After = after }, Outcome.Push);
        }
        catch (JsonException) { return (null, Outcome.Malformed); }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    /// <summary>Puts <paramref name="message"/> on the daemon's inbox (briefly, a miss tried again off this thread); whether the
    /// first try got there. Retries are keyed by the delivery id.</summary>
    public static bool TrySend(GitHubPushMessage message, string? pipeName = null) =>
        TermBus.TrySendLineRetrying(TermBus.Envelope(Kind, Version, message, DateTime.UtcNow, Environment.ProcessId), Kind + ":" + message.Delivery, pipeName);
}
