using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// "A branch of a repo moved on its origin" (M.ORCH-T3315, docs/contracts/REPO_PUSHED.md, schema
/// docs/contracts/repo-pushed.schema.json). Delivered at least once over any transport; <see cref="EventId"/> is the dedupe key and
/// a receiver only ever fast-forwards, so a repeat, late or out-of-order copy is harmless.
/// </summary>
/// <param name="EventId">Unique per push; the idempotency key.</param>
/// <param name="Repo">The repo's full name, <c>owner/name</c>.</param>
/// <param name="Branch">The branch that moved, without <c>refs/heads/</c>.</param>
/// <param name="Before">The branch's sha before the push; all zeros when the push created it.</param>
/// <param name="After">The branch's sha after the push.</param>
/// <param name="Source">Who saw the push.</param>
/// <param name="PushedUtc">When the push was seen, UTC.</param>
public sealed record RepoPushedEvent(Guid EventId, string Repo, string Branch, string Before, string After, RepoPushSource Source, DateTime PushedUtc)
{
    /// <summary>The contract's version, written as <c>version</c>; a receiver drops an event of a version it doesn't know.</summary>
    public const int Version = 1;

    /// <summary>The <see cref="Before"/> of a push that created its branch.</summary>
    public const string ZeroSha = "0000000000000000000000000000000000000000";

    private static readonly Regex RepoName = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha = new(@"^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.CultureInvariant);

    /// <summary>A new event for a push just seen, stamped now with a fresh id.</summary>
    public static RepoPushedEvent Create(string repo, string branch, string before, string after, RepoPushSource source) =>
        new(Guid.NewGuid(), repo, branch, before, after, source, DateTime.UtcNow);

    /// <summary>True when every field holds what the schema allows.</summary>
    public bool IsValid =>
        EventId != Guid.Empty && RepoName.IsMatch(Repo ?? "") && IsBranchName(Branch) && Sha.IsMatch(Before ?? "") && Sha.IsMatch(After ?? "")
        && Source is not null && Source.IsValid && PushedUtc.Kind == DateTimeKind.Utc;

    /// <summary>The event as the schema's JSON object.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("version", Version);
            w.WriteString("eventId", EventId.ToString("D"));
            w.WriteString("repo", Repo);
            w.WriteString("branch", Branch);
            w.WriteString("before", Before);
            w.WriteString("after", After);
            w.WriteStartObject("source");
            w.WriteString("kind", Source.Kind);
            if (Source.Node is not null) w.WriteString("node", Source.Node);
            if (Source.Login is not null) w.WriteString("login", Source.Login);
            w.WriteEndObject();
            w.WriteString("pushedAt", PushedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The event in <paramref name="json"/>; null when it isn't JSON, is another <c>version</c>, or breaks the schema.
    /// Unknown properties are ignored, so a later minor addition doesn't break an older receiver.</summary>
    public static RepoPushedEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version) || version != Version
                || !Guid.TryParseExact(Str(root, "eventId") ?? "", "D", out var id)
                || !root.TryGetProperty("source", out var src) || src.ValueKind != JsonValueKind.Object
                || !DateTime.TryParse(Str(root, "pushedAt"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
                return null;
            var e = new RepoPushedEvent(id, Str(root, "repo")!, Str(root, "branch")!, Str(root, "before")!, Str(root, "after")!,
                new RepoPushSource(Str(src, "kind")!, Str(src, "node"), Str(src, "login")), DateTime.SpecifyKind(at, DateTimeKind.Utc));
            return e.IsValid ? e : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException) { return null; }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool IsBranchName(string? branch) =>
        !string.IsNullOrWhiteSpace(branch) && !branch.StartsWith("refs/", StringComparison.Ordinal) && !branch.Any(char.IsWhiteSpace);

    internal static bool IsSha(string? sha) => Sha.IsMatch(sha ?? "");
}

/// <summary>Who saw a push (<see cref="RepoPushedEvent.Source"/>): a mesh node, with the login that pushed, or GitHub's webhook,
/// with neither.</summary>
public sealed record RepoPushSource(string Kind, string? Node = null, string? Login = null)
{
    /// <summary>A push made on mesh node <c>Node</c> by <c>Login</c>.</summary>
    public const string Mesh = "mesh";

    /// <summary>A push GitHub reported to the webhook receiver.</summary>
    public const string GitHubWebhook = "github-webhook";

    public static RepoPushSource FromMesh(string node, string login) => new(Mesh, node, login);

    public static RepoPushSource FromGitHubWebhook() => new(GitHubWebhook);

    public bool IsValid => Kind switch
    {
        Mesh => !string.IsNullOrWhiteSpace(Node) && !string.IsNullOrWhiteSpace(Login),
        GitHubWebhook => Node is null && Login is null,
        _ => false,
    };
}

/// <summary>
/// The per-checkout stale marker (docs/contracts/REPO_PUSHED.md "Stale marker"): <c>.git/mindattic/origin-head</c>, one line
/// <c>&lt;branch&gt; &lt;sha&gt; &lt;eventId&gt;</c>. The receiving daemon writes it for each event it accepts for that checkout; the
/// pre-turn pull hook reads it and fast-forwards when the checkout doesn't yet hold the sha.
/// </summary>
public sealed record RepoStaleMarker(string Branch, string Sha, Guid EventId)
{
    /// <summary>The marker's path inside the git dir.</summary>
    public const string RelativePath = "mindattic/origin-head";

    /// <summary>The marker for <paramref name="e"/>.</summary>
    public static RepoStaleMarker For(RepoPushedEvent e) => new(e.Branch, e.After, e.EventId);

    /// <summary>The marker file of the checkout at <paramref name="checkout"/>: under its <c>.git</c> folder, or the folder a
    /// <c>.git</c> file's <c>gitdir:</c> names; null when it isn't a checkout.</summary>
    public static string? PathFor(string checkout)
    {
        var dotGit = Path.Combine(checkout, ".git");
        if (Directory.Exists(dotGit)) return Path.Combine(dotGit, "mindattic", "origin-head");
        if (!File.Exists(dotGit)) return null;
        try
        {
            var line = File.ReadLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null) return null;
            var dir = line["gitdir:".Length..].Trim();
            return Path.Combine(Path.GetFullPath(dir, checkout), "mindattic", "origin-head");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The marker's one line, no newline.</summary>
    public string ToLine() => $"{Branch} {Sha} {EventId:D}";

    /// <summary>The marker in <paramref name="line"/>; null when it isn't three well-formed fields.</summary>
    public static RepoStaleMarker? Parse(string? line)
    {
        var parts = (line ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3 && !parts[0].StartsWith("refs/", StringComparison.Ordinal) && RepoPushedEvent.IsSha(parts[1])
            && Guid.TryParseExact(parts[2], "D", out var id) && id != Guid.Empty
            ? new(parts[0], parts[1], id) : null;
    }

    /// <summary>The checkout's marker; null when it has none or it's unreadable or malformed.</summary>
    public static RepoStaleMarker? Read(string checkout)
    {
        var path = PathFor(checkout);
        if (path is null) return null;
        try { return File.Exists(path) ? Parse(File.ReadLines(path).FirstOrDefault()) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Writes this marker into the checkout at <paramref name="checkout"/> through a temp file, so a reader sees the old
    /// line or the new one, never half of one; false when it isn't a checkout or the write failed.</summary>
    public bool Write(string checkout)
    {
        var path = PathFor(checkout);
        if (path is null) return false;
        var temp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, ToLine() + "\n");
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
