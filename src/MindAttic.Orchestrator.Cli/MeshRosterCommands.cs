using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh revoke &lt;node&gt; [--reason &lt;why&gt;] [--root]</c> (M.ORCH-T3696, docs/electron/mesh-transport.md
/// section 5): on an issuer node, publishes the next roster with the node revoked (every key the machine name or NodeId prefix
/// names, or a full NodeId the roster doesn't list), which every peer then refuses. An issuer can't revoke itself; <c>--root</c>
/// signs with the mesh root on the founding node instead, which overrides any issuer. Exit 1 when this node can't sign, 2 when
/// the node isn't found or the roster isn't taken.
/// </summary>
internal sealed class MeshRevokeCommand : Command<MeshRevokeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NODE>")]
        [System.ComponentModel.Description("The machine name, a NodeId prefix of at least 8 characters, or a full NodeId.")]
        public string Node { get; init; } = "";

        [CommandOption("--reason <WHY>")]
        [System.ComponentModel.Description("Why, kept in the roster.")]
        public string Reason { get; init; } = "revoked";

        [CommandOption("--root")]
        [System.ComponentModel.Description("Sign with the mesh root held on this machine instead of its issuer.")]
        public bool Root { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (MeshRosters.Root() is not { } root) return 1;
        using (root)
        {
            using var signer = settings.Root ? MeshCa.LoadRoot(MeshCa.RootKeyFile, MeshCa.RootCertFile) : MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            if (signer is null)
            {
                AnsiConsole.MarkupLine(settings.Root ? "[red]This machine doesn't hold the mesh root.[/]" : "[red]This machine isn't a mesh issuer; revoke from an issuer node.[/]");
                return 1;
            }
            var store = new RosterStore(RosterStore.DefaultFile);
            var roster = store.Roster ?? MeshRosters.First(signer, root, now);
            var text = settings.Node.Trim();
            var targets = roster.Find(text, now).Select(m => m.NodeId).Where(id => !roster.IsRevoked(id)).ToList();
            if (targets.Count == 0 && text.Length == 32 && text.All(c => char.IsAsciiLetterLower(c) || c is >= '2' and <= '7')) targets.Add(text);
            if (targets.Count == 0) { AnsiConsole.MarkupLine($"[red]The roster names no member {Markup.Escape(text)} that isn't already revoked.[/]"); return 2; }
            var signerId = NodeKeys.NodeId(signer);
            foreach (var id in targets)
            {
                var (next, problem) = roster.Revoke(id, settings.Reason, Environment.UserName, signerId, now);
                if (next is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]"); return 2; }
                roster = next;
            }
            if (MeshRosters.Publish(store, roster, signer, root, now) is { } refused) { AnsiConsole.MarkupLine($"[red]The roster wasn't taken: {Markup.Escape(refused)}[/]"); return 2; }
            foreach (var id in targets)
                AnsiConsole.MarkupLine($"[green]Revoked[/] {Markup.Escape(roster.Member(id)?.Machine ?? "?")} key {Markup.Escape(id[..8])} in roster v{roster.Version}.");
            return 0;
        }
    }
}

