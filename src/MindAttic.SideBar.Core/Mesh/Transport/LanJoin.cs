using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>Where a joiner reaches the issuer of its code on the LAN: the addresses to dial, in order, and the SHA-256 of the
/// certificate the issuer presents there.</summary>
public sealed record LanJoinOffer(IReadOnlyList<IPEndPoint> EndPoints, byte[] CertFingerprint);

/// <summary>
/// The wire of a join on the LAN (M.ORCH-T5183, docs/electron/mesh-transport.md section 4.1). While a join code is live its issuer
/// multicasts, to <see cref="LanDiscovery"/>'s groups and port, the code's handle (<see cref="EnrolWire.Handle"/>), the port its join
/// listener is on, the SHA-256 of the certificate it presents there and its addresses, with an HMAC under a key only the code's
/// holders can work out. So a joiner, which holds no roster to check a node's signature with, takes only its own code's issuer, and
/// nobody else on the LAN can stand in for it. A node's <see cref="LanDiscovery"/> drops these packets, and this drops its.
/// </summary>
public static class LanJoinWire
{
    /// <summary>The ALPN of the join listener, apart from the peer links' on the same port.</summary>
    public const string Alpn = "mindattic-join/1";

    /// <summary>The first byte of a request: which enrol step its body is for.</summary>
    internal const byte Submit = 1, Collect = 2;

    /// <summary>The largest request, as the rendezvous's mailbox takes, and the largest answer, which carries the roster.</summary>
    internal const int MaxRequest = 16 * 1024, MaxAnswer = 4 * 1024 * 1024;

    private const byte Version = 1;
    private const int MacLength = 32, FingerprintLength = 32, MaxPacket = 1200, MaxAddresses = 16;
    private static readonly byte[] magic = "MAMJ"u8.ToArray();

    /// <summary>The announcement of the code whose <see cref="JoinCodes.MailboxSecret"/> is <paramref name="mailbox"/>.</summary>
    public static byte[] Announce(string mailbox, int port, byte[] certFingerprint, IReadOnlyList<IPAddress> addresses)
    {
        if (certFingerprint.Length != FingerprintLength) throw new ArgumentException("A fingerprint is 32 bytes.", nameof(certFingerprint));
        if (port is <= 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(port));
        var handle = Encoding.ASCII.GetBytes(EnrolWire.Handle(mailbox));
        using var body = new MemoryStream();
        body.Write(magic);
        body.WriteByte(Version);
        body.WriteByte((byte)handle.Length);
        body.Write(handle);
        Span<byte> number = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(number, (ushort)port);
        body.Write(number);
        body.Write(certFingerprint);
        var listed = addresses.Take(MaxAddresses).ToList();
        body.WriteByte((byte)listed.Count);
        foreach (var address in listed)
        {
            var bytes = address.GetAddressBytes();
            body.WriteByte((byte)bytes.Length);
            body.Write(bytes);
        }
        var announced = body.ToArray();
        return [.. announced, .. Mac(mailbox, announced)];
    }

    /// <summary>What <paramref name="packet"/> from <paramref name="source"/> offers the holder of <paramref name="mailbox"/>'s code;
    /// null when it isn't that code's announcement, wasn't made with the code, or lists no address <paramref name="onLink"/> takes.
    /// Only addresses the issuer listed are dialled, the packet's source first when it is one of them.</summary>
    public static LanJoinOffer? Read(ReadOnlySpan<byte> packet, IPAddress source, string mailbox, Func<IPAddress, bool> onLink)
    {
        if (packet.Length > MaxPacket || packet.Length <= magic.Length + MacLength || !packet.StartsWith(magic)) return null;
        var body = packet[..^MacLength];
        if (!CryptographicOperations.FixedTimeEquals(Mac(mailbox, body), packet[^MacLength..])) return null;
        // Everything below was written by a holder of the code; the lengths are still checked.
        var at = magic.Length;
        if (at + 2 > body.Length || body[at++] != Version) return null;
        int handleLength = body[at++];
        if (at + handleLength + 2 + FingerprintLength + 1 > body.Length) return null;
        if (Encoding.ASCII.GetString(body.Slice(at, handleLength)) != EnrolWire.Handle(mailbox)) return null;
        at += handleLength;
        int port = BinaryPrimitives.ReadUInt16BigEndian(body[at..]);
        at += 2;
        var fingerprint = body.Slice(at, FingerprintLength).ToArray();
        at += FingerprintLength;
        int count = body[at++];
        var addresses = new List<IPAddress>();
        for (var i = 0; i < count; i++)
        {
            if (at >= body.Length) return null;
            int length = body[at++];
            if (length is not (4 or 16) || at + length > body.Length) return null;
            addresses.Add(new IPAddress(body.Slice(at, length)));
            at += length;
        }
        if (at != body.Length || port == 0) return null;
        var dial = addresses.Where(onLink).OrderBy(a => a.Equals(source) ? 0 : 1).Select(a => new IPEndPoint(a, port)).ToList();
        return dial.Count == 0 ? null : new LanJoinOffer(dial, fingerprint);
    }

