using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>The file-transfer channel's numbers, each a bounded setting: the chunk size (kept inside the channel's largest
/// message), the largest file a node takes, and how long a transfer may wait on its next message.</summary>
public sealed record FileTransferOptions(int ChunkBytes, long MaxFileBytes, TimeSpan Stall)
{
    public static FileTransferOptions From(OrchestratorSettings s) => new(
        s.MeshFileChunkKb * 1024,
        s.MeshFileMaxMb * 1024L * 1024,
        TimeSpan.FromSeconds(s.MeshFileStallSeconds));

    public static FileTransferOptions Default { get; } = From(new OrchestratorSettings());

    /// <summary>The chunk size a channel carrying messages of at most <paramref name="maxMessage"/> bytes can take.</summary>
    public int ChunkFor(int maxMessage) => Math.Max(1, Math.Min(ChunkBytes, maxMessage - FileTransfer.ChunkHeader));
}

/// <summary>A file-transfer control message: the sender's <c>offer</c> (relative path, size, whole-file SHA-256, chunk size), the
/// receiver's <c>resume</c> (the first chunk it lacks) or <c>refused</c>, and its <c>done</c> once the file is checked.</summary>
public sealed record FileTransferMessage(string Type, string? Path = null, long Size = 0, string? Sha256 = null, int Chunk = 0,
    long From = 0, bool Ok = false, string? Reason = null);

/// <summary>What one transfer came to: where the receiver kept the file (receiving side), the chunk it resumed from, and the
/// receiver's verdict.</summary>
public sealed record FileTransferResult(bool Ok, string? Reason, long ResumedFrom, string? SavedAs = null);

/// <summary>
/// Files between nodes on the <see cref="ChannelKinds.FileTransfer"/> channel (M.ORCH-T3703, docs/electron/mesh-transport.md
/// section 9). The sender offers the file; the receiver answers with the first chunk it doesn't hold yet (a transfer cut off
/// earlier resumes there) or refuses it; the sender sends the rest as chunks, each its index, its SHA-256 and its bytes; the
/// receiver checks every chunk before writing it to a partial file named by the whole file's hash, checks the whole file's
/// SHA-256 at the end and only then renames it into place, answering <c>done</c>. A chunk that fails its hash stops the transfer
/// with the verified chunks kept; a whole file that fails its hash is deleted. Files land only under the receiver's root (its
/// inbox, or a deploy's staging folder): a path that is rooted or climbs out of it is refused.
/// </summary>
public static class FileTransfer
{
    /// <summary>A chunk message's head: a zero marker byte, the chunk's index (8 bytes, big-endian) and its SHA-256.</summary>
    public const int ChunkHeader = 1 + 8 + 32;

    /// <summary>Where a node's partial files wait under its root, named by the whole file's SHA-256.</summary>
    public const string PartialFolder = ".partial";

    /// <summary>The folder of the Gateway's data folder other nodes' files land in, each peer's in its own folder.</summary>
    public const string InboxFolder = "mesh-inbox";

    /// <summary>Serves the file-transfer channel on <paramref name="channels"/>: every member may send, and each peer's files
    /// land in its own folder of <paramref name="inbox"/>. A kept node, or one that can't say whose it is (<paramref name="here"/>,
    /// <see cref="NodeOwnership.Here"/> when null), takes none from anyone, a transfer resumed from before included (M.ORCH-T5007).</summary>
    public static void Register(ChannelRegistry channels, string inbox, FileTransferOptions options, Action<string>? log = null, Func<NodeOwnership>? here = null) =>
        channels.Register(ChannelKinds.FileTransfer, async (channel, cancel) =>
        {
            var result = await ReceiveAsync(channel, Path.Combine(inbox, Short(channel.PeerNodeId)), options,
                _ => (here ?? NodeOwnership.Here)().Refusal("files from another machine"), cancel);
            log?.Invoke(result.Ok
                ? $"file from {Short(channel.PeerNodeId)} kept as {result.SavedAs}{(result.ResumedFrom > 0 ? $" (resumed at chunk {result.ResumedFrom})" : "")}"
                : $"file from {Short(channel.PeerNodeId)} not kept: {result.Reason}");
        });