/// <summary>
/// <c>orchestrator mesh rotate-key</c> (M.ORCH-T3696): makes this node a new key, has the issuer on this machine certify it under
/// the same machine name on the strength of the old key's signature, and publishes a roster with the old key marked rotated and
/// accepted for <c>MeshRotateGraceHours</c> more, so open links drain. No re-join. Asking an issuer on another machine is
/// M.ORCH-T3782. Exit 1 when this node can't rotate here, 2 when the issuer refuses.
/// </summary>
internal sealed class MeshRotateKeyCommand : Command<MeshRotateKeyCommand.Settings>
{
    public sealed class Settings : CommandSettings { }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (MeshRosters.Root() is not { } root) return 1;
        using (root)
        {
            using var oldKey = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (oldKey is null || !File.Exists(EnrolWire.NodeCertFile)) { AnsiConsole.MarkupLine("[red]This machine has no mesh node key and certificate yet; join with orchestrator mesh join.[/]"); return 1; }
            using var issuer = MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            if (issuer is null) { AnsiConsole.MarkupLine("[red]This machine isn't a mesh issuer; rotating through another machine's issuer is M.ORCH-T3782.[/]"); return 1; }
            using var oldCert = X509CertificateLoader.LoadCertificateFromFile(EnrolWire.NodeCertFile);
            var chain = new X509Certificate2Collection();
            if (File.Exists(EnrolWire.ChainFile)) chain.ImportFromPemFile(EnrolWire.ChainFile);
            chain.Add(issuer);
            using var newKey = NodeKeys.Create();
            var store = new RosterStore(RosterStore.DefaultFile);
            var roster = store.Roster ?? MeshRosters.First(issuer, root, now);
            var s = Ctx.Settings;
            var (grant, problem) = KeyRotation.Approve(KeyRotation.Create(oldKey, oldCert, newKey), issuer, [.. chain], root, roster,
                TimeSpan.FromDays(s.MeshNodeCertDays), TimeSpan.FromHours(s.MeshRotateGraceHours), Environment.UserName, now);
            if (grant is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]"); return 2; }
            if (MeshRosters.Publish(store, grant.Roster, issuer, root, now) is { } refused) { AnsiConsole.MarkupLine($"[red]The roster wasn't taken: {Markup.Escape(refused)}[/]"); return 2; }

            string keyNext = NodeKeys.NodeKeyFile + ".next", certNext = EnrolWire.NodeCertFile + ".next";
            NodeKeys.Save(newKey, keyNext);
            File.WriteAllBytes(certNext, grant.Certificate.Export(X509ContentType.Cert));
            File.WriteAllText(EnrolWire.ChainFile, issuer.ExportCertificatePem() + "\n");
            File.Move(certNext, EnrolWire.NodeCertFile, overwrite: true);
            File.Move(keyNext, NodeKeys.NodeKeyFile, overwrite: true);
            var newId = NodeKeys.NodeId(grant.Certificate);
            AnsiConsole.MarkupLine($"[green]Rotated[/] {Markup.Escape(Environment.MachineName)} from key {Markup.Escape(NodeKeys.NodeId(oldCert)[..8])} to {Markup.Escape(newId[..8])}, certified until {grant.Certificate.NotAfter:yyyy-MM-dd}; the old key is accepted for {s.MeshRotateGraceHours}h more (roster v{grant.Roster.Version}).");
            return 0;
        }
    }
}

/// <summary>This node's roster (M.ORCH-T3696): the first one an issuer makes, and signing and keeping the next.</summary>
internal static class MeshRosters
{
    /// <summary>The mesh root certificate this node trusts; null, after saying so, when it has none.</summary>
    public static X509Certificate2? Root()
    {
        if (File.Exists(MeshCa.RootCertFile)) return X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        AnsiConsole.MarkupLine($"[red]No mesh root certificate at {Markup.Escape(MeshCa.RootCertFile)}.[/]");
        return null;
    }

    /// <summary>The roster an issuer starts from when it holds none: itself as issuer and, when this machine is a node, its node key.</summary>
    public static RosterBody First(X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now)
    {
        var members = new List<RosterMember>();
        if (!signer.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span))
            members.Add(RosterMember.For(signer, [RosterMember.Issuer], Environment.UserName, now) with { Machine = Environment.MachineName });
        if (File.Exists(EnrolWire.NodeCertFile))
        {
            using var node = X509CertificateLoader.LoadCertificateFromFile(EnrolWire.NodeCertFile);
            members.Add(RosterMember.For(node, [RosterMember.Node], Environment.UserName, now));
        }
        return RosterBody.First(MeshCa.MeshId(root), members) with { Version = 0 };
    }

    /// <summary>Signs <paramref name="roster"/> with <paramref name="signer"/> and keeps it; null when kept, else why not.</summary>
    public static string? Publish(RosterStore store, RosterBody roster, X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now) =>
        store.Offer(RevocationList.Sign(roster, signer), root, now);
}