    /// <summary>Listens on every LAN interface for the announcement of <paramref name="mailbox"/>'s code, for up to
    /// <paramref name="wait"/>; null when none came.</summary>
    public static async Task<LanJoinOffer?> FindAsync(string mailbox, TimeSpan wait, CancellationToken cancel = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(wait);
        var listening = new List<Task<LanJoinOffer?>>();
        foreach (var group in new[] { LanDiscovery.Group4, LanDiscovery.Group6 })
        {
            UdpClient client;
            try { client = LanDiscovery.Open(group); }
            catch (SocketException) { continue; }
            LanDiscovery.Join(client, group, [.. LanDiscovery.Interfaces(group.AddressFamily).Select(i => i.Index)], []);
            listening.Add(ListenAsync(client, mailbox, timeout.Token));
        }
        LanJoinOffer? found = null;
        while (found is null && listening.Count > 0)
        {
            var done = await Task.WhenAny(listening).ConfigureAwait(false);
            listening.Remove(done);
            found = await done.ConfigureAwait(false);
        }
        await timeout.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(listening).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return found;
    }

    private static async Task<LanJoinOffer?> ListenAsync(UdpClient client, string mailbox, CancellationToken cancel)
    {
        using var _ = client;
        while (true)
        {
            try
            {
                var received = await client.ReceiveAsync(cancel).ConfigureAwait(false);
                if (Read(received.Buffer, received.RemoteEndPoint.Address, mailbox, OnLocalSubnet) is { } offer) return offer;
            }
            catch (OperationCanceledException) { return null; }
            catch (SocketException) { }
        }
    }

