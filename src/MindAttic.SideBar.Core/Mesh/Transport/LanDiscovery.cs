using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>One node's LAN announcement (M.ORCH-T3699, docs/electron/mesh-transport.md section 7): its mesh (the 8 bytes of its
/// mesh id), NodeId, link port, the SHA-256 of its certificate, its addresses and the unix time it was sent, signed with its node
/// key. <see cref="Signed"/> is the exact bytes <see cref="Signature"/> covers.</summary>
public sealed record LanAnnouncement(byte[] MeshTag, string NodeId, int Port, byte[] CertFingerprint, IReadOnlyList<IPAddress> Addresses,
    long UnixTime, byte[] Signature, byte[] Signed);

/// <summary>A member announced itself at <paramref name="Addresses"/> (the packet's source first) on <paramref name="Port"/>. Only a
/// hint where to dial: the link is still mutual TLS, checked by <see cref="LanDiscovery.CheckAtConnect"/>.</summary>
public sealed record LanPeerHint(string NodeId, IReadOnlyList<IPAddress> Addresses, int Port, byte[] CertFingerprint, DateTimeOffset SeenAt);

/// <summary>
/// Nodes on the same network find each other without the rendezvous (M.ORCH-T3699, docs/electron/mesh-transport.md section 7):
/// every <c>MeshLanAnnounceSeconds</c> each node multicasts a signed <see cref="LanAnnouncement"/> to <see cref="Group4"/> and
/// <see cref="Group6"/> on <see cref="Port"/>. A receiver drops other meshes, its own, non-members (no certificate for the NodeId),
/// a certificate fingerprint or signature that doesn't match, anything more than <see cref="MaxAge"/> from now, and anything not
/// newer than the last seen from that NodeId; what's left becomes a <see cref="LanPeerHint"/>. The announcement is never trusted
/// on its own: <see cref="CheckAtConnect"/> requires the dialled peer's TLS certificate to be a mesh member, to be the NodeId
/// announced and to have the announced fingerprint. <c>MeshLanDiscovery</c> off sends and listens to nothing.
/// </summary>
/// <param name="root">The mesh root; the mesh tag is its mesh id.</param>
/// <param name="nodeKey">This node's key, which signs its announcements.</param>
/// <param name="nodeCertificate">This node's certificate, whose fingerprint is announced.</param>
/// <param name="memberCertificate">A member NodeId's certificate already accepted by <see cref="PeerValidator"/> (cached from an
/// earlier link or the roster's certificate list); null for a NodeId that isn't a member.</param>
/// <param name="validator">The mesh's peer validator, used at TLS connect.</param>
public sealed class LanDiscovery(X509Certificate2 root, ECDsa nodeKey, X509Certificate2 nodeCertificate,
    Func<string, X509Certificate2?> memberCertificate, PeerValidator validator)
{
    /// <summary>The IPv4 multicast group and the IPv6 link-local one, and the UDP port both use.</summary>
    public static readonly IPAddress Group4 = IPAddress.Parse("239.255.77.77"), Group6 = IPAddress.Parse("ff02::7747");

    public const int Port = 7447;

    /// <summary>How far an announcement's time may be from the receiver's before it is dropped.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(120);

    private static readonly byte[] magic = "MAML"u8.ToArray();
    private const byte Version = 1;
    private const int SignatureLength = 64, MaxPacket = 1200;

    private readonly byte[] meshTag = Convert.FromHexString(MeshCa.MeshId(root));
    private readonly string ownNodeId = NodeKeys.NodeId(nodeKey);
    private readonly byte[] ownFingerprint = Fingerprint(nodeCertificate);
    private readonly Dictionary<string, long> lastSeen = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>The SHA-256 of <paramref name="cert"/>'s DER encoding.</summary>
    public static byte[] Fingerprint(X509Certificate2 cert) => SHA256.HashData(cert.RawDataMemory.Span);

    /// <summary>This node's announcement of <paramref name="port"/> and <paramref name="addresses"/> at <paramref name="now"/>.</summary>
    public byte[] Announce(int port, IReadOnlyList<IPAddress> addresses, DateTimeOffset now) =>
        Encode(meshTag, nodeKey, port, ownFingerprint, addresses, now.ToUnixTimeSeconds());

    /// <summary>An announcement's bytes: the fields, then the P1363 ECDSA-SHA256 signature over them with <paramref name="key"/>.</summary>
    public static byte[] Encode(byte[] meshTag, ECDsa key, int port, byte[] certFingerprint, IReadOnlyList<IPAddress> addresses, long unixTime)
    {
        if (meshTag.Length != 8) throw new ArgumentException("A mesh tag is 8 bytes.", nameof(meshTag));
        if (certFingerprint.Length != 32) throw new ArgumentException("A fingerprint is 32 bytes.", nameof(certFingerprint));
        if (port is <= 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(port));
        var nodeId = Encoding.ASCII.GetBytes(NodeKeys.NodeId(key));
        using var body = new MemoryStream();
        body.Write(magic);
        body.WriteByte(Version);
        body.Write(meshTag);
        body.WriteByte((byte)nodeId.Length);
        body.Write(nodeId);
        Span<byte> number = stackalloc byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(number, (ushort)port);
        body.Write(number[..2]);
        body.Write(certFingerprint);
        BinaryPrimitives.WriteInt64BigEndian(number, unixTime);
        body.Write(number);
        var listed = addresses.Take(16).ToList();
        body.WriteByte((byte)listed.Count);
        foreach (var address in listed)
        {
            var bytes = address.GetAddressBytes();
            body.WriteByte((byte)bytes.Length);
            body.Write(bytes);
        }
        var signed = body.ToArray();
        return [.. signed, .. key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)];
    }

    /// <summary>The announcement in <paramref name="packet"/>; null when it isn't one (any other UDP traffic on the port).</summary>
    public static LanAnnouncement? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length > MaxPacket || packet.Length < magic.Length + 1 + 8 + 1 + SignatureLength || !packet.StartsWith(magic)) return null;
        var at = magic.Length;
        if (packet[at++] != Version) return null;
        var body = packet[..^SignatureLength].ToArray();
        bool Take(int count, out ReadOnlySpan<byte> taken)
        {
            taken = default;
            if (at + count > body.Length) return false;
            taken = body.AsSpan(at, count);
            at += count;
            return true;
        }
        if (!Take(8, out var tag) || !Take(1, out var idLength) || !Take(idLength[0], out var id) || !Take(2, out var port)
            || !Take(32, out var fingerprint) || !Take(8, out var time) || !Take(1, out var count)) return null;
        var addresses = new List<IPAddress>();
        for (var i = 0; i < count[0]; i++)
        {
            if (!Take(1, out var length) || length[0] is not (4 or 16) || !Take(length[0], out var address)) return null;
            addresses.Add(new IPAddress(address));
        }
        if (at != body.Length || BinaryPrimitives.ReadUInt16BigEndian(port) == 0) return null;
        return new LanAnnouncement(tag.ToArray(), Encoding.ASCII.GetString(id), BinaryPrimitives.ReadUInt16BigEndian(port), fingerprint.ToArray(),
            addresses, BinaryPrimitives.ReadInt64BigEndian(time), packet[^SignatureLength..].ToArray(), body);
    }

    /// <summary>Why <paramref name="announcement"/> is dropped at <paramref name="now"/>, or null when it is a hint worth dialling.
    /// An accepted one moves the NodeId's last-seen time, so a replay of it is dropped.</summary>
    public string? Verify(LanAnnouncement announcement, DateTimeOffset now)
    {
        if (!announcement.MeshTag.AsSpan().SequenceEqual(meshTag)) return "another mesh";
        if (string.Equals(announcement.NodeId, ownNodeId, StringComparison.Ordinal)) return "this node's own";
        var age = now.ToUnixTimeSeconds() - announcement.UnixTime;
        if (age > MaxAge.TotalSeconds || -age > MaxAge.TotalSeconds) return "too old or from the future";
        if (memberCertificate(announcement.NodeId) is not { } cert || !string.Equals(NodeKeys.NodeId(cert), announcement.NodeId, StringComparison.Ordinal))
            return "not a member";
        if (!Fingerprint(cert).AsSpan().SequenceEqual(announcement.CertFingerprint)) return "not the member's certificate";
        using (var key = cert.GetECDsaPublicKey())
        {
            if (key is null || !key.VerifyData(announcement.Signed, announcement.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return "bad signature";
        }
        lock (gate)
        {
            if (lastSeen.TryGetValue(announcement.NodeId, out var last) && announcement.UnixTime <= last) return "not newer than the last";
            lastSeen[announcement.NodeId] = announcement.UnixTime;
        }
        return null;
    }

    /// <summary>The hint a received <paramref name="packet"/> from <paramref name="source"/> gives, or null when it is dropped. While
    /// Tailscale is forbidden the hint holds no Tailscale address (M.ORCH-T4440).</summary>
    public LanPeerHint? Receive(ReadOnlySpan<byte> packet, IPAddress source, DateTimeOffset now)
    {
        if (Parse(packet) is not { } announcement || Verify(announcement, now) is not null) return null;
        var addresses = new List<IPAddress> { source };
        addresses.AddRange(announcement.Addresses.Where(a => !a.Equals(source)));
        addresses.RemoveAll(Candidates.Refused);
        return new LanPeerHint(announcement.NodeId, addresses, announcement.Port, announcement.CertFingerprint, now);
    }

    /// <summary>Whether the peer dialled from <paramref name="hint"/> may be linked: its TLS certificate <paramref name="presented"/>
    /// (with the issuers it sent) must pass <see cref="PeerValidator"/> as the announced NodeId and carry the announced fingerprint.</summary>
    public PeerCheck CheckAtConnect(LanPeerHint hint, X509Certificate2 presented, IEnumerable<X509Certificate2>? intermediates = null, DateTimeOffset? now = null)
    {
        var check = validator.Validate(presented, intermediates, hint.NodeId, now);
        if (!check.Ok) return check;
        return Fingerprint(presented).AsSpan().SequenceEqual(hint.CertFingerprint)
            ? check : new PeerCheck(false, check.NodeId, "the certificate isn't the one announced");
    }

    /// <summary>The TLS callback for a dial from <paramref name="hint"/>: accepts only what <see cref="CheckAtConnect"/> accepts,
    /// whatever Windows thinks of the chain.</summary>
    public RemoteCertificateValidationCallback ValidationCallback(LanPeerHint hint) => (_, certificate, chain, _) =>
    {
        if (certificate is null) return false;
        var presented = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        var sent = chain is null ? null
            : chain.ChainPolicy.ExtraStore.Concat(chain.ChainElements.Select(e => e.Certificate).Skip(1)).ToList();
        return CheckAtConnect(hint, presented, sent).Ok;
    };

    /// <summary>Announces every <paramref name="interval"/> and passes each accepted hint to <paramref name="found"/>, on IPv4 and
    /// IPv6 (a family this machine can't use is skipped), until <paramref name="cancel"/>; does nothing when
    /// <paramref name="enabled"/> is false. The group is joined, and each announcement sent, on every up, multicast-capable,
    /// non-loopback interface with an address of the family (M.ORCH-T5501): left to the default, Windows sends on the
    /// lowest-metric multicast route, which can be a VPN adapter (Radmin VPN on SnowCrash) rather than the LAN. VPN and tunnel
    /// adapters are sent on too; a receiver keeps one copy per NodeId and time (<see cref="Verify"/>). The interfaces are listed
    /// again at every announcement, and at once when an address changes.</summary>
    public async Task RunAsync(bool enabled, TimeSpan interval, int linkPort, Func<IReadOnlyList<IPAddress>> addresses,
        Action<LanPeerHint> found, CancellationToken cancel)
    {
        if (!enabled) return;
        if (interval < TimeSpan.FromSeconds(1)) interval = TimeSpan.FromSeconds(1);
        var loops = new List<Task>();
        foreach (var group in new[] { Group4, Group6 })
        {
            UdpClient client;
            try { client = Open(group); }
            catch (SocketException) { continue; }
            loops.Add(Listen(client, found, cancel));
            loops.Add(Send(client, group, interval, linkPort, addresses, cancel));
        }
        try { await Task.WhenAll(loops).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    internal static UdpClient Open(IPAddress group)
    {
        var family = group.AddressFamily;
        var client = new UdpClient(family);
        try
        {
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(family == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, Port));
            client.MulticastLoopback = false;
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task Listen(UdpClient client, Action<LanPeerHint> found, CancellationToken cancel)
    {
        using var _ = client;
        while (!cancel.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try { received = await client.ReceiveAsync(cancel).ConfigureAwait(false); }
            catch (SocketException) { continue; }
            if (Receive(received.Buffer, received.RemoteEndPoint.Address, DateTimeOffset.UtcNow) is { } hint) found(hint);
        }
    }

    private async Task Send(UdpClient client, IPAddress group, TimeSpan interval, int linkPort, Func<IReadOnlyList<IPAddress>> addresses, CancellationToken cancel)
    {
        var joined = new HashSet<int>();
        using var changed = new SemaphoreSlim(0, 1);
        NetworkAddressChangedEventHandler wake = (_, _) =>
        {
            try { changed.Release(); }
            catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { }
        };
        NetworkChange.NetworkAddressChanged += wake;
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                var interfaces = Interfaces(group.AddressFamily);
                Join(client, group, interfaces.Select(i => i.Index).ToList(), joined);
                var packet = Announce(linkPort, addresses(), DateTimeOffset.UtcNow);
                await MulticastAsync(client, group, interfaces, packet, cancel).ConfigureAwait(false);
                await changed.WaitAsync(interval, cancel).ConfigureAwait(false);
            }
        }
        finally { NetworkChange.NetworkAddressChanged -= wake; }
    }

    /// <summary>Sends <paramref name="packet"/> to <paramref name="group"/> once on each of <paramref name="interfaces"/>; one that
    /// can't send is skipped.</summary>
    internal static async Task MulticastAsync(UdpClient client, IPAddress group, IReadOnlyList<(int Index, IPAddress Address)> interfaces,
        byte[] packet, CancellationToken cancel)
    {
        var to = new IPEndPoint(group, Port);
        foreach (var (index, address) in interfaces)
        {
            try
            {
                if (group.AddressFamily == AddressFamily.InterNetwork)
                    client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, BitConverter.ToInt32(address.GetAddressBytes()));
                else client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, index);
                await client.SendAsync(packet, to, cancel).ConfigureAwait(false);
            }
            catch (SocketException) { }
        }
    }

    /// <summary>Joins <paramref name="group"/> on each interface in <paramref name="indexes"/> not yet in <paramref name="joined"/>,
    /// first forgetting the ones no longer listed, so an interface that went down and came back is joined again.</summary>
    internal static void Join(UdpClient client, IPAddress group, IReadOnlyList<int> indexes, HashSet<int> joined)
    {
        joined.IntersectWith(indexes);
        foreach (var index in indexes)
        {
            if (joined.Contains(index)) continue;
            try
            {
                if (group.AddressFamily == AddressFamily.InterNetwork)
                    client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group, index));
                else
                    client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.AddMembership, new IPv6MulticastOption(group, index));
                joined.Add(index);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse) { joined.Add(index); }
            catch (SocketException) { }
        }
    }

    /// <summary>The up, multicast-capable, non-loopback interfaces with an address of <paramref name="family"/>: each one's index
    /// and that address (for IPv4, what IP_MULTICAST_IF names).</summary>
    internal static List<(int Index, IPAddress Address)> Interfaces(AddressFamily family)
    {
        var list = new List<(int, IPAddress)>();
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return list; }
        foreach (var n in all)
        {
            try
            {
                if (n.OperationalStatus != OperationalStatus.Up || !n.SupportsMulticast || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var properties = n.GetIPProperties();
                var address = properties.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == family && !IPAddress.IsLoopback(a));
                if (address is null) continue;
                int? index = family == AddressFamily.InterNetwork ? properties.GetIPv4Properties()?.Index : properties.GetIPv6Properties()?.Index;
                if (index is { } i && !list.Exists(x => x.Item1 == i)) list.Add((i, address));
            }
            catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { }
        }
        return list;
    }
}
