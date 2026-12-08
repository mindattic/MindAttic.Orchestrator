using System.Security.Cryptography.X509Certificates;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// This node as a join issuer (M.ORCH-T3780, M.ORCH-T3781): its issuer certificate, and a person's yes or no to a waiting join,
/// shared by <c>orchestrator mesh invite|approve</c> and the dashboard's pending-joins notice so both sign the same way.
/// </summary>
public static class EnrolIssuer
{
    /// <summary>This node's issuer certificate with its key: the one kept here, else one made from the mesh root on this machine,
    /// else, with <paramref name="found"/>, a new mesh founded here. Null with why when it can't issue.</summary>
    public static X509Certificate2? Issuer(bool found, DateTimeOffset now, out string? problem)
    {
        problem = null;
        if (MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile) is { } issuer) return issuer;
        var root = MeshCa.LoadRoot(MeshCa.RootKeyFile, MeshCa.RootCertFile);
        if (root is null && found && !File.Exists(MeshCa.RootKeyFile)) root = MeshCa.Found(MeshCa.RootKeyFile, MeshCa.RootCertFile, now);
        if (root is null)
        {
            problem = "This machine can't issue join codes: it holds no mesh issuer or root. Run orchestrator mesh invite on an issuer node, or --found to found a mesh here.";
            return null;
        }
        using (root)
        {
            var key = NodeKeys.Create();
            issuer = MeshCa.CreateIssuer(root, key, Environment.MachineName, now);
            MeshCa.SaveIssuer(issuer, key, MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            return issuer;
        }
    }

    /// <summary>Approves (<paramref name="approve"/>, signing its node certificate with this node's issuer for
    /// <paramref name="lifetime"/>, which the joiner then collects) or refuses the waiting join <paramref name="key"/> as this
    /// Windows user. Exit 0 done, 1 this node can't issue, 2 the join isn't waiting; and a line fit to show saying how it went.</summary>
    public static (int Exit, string Line) Answer(Enrolment enrolment, string key, bool approve, TimeSpan lifetime, DateTimeOffset now)
    {
        if (!approve)
            return enrolment.Refuse(key, Environment.UserName) ? (0, $"Refused {key}.") : (2, $"No join {key} is waiting.");
        using var issuer = Issuer(found: false, now, out var problem);
        if (issuer is null) return (1, problem!);
        if (!File.Exists(MeshCa.RootCertFile)) return (1, $"No mesh root certificate at {MeshCa.RootCertFile}.");
        using var root = X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        var (grant, refused) = enrolment.Approve(key, issuer, [issuer], root, [Environment.MachineName], lifetime, Environment.UserName, now);
        return grant is null
            ? (2, refused ?? "refused")
            : (0, $"Approved {grant.Certificate.GetNameInfo(X509NameType.SimpleName, false)} until {grant.Certificate.NotAfter:yyyy-MM-dd}; it collects its certificate on its next ask.");
    }
}
