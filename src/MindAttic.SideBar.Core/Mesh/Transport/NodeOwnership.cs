using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// Whose machine this one is (M.ORCH-T5007, docs/MESH_ARCHITECTURE.md section l): the one check for "is this node kept", asked on the
/// node about itself. It comes from this node's own signed certificate (<see cref="EnrolWire.NodeCertFile"/>) and the signed roster it
/// holds, never from anything a caller says. A machine with no node certificate, or one from before keepers, names no keeper and is the
/// owner's own, as it always was. One whose certificate is there but can't be read, or doesn't say, is nobody's to assume:
/// <see cref="Known"/> is false and <see cref="OwnersOwn"/> with it, so what a kept node refuses is refused there too.
/// </summary>
public sealed record NodeOwnership(bool Known, string? Keeper)
{
    /// <summary>Whether this is the owner's own machine, where nothing changes. False for a kept node and for one that can't say.</summary>
    public bool OwnersOwn => Known && Keeper is null;

    /// <summary>Why this machine refuses <paramref name="what"/> ("deploys from another machine"), or null on the owner's own.</summary>
    public string? Refusal(string what) => OwnersOwn ? null
        : Known ? $"this machine is {Keeper}'s own, and only its keeper decides that here: it takes no {what}"
        : $"this machine's mesh certificate doesn't say whose machine it is, so it takes no {what}";

    /// <summary>Whose machine this one is now. Read again on every call, so a join or a rotation counts at once.</summary>
    public static NodeOwnership Here() => Read(EnrolWire.NodeCertFile, RosterStore.DefaultFile);

    /// <summary>What the node certificate in <paramref name="certFile"/> and, when given, the roster in <paramref name="rosterFile"/>
    /// say. Either naming a keeper makes it kept; with no certificate the roster is asked for <paramref name="machine"/> (this
    /// machine's name when null).</summary>
    public static NodeOwnership Read(string certFile, string? rosterFile = null, string? machine = null)
    {
        var unknown = new NodeOwnership(false, null);
        byte[]? der = null;
        try { der = File.ReadAllBytes(certFile); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return unknown; }

        string? nodeId = null;
        if (der is not null)
        {
            try
            {
                using var cert = X509CertificateLoader.LoadCertificate(der);
                var (readable, keeper) = NodeCertificate.ReadKeeper(cert);
                if (!readable) return unknown;
                if (keeper is not null) return new(true, keeper);
                nodeId = NodeKeys.NodeId(cert);
            }
            catch (CryptographicException) { return unknown; }
        }

        if (rosterFile is null) return new(true, null);
        var store = new RosterStore(rosterFile);
        if (store.Roster is not { } roster) return new(der is not null || !store.Unreadable, null);
        var here = machine ?? Environment.MachineName;
        var named = nodeId is not null ? roster.Member(nodeId)
            : roster.Members.FirstOrDefault(m => m.Keeper is not null && string.Equals(m.Machine.Trim(), here, StringComparison.OrdinalIgnoreCase)
                && !roster.Refuses(m.NodeId, DateTimeOffset.UtcNow));
        return new(true, named?.Keeper);
    }
}
