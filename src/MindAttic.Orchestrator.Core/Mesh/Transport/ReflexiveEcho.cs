using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The rendezvous's observed-address echo (M.ORCH-T3697, docs/electron/mesh-transport.md section 6; the STUN idea without STUN's
/// protocol). A node sends a <see cref="RequestSize"/>-byte datagram carrying a random nonce; the rendezvous answers with the
/// address and port it saw the datagram come from, the nonce and the time, signed (ECDSA P-256 over SHA-256, IEEE P1363) with
/// its mesh certificate's key, which the node already knows from its TLS link. The answer is never larger than the request,
/// so the echo can't amplify a spoofed flood.
/// </summary>
public static class ReflexiveEcho
{
    /// <summary>The exact size of a request; the padding is what keeps an answer from outgrowing it.</summary>
    public const int RequestSize = 128;

    /// <summary>The nonce's length in bytes.</summary>
    public const int NonceSize = 16;

    private static ReadOnlySpan<byte> RequestMagic => "MRQ1"u8;
    private static ReadOnlySpan<byte> AnswerMagic => "MRA1"u8;
    private const int SignatureSize = 64;

    /// <summary>A request carrying a fresh random nonce, returned in <paramref name="nonce"/>.</summary>
    public static byte[] Request(out byte[] nonce)
    {
        nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var request = new byte[RequestSize];
        RequestMagic.CopyTo(request);
        nonce.CopyTo(request, RequestMagic.Length);
        return request;
    }

    /// <summary>The nonce of a well-formed request, or null.</summary>
    public static byte[]? ReadRequest(ReadOnlySpan<byte> datagram) =>
        datagram.Length == RequestSize && datagram.StartsWith(RequestMagic)
            ? datagram.Slice(RequestMagic.Length, NonceSize).ToArray()
            : null;

    /// <summary>The signed answer telling the sender of <paramref name="nonce"/> it was seen at <paramref name="observed"/>.</summary>
    public static byte[] Answer(ReadOnlySpan<byte> nonce, IPEndPoint observed, DateTimeOffset now, ECDsa key)
    {
        var address = observed.Address.IsIPv4MappedToIPv6 ? observed.Address.MapToIPv4() : observed.Address;
        var addressBytes = address.GetAddressBytes();
        var body = new byte[AnswerMagic.Length + NonceSize + 8 + 2 + 1 + addressBytes.Length];
        var at = 0;
        AnswerMagic.CopyTo(body); at += AnswerMagic.Length;
        nonce[..NonceSize].CopyTo(body.AsSpan(at)); at += NonceSize;
        BinaryPrimitives.WriteInt64BigEndian(body.AsSpan(at), now.ToUnixTimeMilliseconds()); at += 8;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(at), (ushort)observed.Port); at += 2;
        body[at++] = (byte)addressBytes.Length;
        addressBytes.CopyTo(body, at);
        var signature = key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return [.. body, .. signature];
    }

    /// <summary>The address an answer reports, or null unless it is signed by <paramref name="rendezvousKey"/>, carries
    /// <paramref name="nonce"/> and was made within <paramref name="maxAge"/> of <paramref name="now"/>.</summary>
    public static IPEndPoint? ReadAnswer(ReadOnlySpan<byte> answer, ReadOnlySpan<byte> nonce, ECDsa rendezvousKey, DateTimeOffset now, TimeSpan maxAge)
    {
        const int fixedPart = 4 + NonceSize + 8 + 2 + 1;
        if (answer.Length < fixedPart + SignatureSize || !answer.StartsWith(AnswerMagic)) return null;
        int addressLength = answer[fixedPart - 1];
        if (addressLength is not (4 or 16) || answer.Length != fixedPart + addressLength + SignatureSize) return null;
        var body = answer[..(fixedPart + addressLength)];
        if (!rendezvousKey.VerifyData(body, answer[body.Length..], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
        if (!body.Slice(4, NonceSize).SequenceEqual(nonce)) return null;
        var madeAt = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(body.Slice(4 + NonceSize, 8)));
        if ((now - madeAt).Duration() > maxAge) return null;
        var port = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(4 + NonceSize + 8, 2));
        return new IPEndPoint(new IPAddress(body.Slice(fixedPart, addressLength)), port);
    }
}