    /// <summary>Moves every finished file of every peer's folder in <paramref name="inbox"/> to the same path under
    /// <paramref name="folder"/> (M.ORCH-T5189), oldest first, so the newest of one name stays; partial files are left to be resumed.
    /// Returns what was moved, relative to the folder, and why any wasn't. A file another collect took first is neither.</summary>
    public static (IReadOnlyList<string> Moved, IReadOnlyList<string> Failed) Collect(string inbox, string folder)
    {
        var moved = new List<string>();
        var failed = new List<string>();
        if (!Directory.Exists(inbox)) return (moved, failed);
        var files = Directory.EnumerateDirectories(inbox)
            .SelectMany(peer => Directory.EnumerateFiles(peer, "*", SearchOption.AllDirectories).Select(file => (file, path: Path.GetRelativePath(peer, file))))
            .OrderBy(f => File.GetLastWriteTimeUtc(f.file)).ToList();
        foreach (var (file, path) in files)
        {
            if (Inside(folder, path) is not { } target) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, overwrite: true);
                moved.Add(path);
            }
            catch (FileNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{path} not collected: {e.Message}"); }
        }
        return (moved, failed);
    }

    /// <summary>Opens a file-transfer channel on <paramref name="link"/> and sends <paramref name="file"/> as
    /// <paramref name="relativePath"/>.</summary>
    public static async Task<FileTransferResult> SendAsync(ChannelRegistry channels, IPeerLink link, string file, string relativePath,
        FileTransferOptions options, Action<long>? sent = null, CancellationToken cancel = default)
    {
        await using var channel = await channels.OpenAsync(link, ChannelKinds.FileTransfer, cancel: cancel);
        return await SendAsync(channel, file, relativePath, Hash(file), options, sent, cancel);
    }

    /// <summary>Sends <paramref name="file"/> (whose SHA-256 is <paramref name="sha256"/>) on an open channel;
    /// <paramref name="sent"/> hears each chunk's index once it is written.</summary>
    public static async Task<FileTransferResult> SendAsync(PeerChannel channel, string file, string relativePath, string sha256,
        FileTransferOptions options, Action<long>? sent = null, CancellationToken cancel = default)
    {
        await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var chunk = options.ChunkFor(channel.MaxMessage);
        await WriteAsync(channel, new FileTransferMessage("offer", relativePath.Replace('\\', '/'), source.Length, sha256, chunk), cancel);
        var answer = await ReadAsync(channel, options, cancel);
        if (answer is not { Type: "resume" }) return new(false, answer?.Reason ?? "the receiver didn't answer the offer", 0);
        var count = Chunks(source.Length, chunk);
        if (answer.From < 0 || answer.From > count) return new(false, $"the receiver asked to resume at chunk {answer.From} of {count}", 0);
        var buffer = new byte[ChunkHeader + chunk];
        source.Position = answer.From * chunk;
        try
        {
            for (var index = answer.From; index < count; index++)
            {
                var length = await source.ReadAtLeastAsync(buffer.AsMemory(ChunkHeader, chunk), chunk, throwOnEndOfStream: false, cancel);
                await channel.SendAsync(Chunk(buffer, index, length), cancel);
                sent?.Invoke(index);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException && !cancel.IsCancellationRequested)
        {
            // The receiver may have stopped the transfer (a chunk failed its check); its done says why.
        }
        var done = await ReadAsync(channel, options, cancel);
        return done is { Type: "done" } ? new(done.Ok, done.Reason, answer.From) : new(false, done?.Reason ?? "the receiver ended the channel", answer.From);
    }

    /// <summary>Receives one file on <paramref name="channel"/> under <paramref name="root"/>. <paramref name="expect"/>, when given,
    /// is asked about the offer first, and again before the finished file is kept, and returns why it is refused (a deploy checks it
    /// against its manifest).</summary>
    public static async Task<FileTransferResult> ReceiveAsync(PeerChannel channel, string root, FileTransferOptions options,
        Func<FileTransferMessage, string?>? expect = null, CancellationToken cancel = default)
    {
        var offer = await ReadAsync(channel, options, cancel);
        if (offer is not { Type: "offer" }) return new(false, "no offer", 0);
        if ((Refusal(offer, root, options, channel.MaxMessage, out var target) ?? expect?.Invoke(offer)) is { } refused)
        {
            await WriteAsync(channel, new FileTransferMessage("refused", Reason: refused), cancel);
            return new(false, refused, 0);
        }
        var partials = Path.Combine(root, PartialFolder);
        Directory.CreateDirectory(partials);
        var partial = PartialPath(root, offer.Sha256!);
        FileStream part;
        try { part = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true); }
        catch (IOException)
        {
            const string busy = "the same file is already being received";
            await WriteAsync(channel, new FileTransferMessage("refused", Reason: busy), cancel);
            return new(false, busy, 0);
        }
        long from;
        const string mismatch = "the file failed its SHA-256 check";
        var whole = "";
        await using (part)
        {
            var count = Chunks(offer.Size, offer.Chunk);
            from = Math.Min(part.Length / offer.Chunk, count);
            if (from == count && part.Length != offer.Size) from = Math.Max(0, count - 1);
            part.SetLength(from * offer.Chunk);
            part.Position = part.Length;
            await WriteAsync(channel, new FileTransferMessage("resume", From: from), cancel);
            for (var index = from; index < count; index++)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                stall.CancelAfter(options.Stall);
                var message = await channel.ReceiveAsync(stall.Token) ?? throw new EndOfStreamException($"the sender ended the channel before chunk {index}");
                var expected = index == count - 1 ? offer.Size - index * offer.Chunk : offer.Chunk;
                if (ChunkProblem(message, index, expected) is { } problem)
                {
                    await part.FlushAsync(cancel);
                    await WriteAsync(channel, new FileTransferMessage("done", Reason: problem), cancel);
                    return new(false, problem, from);
                }
                await part.WriteAsync(message.AsMemory(ChunkHeader), cancel);
                await part.FlushAsync(cancel);
            }
            part.Position = 0;
            whole = Convert.ToHexStringLower(await SHA256.HashDataAsync(part, cancel));
        }
        if (whole != offer.Sha256)
        {
            File.Delete(partial);
            await WriteAsync(channel, new FileTransferMessage("done", Reason: mismatch), cancel);
            return new(false, mismatch, from);
        }
        if (expect?.Invoke(offer) is { } late)
        {
            File.Delete(partial);
            await WriteAsync(channel, new FileTransferMessage("done", Reason: late), cancel);
            return new(false, late, from);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(partial, target, overwrite: true);
        await WriteAsync(channel, new FileTransferMessage("done", Ok: true), cancel);
        return new(true, null, from, target);
    }

    /// <summary>A chunk message for <paramref name="index"/> whose <paramref name="length"/> bytes sit in
    /// <paramref name="buffer"/> after <see cref="ChunkHeader"/>.</summary>
    public static ReadOnlyMemory<byte> Chunk(byte[] buffer, long index, int length)
    {
        buffer[0] = 0;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(1, 8), index);
        SHA256.HashData(buffer.AsSpan(ChunkHeader, length), buffer.AsSpan(9, 32));
        return buffer.AsMemory(0, ChunkHeader + length);
    }

    /// <summary>The lowercase hex SHA-256 of <paramref name="file"/>.</summary>
    public static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static string PartialPath(string root, string sha256) => Path.Combine(root, PartialFolder, sha256 + ".part");

    public static long Chunks(long size, int chunk) => (size + chunk - 1) / chunk;

    /// <summary>Why <paramref name="offer"/> can't be taken under <paramref name="root"/>, or null with where it lands.</summary>
    private static string? Refusal(FileTransferMessage offer, string root, FileTransferOptions options, int maxMessage, out string target)
    {
        target = "";
        if (offer.Size < 0 || offer.Size > options.MaxFileBytes) return $"a file of {offer.Size} bytes is over this node's {options.MaxFileBytes}-byte limit";
        if (offer.Chunk <= 0 || offer.Chunk > options.ChunkBytes || offer.Chunk + ChunkHeader > maxMessage) return $"a chunk of {offer.Chunk} bytes isn't one this node takes";
        if (offer.Sha256 is not { Length: 64 } sha || !sha.All(char.IsAsciiHexDigitLower)) return "the offer has no SHA-256";
        if (Inside(root, offer.Path) is not { } inside) return $"'{offer.Path}' isn't a path under this node's folder";
        target = inside;
        return null;
    }

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="root"/>, or null when it is rooted, empty, climbs
    /// out of the root or lands in the partial folder.</summary>
    public static string? Inside(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')) return null;
        var parts = relative.Split('/', '\\');
        if (parts.Any(p => p is "" or "." or "..") || parts[0] == PartialFolder) return null;
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string? ChunkProblem(byte[] message, long index, long expected)
    {
        if (message.Length < ChunkHeader || message[0] != 0) return $"chunk {index} isn't a chunk";
        if (BinaryPrimitives.ReadInt64BigEndian(message.AsSpan(1, 8)) != index) return $"chunk {index} came out of order";
        if (message.Length - ChunkHeader != expected) return $"chunk {index} is {message.Length - ChunkHeader} bytes, not {expected}";
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(message.AsSpan(ChunkHeader), hash);
        return hash.SequenceEqual(message.AsSpan(9, 32)) ? null : $"chunk {index} failed its SHA-256 check";
    }

    public static ValueTask WriteAsync(PeerChannel channel, FileTransferMessage message, CancellationToken cancel = default) =>
        channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, ChannelFraming.Json), cancel);

    /// <summary>The next control message, null at the channel's end; waits at most <see cref="FileTransferOptions.Stall"/>.</summary>
    public static async Task<FileTransferMessage?> ReadAsync(PeerChannel channel, FileTransferOptions options, CancellationToken cancel = default)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stall.CancelAfter(options.Stall);
        var message = await channel.ReceiveAsync(stall.Token);
        if (message is not { Length: > 0 } || message[0] != (byte)'{') return null;
        return JsonSerializer.Deserialize<FileTransferMessage>(message, ChannelFraming.Json);
    }

    internal static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