    /// <summary>Whether <paramref name="address"/> is on a subnet one of this machine's interfaces is on, so no router stands between
    /// them. A Tailscale address never is one while this node forbids Tailscale.</summary>
    public static bool OnLocalSubnet(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || Candidates.Refused(address)) return false;
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(u => SameSubnet(u.Address, u.PrefixLength, address));
        }
        catch (NetworkInformationException) { return false; }
    }

    /// <summary>Whether <paramref name="other"/> shares the first <paramref name="prefix"/> bits of <paramref name="own"/>.</summary>
    internal static bool SameSubnet(IPAddress own, int prefix, IPAddress other)
    {
        if (own.AddressFamily != other.AddressFamily || prefix <= 0) return false;
        byte[] a = own.GetAddressBytes(), b = other.GetAddressBytes();
        for (var bit = 0; bit < Math.Min(prefix, a.Length * 8); bit++)
            if (((a[bit / 8] ^ b[bit / 8]) & (0x80 >> (bit % 8))) != 0) return false;
        return true;
    }

    /// <summary>Everything the peer sends on <paramref name="stream"/> until it ends its side; null past <paramref name="max"/> bytes.</summary>
    internal static async Task<byte[]?> ReadAllAsync(Stream stream, int max, CancellationToken cancel)
    {
        using var all = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
            if (all.Length + read > max) return null;
            all.Write(buffer, 0, read);
        }
        return all.ToArray();
    }

    private static byte[] Mac(string mailbox, ReadOnlySpan<byte> announced)
    {
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(mailbox), 32,
            Encoding.ASCII.GetBytes(EnrolWire.Handle(mailbox)), Encoding.ASCII.GetBytes("mindattic-mesh join lan v1"));
        try { return HMACSHA256.HashData(key, announced); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

/// <summary>The numbers of <see cref="LanJoinIssuer"/>: the UDP port it shares with the peer links, how often it announces, how often
/// it looks for a live code, and the handshake and idle limits of a joiner's connection.</summary>
public sealed record LanJoinOptions(int Port, TimeSpan Announce, TimeSpan Poll, TimeSpan Handshake, TimeSpan Idle);

/// <summary>
/// An issuer's side of a join on the LAN (M.ORCH-T5183, docs/electron/mesh-transport.md section 4.1). While a code made here is live
/// (or used, until its join can have been collected, <see cref="JoinCodes.LiveMailboxes"/>) it announces the code
/// (<see cref="LanJoinWire.Announce"/>) and listens with ALPN <see cref="LanJoinWire.Alpn"/> on the peer links' UDP port, showing this
/// node's certificate and asking for none; with no such code there is no listener. Only an address on one of this machine's own
/// subnets is answered. A request runs through <paramref name="enrol"/>, the step <c>POST /mesh/enrol</c> runs, bound to the
/// certificate shown, so the MACs, the wrong tries that burn a code and the wait for <c>orchestrator mesh approve</c> are the direct
/// path's. Only the step, the address and the status are logged, never a body.
/// </summary>
/// <param name="certificate">This node's certificate with its key.</param>
/// <param name="codesFile">Where this node keeps its codes.</param>
/// <param name="enrol">Step, source address, chain hash (hex) and body in; the step's exit code and output back.</param>
/// <param name="begin">Counts an attempt from an address: null when it has made too many, else what takes the attempt back once it
/// turned out good.</param>
[SupportedOSPlatform("linux"), SupportedOSPlatform("macos"), SupportedOSPlatform("windows")]
public sealed class LanJoinIssuer(SslStreamCertificateContext certificate, LanJoinOptions options, string codesFile,
    Func<string, string, string, string, CancellationToken, Task<(int ExitCode, string Output)>> enrol, Func<IPAddress, Action?> begin, Action<string> log)
{
    /// <summary>The most joiners connected at once.</summary>
    private const int MaxConnections = 8;

    private readonly JoinCodes codes = new(codesFile);
    private readonly byte[] fingerprint = LanDiscovery.Fingerprint(certificate.TargetCertificate);
    private QuicListener? listener;
    private CancellationTokenSource? serving;
    private DateTimeOffset announceAt;
    private int announced, connections;
    private string? lastProblem;

    /// <summary>Which addresses are answered, which are announced and how a packet is sent; tests stand in for the LAN here.</summary>
    internal Func<IPAddress, bool> OnLink { get; init; } = LanJoinWire.OnLocalSubnet;
    internal Func<IReadOnlyList<IPAddress>> Addresses { get; init; } = MeshTraversal.LocalAddresses;
    internal Func<byte[], CancellationToken, Task> Send { get; init; } = MulticastAsync;

    /// <summary>Where the join listener is; null while there is none.</summary>
    public IPEndPoint? ListeningAt => listener?.LocalEndPoint;

    /// <summary>Runs until <paramref name="stop"/>, then closes the listener.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { await RoundAsync(DateTimeOffset.UtcNow, stop).ConfigureAwait(false); }
                catch (Exception e) when (!stop.IsCancellationRequested) { Tell($"LAN join: {e.Message}"); }
                await Task.Delay(options.Poll, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await CloseAsync().ConfigureAwait(false); }
    }

    /// <summary>One look at the codes at <paramref name="now"/>: opens the listener when one is live and closes it when none is, and
    /// announces each when an announcement is due or a code has come.</summary>
    internal async Task RoundAsync(DateTimeOffset now, CancellationToken stop)
    {
        // A node that never made a code has no file, and gets none from this.
        var live = File.Exists(codesFile) ? codes.LiveMailboxes(now) : [];
        if (live.Count == 0)
        {
            await CloseAsync().ConfigureAwait(false);
            return;
        }
        if (listener is null) await OpenAsync(stop).ConfigureAwait(false);
        if (now < announceAt && live.Count <= announced) return;
        announceAt = now + options.Announce;
        announced = live.Count;
        var addresses = Addresses();
        foreach (var mailbox in live)
            await Send(LanJoinWire.Announce(mailbox, listener!.LocalEndPoint.Port, fingerprint, addresses), stop).ConfigureAwait(false);
    }

    private async Task OpenAsync(CancellationToken stop)
    {
        var protocols = new List<SslApplicationProtocol> { new(LanJoinWire.Alpn) };
        var server = new QuicServerConnectionOptions
        {
            DefaultStreamErrorCode = QuicPeerLink.StreamAbortedCode,
            DefaultCloseErrorCode = QuicPeerLink.ClosedCode,
            IdleTimeout = options.Idle,
            HandshakeTimeout = options.Handshake,
            MaxInboundBidirectionalStreams = 1,
            MaxInboundUnidirectionalStreams = 0,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls13,
                ApplicationProtocols = protocols,
            },
        };
        // MsQuic lets listeners with different ALPNs share the peer links' port.
        listener = await QuicListener.ListenAsync(new QuicListenerOptions
        {
            ListenEndPoint = new IPEndPoint(IPAddress.IPv6Any, options.Port),
            ApplicationProtocols = protocols,
            ListenBacklog = MaxConnections,
            ConnectionOptionsCallback = (connection, _, _) => OnLink(Plain(connection.RemoteEndPoint.Address))
                ? ValueTask.FromResult(server)
                : throw new AuthenticationException($"{Plain(connection.RemoteEndPoint.Address)} isn't on this machine's subnets"),
        }, stop).ConfigureAwait(false);
        serving = new CancellationTokenSource();
        lastProblem = null;
        _ = ServeAsync(listener, serving.Token);
        log($"LAN join: a join code is live; listening for joiners on UDP {listener.LocalEndPoint.Port}, this network only");
    }

    private async Task CloseAsync()
    {
        (var open, listener) = (listener, null);
        (var served, serving) = (serving, null);
        announced = 0;
        announceAt = default;
        if (served is not null) await served.CancelAsync().ConfigureAwait(false);
        if (open is null) return;
        await open.DisposeAsync().ConfigureAwait(false);
        log("LAN join: no join code is live; the join listener is closed");
    }

    private async Task ServeAsync(QuicListener from, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var connection = await from.AcceptConnectionAsync(cancel).ConfigureAwait(false);
                _ = AnswerAsync(connection, cancel);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (Exception e) { Tell($"LAN join: a connection was refused: {e.Message}"); }
        }
    }

    /// <summary>Answers one joiner's requests, one at a time, until it leaves, sends none for the idle limit or the listener closes.</summary>
    private async Task AnswerAsync(QuicConnection connection, CancellationToken cancel)
    {
        await using var _ = connection;
        try
        {
            if (Interlocked.Increment(ref connections) > MaxConnections) return;
            var from = Plain(connection.RemoteEndPoint.Address);
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                idle.CancelAfter(options.Idle);
                await using var stream = await connection.AcceptInboundStreamAsync(idle.Token).ConfigureAwait(false);
                var request = await LanJoinWire.ReadAllAsync(stream, LanJoinWire.MaxRequest, idle.Token).ConfigureAwait(false);
                var (status, answer) = await StepAsync(request, from, cancel).ConfigureAwait(false);
                var reply = new byte[2 + Encoding.UTF8.GetByteCount(answer)];
                BinaryPrimitives.WriteUInt16BigEndian(reply, (ushort)status);
                Encoding.UTF8.GetBytes(answer, reply.AsSpan(2));
                await stream.WriteAsync(reply, completeWrites: true, cancel).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is QuicException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { log($"LAN join: answering a joiner failed: {e.Message}"); }
        finally { Interlocked.Decrement(ref connections); }
    }

    private async Task<(int Status, string Answer)> StepAsync(byte[]? request, IPAddress from, CancellationToken cancel)
    {
        var step = request is { Length: > 1 } ? request[0] switch { LanJoinWire.Submit => "submit", LanJoinWire.Collect => "collect", _ => null } : null;
        if (begin(from) is not { } good) return (429, """{"error":"too many tries from this address; wait a few minutes"}""");
        // The step reads its body as one line.
        if (step is null || request.AsSpan().IndexOfAny((byte)'\n', (byte)'\r') >= 0) return (400, """{"error":"not an enrol request"}""");
        var (exit, output) = await enrol(step, from.ToString(), Convert.ToHexString(fingerprint), Encoding.UTF8.GetString(request.AsSpan(1)), cancel).ConfigureAwait(false);
        var (status, answer) = EnrolWire.Reply(exit, output);
        if (status == 200 || status == 202 && step == "collect") good();
        if (status != 202) log($"LAN join: {step} from {from} answered {status}");
        return (status, answer);
    }

    /// <summary>Logs a problem once, not on every round it lasts.</summary>
    private void Tell(string problem)
    {
        if (Interlocked.Exchange(ref lastProblem, problem) != problem) log(problem);
    }

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>Sends <paramref name="packet"/> once on every LAN interface, on IPv4 and IPv6.</summary>
    private static async Task MulticastAsync(byte[] packet, CancellationToken cancel)
    {
        foreach (var group in new[] { LanDiscovery.Group4, LanDiscovery.Group6 })
        {
            try
            {
                using var client = new UdpClient(group.AddressFamily);
                await LanDiscovery.MulticastAsync(client, group, LanDiscovery.Interfaces(group.AddressFamily), packet, cancel).ConfigureAwait(false);
            }
            catch (SocketException) { }
        }
    }
}

