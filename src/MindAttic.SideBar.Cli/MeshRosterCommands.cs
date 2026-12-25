using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh.Transport;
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
/// accepted for <c>MeshRotateGraceHours</c> more, so open links drain. No re-join. A node that isn't an issuer, or one given
/// <c>--via &lt;host&gt;</c>, asks an issuer's gateway at <c>POST /mesh/rotate</c> instead (M.ORCH-T3791; with no --via, an issuer
/// the roster names). Exit 1 when this node can't rotate, 2 when the issuer refuses, 3 when it doesn't answer.
/// </summary>
internal sealed class MeshRotateKeyCommand : Command<MeshRotateKeyCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--via <HOST>")]
        [System.ComponentModel.Description("Ask the issuer at this host name or address (optionally with :port) instead of this machine's.")]
        public string? Via { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (MeshRosters.Root() is not { } root) return 1;
        using (root)
        {
            using var oldKey = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (oldKey is null || !File.Exists(EnrolWire.NodeCertFile)) { AnsiConsole.MarkupLine("[red]This machine has no mesh node key and certificate yet; join with orchestrator mesh join.[/]"); return 1; }
            using var issuer = string.IsNullOrWhiteSpace(settings.Via) ? MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile) : null;
            if (issuer is null) return Remote(settings.Via, oldKey, root, now);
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

            EnrolWire.KeepRotated(newKey, grant.Certificate, [issuer], NodeKeys.NodeKeyFile, EnrolWire.NodeCertFile, EnrolWire.ChainFile);
            Rotated(oldCert, grant.Certificate, grant.Roster.Version);
            return 0;
        }
    }

    private static void Rotated(X509Certificate2 oldCert, X509Certificate2 newCert, long version) =>
        AnsiConsole.MarkupLine($"[green]Rotated[/] {Markup.Escape(Environment.MachineName)} from key {Markup.Escape(NodeKeys.NodeId(oldCert)[..8])} to {Markup.Escape(NodeKeys.NodeId(newCert)[..8])}, certified until {newCert.NotAfter:yyyy-MM-dd}; the old key is accepted for {Ctx.Settings.MeshRotateGraceHours}h more (roster v{version}).");

    /// <summary>Rotates through the issuer gateway <paramref name="via"/> names, or the first other issuer in the roster held.</summary>
    private static int Remote(string? via, System.Security.Cryptography.ECDsa oldKey, X509Certificate2 root, DateTimeOffset now)
    {
        var store = new RosterStore(RosterStore.DefaultFile);
        var roster = store.Roster;
        via = string.IsNullOrWhiteSpace(via)
            ? roster?.Members.FirstOrDefault(m => m.Has(RosterMember.Issuer) && !roster.Refuses(m.NodeId, now)
                && !string.Equals(m.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))?.Machine
            : via.Trim();
        if (via is null) { AnsiConsole.MarkupLine("[red]This machine isn't a mesh issuer and its roster names no other; rotate with --via <an issuer's host>.[/]"); return 1; }
        if (MeshEnrol.Gateway(via) is not { } uri) return 1;
        using var oldCert = X509CertificateLoader.LoadCertificateFromFile(EnrolWire.NodeCertFile);
        using var newKey = NodeKeys.Create();
        using var client = new EnrolClient(uri, TimeSpan.FromSeconds(Ctx.Settings.MeshJoinTimeoutSeconds));
        try
        {
            var (answer, problem) = client.RotateAsync(KeyRotation.Create(oldKey, oldCert, newKey), CancellationToken.None).GetAwaiter().GetResult();
            if (answer is null) { AnsiConsole.MarkupLine($"[red]The rotation was refused: {Markup.Escape(problem ?? "")}[/]"); return 2; }
            var (cert, chain, bad) = EnrolWire.CheckRotation(answer, newKey, root, now, oldCert);
            if (cert is null) { AnsiConsole.MarkupLine($"[red]The certificate the issuer sent doesn't check out: {Markup.Escape(bad ?? "")}[/]"); return 2; }
            using (cert)
            {
                EnrolWire.KeepRotated(newKey, cert, chain, NodeKeys.NodeKeyFile, EnrolWire.NodeCertFile, EnrolWire.ChainFile);
                foreach (var c in chain) c.Dispose();
                if (store.Offer(answer.Roster, root, now) is { } rosterProblem)
                    AnsiConsole.MarkupLine($"[yellow]The mesh roster wasn't kept: {Markup.Escape(rosterProblem)}; it arrives from a peer once linked.[/]");
                Rotated(oldCert, cert, answer.Roster.Read()?.Version ?? 0);
                return 0;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(uri.Host)} didn't answer: {Markup.Escape(ex.Message)}[/]");
            return 3;
        }
    }
}

