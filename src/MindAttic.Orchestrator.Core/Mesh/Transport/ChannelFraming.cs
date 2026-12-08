using System.Buffers.Binary;
using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A channel's first message (<c>channel.open</c>): its kind and metadata.</summary>
public sealed record ChannelOpen(string Kind, IReadOnlyDictionary<string, string>? Meta = null);

/// <summary>The receiver's answer to <see cref="ChannelOpen"/>: accepted, or refused with a reason.</summary>
public sealed record ChannelAnswer(bool Ok, string? Reason = null);

/// <summary>
/// How a channel's messages sit on its stream (M.ORCH-T3702): each is its length (4 bytes, big-endian) then its bytes, at most
/// <see cref="ChannelOptions.MaxMessage"/>. The first message is a <see cref="ChannelOpen"/> as JSON and the second, the other
/// way, a <see cref="ChannelAnswer"/>; after that the messages are the kind's own.
/// </summary>
public static class ChannelFraming
{
    public const int LengthSize = 4;

    /// <summary>The JSON of the open and the answer: camelCase, one line.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async ValueTask WriteAsync(Stream stream, ReadOnlyMemory<byte> message, int maxMessage, CancellationToken cancel = default)
    {
        if (message.Length > maxMessage) throw new ArgumentOutOfRangeException(nameof(message), $"a channel message of {message.Length} bytes is over the {maxMessage}-byte limit");
        var length = new byte[LengthSize];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)message.Length);
        await stream.WriteAsync(length, cancel);
        if (message.Length > 0) await stream.WriteAsync(message, cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>The next message, or null when the stream ended cleanly before one began; throws for a message over
    /// <paramref name="maxMessage"/> or a stream that ends inside one.</summary>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, int maxMessage, CancellationToken cancel = default)
    {
        var length = new byte[LengthSize];
        var got = await stream.ReadAtLeastAsync(length, LengthSize, throwOnEndOfStream: false, cancel);
        if (got == 0) return null;
        if (got < LengthSize) throw new EndOfStreamException("the channel ended inside a message's length");
        var size = BinaryPrimitives.ReadUInt32BigEndian(length);
        if (size > maxMessage) throw new InvalidDataException($"a channel message of {size} bytes is over the {maxMessage}-byte limit");
        var message = new byte[size];
        await stream.ReadExactlyAsync(message, cancel);
        return message;
    }

    public static ValueTask WriteJsonAsync<T>(Stream stream, T value, int maxMessage, CancellationToken cancel = default) =>
        WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(value, Json), maxMessage, cancel);

    /// <summary>The next message as <typeparamref name="T"/>; throws when the stream ends first or the message isn't one.</summary>
    public static async ValueTask<T> ReadJsonAsync<T>(Stream stream, int maxMessage, CancellationToken cancel = default)
    {
        var message = await ReadAsync(stream, maxMessage, cancel) ?? throw new EndOfStreamException("the channel ended before its " + typeof(T).Name);
        return JsonSerializer.Deserialize<T>(message, Json) ?? throw new InvalidDataException("an empty " + typeof(T).Name);
    }
}