/// <summary>
/// The joiner's side of a join on the LAN (M.ORCH-T5183): dials <paramref name="offer"/>'s addresses in turn over QUIC with ALPN
/// <see cref="LanJoinWire.Alpn"/> and goes on only with the certificate the announcement named, which was made with the code. The code
/// is sent only then, inside TLS; the bodies and MACs are <see cref="EnrolClient"/>'s, bound to that certificate.
/// </summary>
[SupportedOSPlatform("linux"), SupportedOSPlatform("macos"), SupportedOSPlatform("windows")]
public sealed class LanEnrolClient(LanJoinOffer offer, TimeSpan timeout) : IEnrolClient
{
    private QuicConnection? connection;

    public async Task<(EnrolSubmitAnswer? Answer, string? Problem)> SubmitAsync(string code, ECDsa key, string machine, string user, string os, CancellationToken ct)
    {
        var (body, csr) = EnrolWire.Request(code, key, machine, user, os, offer.CertFingerprint);
        var (status, text) = await PostAsync(LanJoinWire.Submit, body, ct).ConfigureAwait(false);
        return EnrolWire.Submitted(status, text, code, csr, offer.CertFingerprint);
    }

    public async Task<(string? State, JoinGrant? Grant, string? Problem)> CollectAsync(string id, ECDsa key, CancellationToken ct)
    {
        var (status, text) = await PostAsync(LanJoinWire.Collect, new EnrolCollectBody(id, Convert.ToBase64String(Enrolment.CollectProof(key, id))), ct).ConfigureAwait(false);
        return EnrolWire.Collected(status, text);
    }

