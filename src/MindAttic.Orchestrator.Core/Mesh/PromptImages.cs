using System.Security.Cryptography;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The images queued prompts carry (M.ORCH-T3333). Each image is one shared row <c>queueimg/{sessionId}/{sha256}</c> holding its
/// bytes as base64, so it syncs to every node with the queue; a <see cref="QueuedPrompt"/> names it by <see cref="QueuedImage"/>.
/// <see cref="Put"/> stores an image (row and local cache file), <see cref="Materialize"/> answers the cache file a CLI can be
/// handed, writing it from the row on a node that never had it, and <see cref="DropUnreferenced"/> tombstones the rows no queued
/// prompt names any more. The cache is <c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\prompt-images\&lt;sha&gt;.&lt;ext&gt;</c>.
/// </summary>
public static class PromptImages
{
    /// <summary>This machine's image cache folder.</summary>
    public static string CacheDirectory { get; } = Path.Combine(MachineRole.Directory, "prompt-images");

    /// <summary>The largest image <see cref="Put"/> takes, in bytes: <see cref="OrchestratorSettings.PromptImageMaxKB"/> held to 1..51200 KB.</summary>
    public static int MaxBytes(OrchestratorSettings settings) => Math.Clamp(settings.PromptImageMaxKB, 1, 51200) * 1024;

    /// <summary>The lower-case hex SHA-256 of <paramref name="bytes"/>.</summary>
    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary><paramref name="ext"/> as a file extension: lower case, no dot, letters and digits only; <c>png</c> when that leaves nothing.</summary>
    public static string Extension(string? ext)
    {
        var e = new string((ext ?? "").Trim().TrimStart('.').ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return e.Length is > 0 and <= 8 ? e : "png";
    }

    /// <summary>The cache file of <paramref name="image"/> in <paramref name="cacheDir"/> (default <see cref="CacheDirectory"/>).</summary>
    public static string CachePath(QueuedImage image, string? cacheDir = null) =>
        Path.Combine(cacheDir ?? CacheDirectory, $"{image.Sha256}.{Extension(image.Ext)}");

    /// <summary>Stores <paramref name="bytes"/> as an image of <paramref name="sessionId"/>'s queue: its row (written only when not
    /// already there) and its cache file. Throws <see cref="ArgumentException"/> for an empty image or one over <paramref name="maxBytes"/>
    /// (<see cref="MaxBytes"/>).</summary>
    public static QueuedImage Put(MeshUiReplica replica, string sessionId, byte[] bytes, string? ext, int maxBytes, string? cacheDir = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0) throw new ArgumentException("The image is empty.", nameof(bytes));
        if (bytes.Length > maxBytes)
            throw new ArgumentException($"The image is {bytes.Length / 1024} KB; queued images are held to {maxBytes / 1024} KB (PromptImageMaxKB).", nameof(bytes));
        var image = new QueuedImage(Sha256(bytes), Extension(ext), bytes.Length);
        var key = MeshUiKeys.QueueImageKey(sessionId, image.Sha256);
        if (replica.Value(key) is null) replica.Edit(key, Convert.ToBase64String(bytes));
        WriteCache(CachePath(image, cacheDir), bytes);
        return image;
    }

    /// <summary>The cache file holding <paramref name="image"/>, written from its row in <paramref name="replica"/> when this node
    /// doesn't have it yet; null when neither the file nor a readable row whose bytes match its hash is there.</summary>
    public static string? Materialize(MeshUiReplica replica, string sessionId, QueuedImage image, string? cacheDir = null)
    {
        var path = CachePath(image, cacheDir);
        if (File.Exists(path)) return path;
        if (Bytes(replica, sessionId, image.Sha256) is not { } bytes) return null;
        WriteCache(path, bytes);
        return path;
    }

    /// <summary>The bytes of image <paramref name="sha256"/> of <paramref name="sessionId"/>'s queue; null when its row is missing,
    /// not base64, or doesn't hash to <paramref name="sha256"/>.</summary>
    public static byte[]? Bytes(MeshUiReplica replica, string sessionId, string sha256)
    {
        if (replica.Value(MeshUiKeys.QueueImageKey(sessionId, sha256)) is not { Length: > 0 } value) return null;
        try
        {
            var bytes = Convert.FromBase64String(value);
            return string.Equals(Sha256(bytes), sha256, StringComparison.OrdinalIgnoreCase) ? bytes : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>Tombstones every image row of <paramref name="sessionId"/>'s queue that no item still in the queue names. Answers
    /// how many it dropped.</summary>
    public static int DropUnreferenced(MeshUiReplica replica, string sessionId)
    {
        var used = PromptQueue.Items(replica, sessionId).SelectMany(p => p.Images).Select(i => i.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefix = MeshUiKeys.QueueImagePrefix(sessionId);
        var dropped = 0;
        foreach (var (key, row) in replica.Rows)
            if (!row.Deleted && key.StartsWith(prefix, StringComparison.Ordinal) && !used.Contains(key[prefix.Length..]))
            {
                replica.Edit(key, null);
                dropped++;
            }
        return dropped;
    }

    private static void WriteCache(string path, byte[] bytes)
    {
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temp, bytes);
        try { File.Move(temp, path, overwrite: false); }
        catch (IOException) when (File.Exists(path)) { File.Delete(temp); }
    }
}