/// <summary>
/// <c>orchestrator mesh rendezvous issue &lt;csr&gt; --name &lt;host&gt; --out &lt;cer&gt;</c> (M.ORCH-T4484,
/// docs/electron/rendezvous-runbook.md): on an issuer node, signs the request the rendezvous's <c>keygen</c> made on its box for
/// <c>MeshNodeCertDays</c>, publishes the next roster with it as a <c>rendezvous</c> member (not a node, so no link is kept to it)
/// and writes the certificate, then this issuer's, as PEM to --out. Exit 1 when this node can't issue, 2 when the request or
/// the roster is refused.
/// </summary>
internal sealed class MeshRendezvousIssueCommand : Command<MeshRendezvousIssueCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<CSR>")]
        [System.ComponentModel.Description("The certificate request MindAttic.SideBar.Rendezvous keygen wrote (PEM or DER).")]
        public string Csr { get; init; } = "";

        [CommandOption("--name <HOST>")]
        [System.ComponentModel.Description("The rendezvous's host name, its certificate's and roster entry's name.")]
        public string Name { get; init; } = "";

        [CommandOption("--out <CER>")]
        [System.ComponentModel.Description("Where its certificate is written, with this issuer's after it.")]
        public string Out { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var name = settings.Name.Trim();
        if (name.Length == 0 || settings.Out.Length == 0) { AnsiConsole.MarkupLine("[red]Give --name <host> and --out <cer>.[/]"); return 2; }
        if (!File.Exists(settings.Csr)) { AnsiConsole.MarkupLine($"[red]No certificate request at {Markup.Escape(settings.Csr)}.[/]"); return 2; }
        CertificateRequest csr;
        try
        {
            var text = File.ReadAllText(settings.Csr);
            csr = text.Contains("-----BEGIN CERTIFICATE REQUEST-----", StringComparison.Ordinal)
                ? CertificateRequest.LoadSigningRequestPem(text, System.Security.Cryptography.HashAlgorithmName.SHA256)
                : CertificateRequest.LoadSigningRequest(File.ReadAllBytes(settings.Csr), System.Security.Cryptography.HashAlgorithmName.SHA256);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(settings.Csr)} isn't a certificate request signed by its own key.[/]");
            return 2;
        }
        using (var requested = csr.PublicKey.GetECDsaPublicKey())
            if (requested is null) { AnsiConsole.MarkupLine("[red]The request isn't for an ECDSA key; make it with MindAttic.SideBar.Rendezvous keygen.[/]"); return 2; }

        var now = DateTimeOffset.UtcNow;
        if (MeshRosters.Root() is not { } root) return 1;
        using (root)
        {
            using var issuer = MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            if (issuer is null) { AnsiConsole.MarkupLine("[red]This machine isn't a mesh issuer; issue from an issuer node.[/]"); return 1; }
            // M.ORCH-T5002: a kept node's key or name never gets the rendezvous role.
            if (EnrolIssuer.KeptHere(EnrolWire.NodeCertFile) is { } keptHere) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(keptHere)}[/]"); return 1; }
            var store = new RosterStore(RosterStore.DefaultFile);
            if (store.Unreadable) { AnsiConsole.MarkupLine("[red]This machine's mesh roster can't be read, so it can't tell whether that key is a member's own machine.[/]"); return 1; }
            var known = store.Roster ?? MeshRosters.First(issuer, root, now);
            if (known.KeeperConflict(NodeKeys.NodeId(csr.PublicKey.ExportSubjectPublicKeyInfo()), name, null, now) is { } conflict) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(conflict)}[/]"); return 2; }
            using var cert = NodeCertificate.Issue(issuer, csr.PublicKey, name, MeshCa.MeshId(root), now, TimeSpan.FromDays(Ctx.Settings.MeshNodeCertDays));
            var roster = known.With(RosterMember.For(cert, [RosterMember.Rendezvous], Environment.UserName, now));
            if (MeshRosters.Publish(store, roster, issuer, root, now) is { } refused) { AnsiConsole.MarkupLine($"[red]The roster wasn't taken: {Markup.Escape(refused)}[/]"); return 2; }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings.Out))!);
            File.WriteAllText(settings.Out, cert.ExportCertificatePem() + "\n" + issuer.ExportCertificatePem() + "\n");
            AnsiConsole.MarkupLine($"[green]Issued[/] rendezvous {Markup.Escape(name)} key {Markup.Escape(NodeKeys.NodeId(cert)[..8])} until {cert.NotAfter:yyyy-MM-dd}, "
                + $"in roster v{roster.Version}; its certificate and this issuer's are in {Markup.Escape(settings.Out)}.");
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
    public static RosterBody First(X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now) => EnrolIssuer.FirstRoster(signer, root, now);

    /// <summary>Signs <paramref name="roster"/> with <paramref name="signer"/> and keeps it; null when kept, else why not.</summary>
    public static string? Publish(RosterStore store, RosterBody roster, X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now) =>
        store.Offer(RevocationList.Sign(roster, signer), root, now);
}