    /// <summary>Sends one request and reads its answer. A collect on a connection that has dropped is sent again on a new one; a
    /// submit isn't, since the code it carries may already be used.</summary>
    private async Task<(int Status, string Text)> PostAsync<T>(byte step, T body, CancellationToken ct)
    {
        byte[] request = [step, .. JsonSerializer.SerializeToUtf8Bytes(body, EnrolWire.Json)];
        for (var again = step == LanJoinWire.Collect; ; again = false)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                connection ??= await ConnectAsync(ct).ConfigureAwait(false);
                limit.CancelAfter(timeout);
                await using var stream = await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, limit.Token).ConfigureAwait(false);
                await stream.WriteAsync(request, completeWrites: true, limit.Token).ConfigureAwait(false);
                if (await LanJoinWire.ReadAllAsync(stream, LanJoinWire.MaxAnswer, limit.Token).ConfigureAwait(false) is not { Length: >= 2 } answer)
                    throw new IOException("the issuer's answer wasn't readable");
                return (BinaryPrimitives.ReadUInt16BigEndian(answer), Encoding.UTF8.GetString(answer.AsSpan(2)));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException($"no answer within {timeout.TotalSeconds:0} s"); }
            catch (QuicException) when (again && connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                connection = null;
            }
        }
    }

    private async Task<QuicConnection> ConnectAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var endPoint in offer.EndPoints)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                return await QuicConnection.ConnectAsync(new QuicClientConnectionOptions
                {
                    RemoteEndPoint = endPoint,
                    DefaultStreamErrorCode = QuicPeerLink.StreamAbortedCode,
                    DefaultCloseErrorCode = QuicPeerLink.ClosedCode,
                    HandshakeTimeout = timeout,
                    ClientAuthenticationOptions = new SslClientAuthenticationOptions
                    {
                        TargetHost = "mindattic-mesh-issuer",
                        EnabledSslProtocols = SslProtocols.Tls13,
                        ApplicationProtocols = [new(LanJoinWire.Alpn)],
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        // The joiner has no root yet; the announcement, made with the code, names the one certificate to take.
                        RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null
                            && CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()), offer.CertFingerprint),
                    },
                }, limit.Token).ConfigureAwait(false);
            }
            catch (AuthenticationException) { problems.Add($"{endPoint}: not the certificate announced"); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { problems.Add($"{endPoint}: no answer"); }
            catch (Exception e) when (e is QuicException or SocketException) { problems.Add($"{endPoint}: {e.Message}"); }
        }
        throw new IOException(string.Join("; ", problems));
    }

    public void Dispose() => connection?.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
