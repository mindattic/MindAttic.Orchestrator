using System.Diagnostics;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Term;

// The team gateway (M.ORCH-T933): see GatewayOptions.Usage and docs/spikes/cli-host-viewer.md, "Phase 3 gateway".
var options = GatewayOptions.Parse(args, out var error);
if (options is null || options.Command == "help")
{
    if (error.Length > 0) Console.Error.WriteLine(error);
    Console.Error.WriteLine(GatewayOptions.Usage);
    return options is null ? 2 : 0;
}

MeshOverlayChoice.ForbidTailscale = options.MeshForbidTailscale;
var log = new GatewayLog(options.Command == "serve" ? options.DataDir : null);
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    log.Write($"unhandled exception (terminating={e.IsTerminating}): {(e.ExceptionObject as Exception)?.GetType().Name}: {(e.ExceptionObject as Exception)?.Message}");
TaskScheduler.UnobservedTaskException += (_, e) => { log.Error(e.Exception, "unobserved task exception; contained"); e.SetObserved(); };

try
{
    switch (options.Command)
    {
        case "token":
        {
            // Reading the signing key proves you are this machine's owner, so the token is minted here, not over HTTP.
            var tokens = new GatewayTokens(GatewayKeys.LoadOrCreate(options.DataDir, GatewayKeys.SigningKeyFile));
            var (token, _) = tokens.Issue(options.Owner, options.Scope, TimeSpan.FromMinutes(options.Minutes ?? options.TokenMinutes));
            Console.WriteLine(token);
            return 0;
        }
        case "owner-key":
            Console.WriteLine(GatewayKeys.Text(GatewayKeys.LoadOrCreate(options.DataDir, GatewayKeys.OwnerKeyFile)));
            return 0;
        case "fingerprint":
        {
            using var cert = GatewayCertificates.Load(options);
            Console.WriteLine(GatewayCertificates.Pin(cert));
            return 0;
        }
    }

    // One gateway per user session: a second exits at once, leaving the first serving.
    using var single = new Mutex(initiallyOwned: true, @"Local\mindattic-orchestrator-gateway", out var first);
    if (!first)
    {
        log.Write("another gateway is already running; exiting");
        return 3;
    }

    // This process's edge on the app bus (M.ORCH-T4121), taken once before anything sends.
    MindAttic.SideBar.Status.AppBusFlow.Use(MindAttic.SideBar.Status.AppBusFlow.Gateway);
    // Its HTTP calls to mesh peers, the Tailscale path, count per peer too (M.ORCH-T4119).
    MindAttic.SideBar.Flow.MeshHttpFlow.Use();
    var certificate = GatewayCertificates.Load(options);
    var pin = GatewayCertificates.Pin(certificate);
    // M.ORCH-T935: the Vault's secret values, held in memory only, so the masker hides them as literal strings on remote streams.
    var secrets = new SecretMasker(VaultSecrets.Load(log.Write));
    log.Write($"masking token shapes and {secrets.LiteralCount} Vault-held values on remote streams");
    using var broadcast = new BroadcastFile(options.DataDir);
    var watchers = new WatcherBoard(options.DataDir, message => TermWatchersBus.TrySend(message));
    var signingKey = new SigningKeyFile(options.DataDir);
    var grants = new AclGrants(options.Owner, options.DataDir);
    // Hub phase 2b (M.ORCH-T1667): the hosts this gateway started under members' own Windows accounts. Empty, and so inert, unless
    // the hub policy (HubMemberSessions and HubMemberWindowsUsers, on the host) let a member start one.
    TimeSpan StartWait() => grants.Hub?.StartWait ?? TimeSpan.FromSeconds(TermHubPolicy.DefaultStartWaitSeconds);
    var memberHosts = new TermMemberHosts(options.DataDir, startWait: StartWait);
    var members = new MemberSessionLauncher(LogonRunAs.Instance, CredentialManagerMemberCredentials.Instance, memberHosts,
        cliHostExe: GatewayCliHost.Find, workspaceRoot: () => TicketsRunner.WorkspaceRoot, registryRoot: () => TermMemberHosts.DefaultRegistryRoot,
        peerSid: () => OperatingSystem.IsWindows() ? TermPipeAcl.CurrentUser.Value : string.Empty, startWait: StartWait);
    // M.ORCH-T4262: off Windows the member routes answer MemberHostsRefusal (501) instead of starting anything.
    if (!MindAttic.SideBar.Platform.Capabilities.Has(MindAttic.SideBar.Platform.Capabilities.MemberHosts))
        log.Write("hub member hosts are Windows-only; members' CLIs under their own accounts are refused on this host");
    // M.ORCH-T2832: orchestrator mesh mirror-check's echo-shell probes, reaped past --mirror-probe-max-minutes.
    using var mirrorProbes = new CliHostMirrorProbes(GatewayCliHost.Find, TimeSpan.FromMinutes(options.MirrorProbeMaxMinutes), log);
    // M.ORCH-T3044: GET /mesh/ui/stream's rows, from orchestrator ui follow, restarted after an exit.
    var meshUi = new MeshUiMirror();
    var meshUiFeed = new MeshUiFeed(meshUi, MeshUiFeed.Follow(options.UiFollowPollMs, log.Write), log.Write);
    // M.ORCH-T3787: the mesh link manager, only on a node enrolled in the mesh; elsewhere null, and GET /mesh/link answers 404.
    // M.ORCH-T3793: with a rendezvous set it dials through NAT traversal and runs LAN discovery.
    // M.ORCH-T3796: its channel registry runs with the node's channel settings.
    var meshLinks = await MindAttic.SideBar.Mesh.Transport.MeshLinkHost.StartAsync(options.MeshLinks, log.Write, traversal: options.MeshTraversal, channels: options.MeshChannels,
        flow: MindAttic.SideBar.Flow.FlowRegistry.Process, gatewayPort: options.Port).ConfigureAwait(false);
    // M.ORCH-T3782: the signed roster gossiped over those links; a newer one is applied to them at once.
    if (meshLinks is not null && File.Exists(MindAttic.SideBar.Mesh.Transport.MeshCa.RootCertFile))
    {
        var gossip = new MindAttic.SideBar.Mesh.Transport.RosterGossip(
            new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile),
            System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(MindAttic.SideBar.Mesh.Transport.MeshCa.RootCertFile),
            log.Write, MindAttic.SideBar.Mesh.Transport.UpdateNotices.Here());
        gossip.Applied += roster => _ = meshLinks.ApplyRosterAsync();
        gossip.Attach(meshLinks.Manager);
        // M.ORCH-T5007: a version the owner's deploy announced reaches the kept nodes' keepers with the roster's exchange.
        _ = gossip.WatchUpdatesAsync(meshLinks.Manager, options.MeshLinks.KeepAlive);
    }
    // M.ORCH-T5753: this machine's topics, from its daemon's status stream, for the peers on both peer streams.
    var topicStore = new MindAttic.SideBar.Settings.JsonStore();
    var topics = new MindAttic.SideBar.Mesh.PeerTopics(Environment.MachineName,
        () => TimeSpan.FromMilliseconds((topicStore.TryLoadSettings(out var s) ? s : new()).MeshPokeDebounceMs));
    // M.ORCH-T3802: the shared UI rows synced peer to peer over those links, from a replica on this machine's own kept copy (the
    // orchestrator.db state row the dashboard, daemon and CLI keep): rows they take in reach the peers, and the peers' rows reach them.
    // M.ORCH-T3803: replica.sync = sql leaves the rows to the shared database alone.
    MindAttic.SideBar.Mesh.Transport.PeerReplicaSync? uiSync = null;
    if (meshLinks is not null && options.MeshUiSync.Mode != MindAttic.SideBar.Mesh.Transport.ReplicaSyncChoice.Sql)
    {
        uiSync = new MindAttic.SideBar.Mesh.Transport.PeerReplicaSync(
            new MindAttic.SideBar.Mesh.MeshUiReplica(new MindAttic.SideBar.Settings.JsonStore()), options.MeshUiSync, log.Write) { Topics = topics };
        var topicRoster = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
        uiSync.TopicsCame += (nodeId, notices) =>
        {
            if (topicRoster.Roster?.Members.FirstOrDefault(m => m.NodeId == nodeId) is { } peer)
                MindAttic.SideBar.Mesh.PeerTopics.Publish(MindAttic.SideBar.Mesh.PeerTopics.From(peer.Machine, notices));
        };
        // M.ORCH-T4209: a peer's rows or edits taken over ui-sync are in the kept copy now, so this machine's UI stream feed, daemon
        // and dashboards are hinted as a peer's ui poke hints them, instead of reading them at their next timed pass.
        uiSync.Absorbed += (rev, epoch) =>
        {
            meshUiFeed.Hint();
            MeshPokeBus.TrySend(new MeshPokeEvent { What = MeshPokeBus.Ui, Rev = rev, Epoch = epoch });
        };
        uiSync.Attach(meshLinks.Manager);
    }
    // M.ORCH-T3800: this node's capacity, as the daemon last measured it, published to its peers over those links.
    using var capacity = new MindAttic.SideBar.Mesh.Transport.CapacityExchange(MindAttic.SideBar.Mesh.Transport.CapacityBook.Default, log.Write);
    if (meshLinks is not null) capacity.Attach(meshLinks.Manager);
    // M.ORCH-T4704: each linked peer's Flow summary, pulled over its rpc channel, for the Flow tab's mesh view.
    using var flow = new MindAttic.SideBar.Mesh.Transport.FlowExchange(MindAttic.SideBar.Mesh.Transport.FlowBook.Default, log.Write);
    if (meshLinks is not null) flow.Attach(meshLinks.Manager);
    // M.ORCH-T4714: the roster peers those links don't bring, pulled over Tailscale as mesh.transport orders it.
    var flowRoster = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
    var flowSettings = new MindAttic.SideBar.Settings.JsonStore();
    using var flowTailscale = new MindAttic.SideBar.Mesh.Transport.FlowTailscalePull(MindAttic.SideBar.Mesh.Transport.FlowBook.Default, flow,
        () => flowSettings.TryLoadSettings(out var s) ? s : null, () => flowRoster.Roster, nodeId => meshLinks?.Manager.Link(nodeId) is not null, log: log.Write);
    flowTailscale.Start();
    // M.ORCH-T5165: a spoke's mesh store calls go to the hub over its link (docs/contracts/HUB_STORE.md).
    if (meshLinks is not null) MindAttic.SideBar.Mesh.MeshConfig.HubCall = MindAttic.SideBar.Mesh.HubUrlFallback.Wrap(
        MindAttic.SideBar.Mesh.HubMeshStore.Over(meshLinks.Manager, () => flowRoster.Roster, options.MeshHub), options.MeshHub.HubMachine,
        () => flowRoster.Roster?.Members.Any(m => options.MeshHub.IsHub(m.Machine) && meshLinks.Manager.Link(m.NodeId) is not null) == true,
        () => flowSettings.TryLoadSettings(out var s) ? s : null, log.Write);
    // M.ORCH-T5166: on the hub, the shared mesh data for the spokes; any other node refuses them.
    var hubStore = meshLinks is null ? null
        : new GatewayHubStore(() => flowRoster.Roster, meshLinks.Manager.Self.NodeId, options.MeshHub, GatewayHubStore.Sql(options.MeshHub, () => flowSettings.TryLoadSettings(out var s) ? s : null,
            () => flowRoster.Roster, () => MindAttic.SideBar.Sessions.OrgStore.LoadOrgs(flowSettings.Db)), log.Write);
    // M.ORCH-T3703: files from members land in the mesh inbox; builds from issuers are staged, checked and handed to node update.
    if (meshLinks is not null) GatewayDeployChannel.Register(meshLinks.Manager.Channels, options.DataDir, options.MeshDeploy, log.Write);
    // M.ORCH-T4512: SQL over the mesh: the host named serves db-tunnel to roster members; other nodes listen on loopback for it.
    await using var dbTunnel = meshLinks is null ? null : GatewayDbTunnel.Start(meshLinks.Manager, options, log.Write);
    // M.ORCH-T4501: while a join code made here is live, joins posted for it to the rendezvous's mailbox are taken and run through the
    // same enrol step as POST /mesh/enrol; each still waits for orchestrator mesh approve.
    // M.ORCH-T5477: every rendezvous listed is asked, since the joiner's first to answer may not be the one this node is with.
    var joinRendezvous = meshLinks is null ? []
        : options.MeshTraversal.RendezvousUris.Select(uri => new MindAttic.SideBar.Mesh.Transport.RendezvousClient(uri, meshLinks.Manager.Self, TimeSpan.FromSeconds(30))).ToList();
    var joinMailboxes = joinRendezvous.Select(client => new MindAttic.SideBar.Mesh.Transport.JoinMailboxIssuer(client,
        MindAttic.SideBar.Mesh.Transport.JoinCodes.DefaultFile, TicketsRunner.RunMeshEnrolAsync, TimeSpan.FromSeconds(3), log.Write)).ToList();
    var services = new GatewayServices
    {
        Options = options,
        // M.ORCH-T983: signing.key as it is now, so replacing it revokes every token, open streams included, without a restart.
        Tokens = new GatewayTokens(() => signingKey.Current),
        OwnerKey = GatewayKeys.LoadOrCreate(options.DataDir, GatewayKeys.OwnerKeyFile),
        // M.ORCH-T934: members' grants and org membership from orchestrator.db (the snapshot the daemon writes), and the audit
        // spool the daemon imports into it.
        Grants = grants,
        Sessions = new MemberAwareSessions(new RegistrySessions(), memberHosts),
        Pipes = new MemberAwarePipeConnector(new NamedPipeConnector(), memberHosts),
        Log = log,
        Audit = new SpoolAudit(options.DataDir, log),
        Broadcast = broadcast,
        Secrets = secrets,
        Watchers = watchers,
        // Hub phase 1 (M.ORCH-T1640): org members' own keys (orchestrator machine invite|revoke), reread as members.json changes.
        MemberKeys = new MemberKeysFile(options.DataDir),
        PeerKeys = new PeerKeysFile(options.DataDir),
        // M.ORCH-T5004: a link with a member's own machine on it has scope member-node, never peer.
        MemberNodes = MemberNodes.Live(flowSettings),
        // M.ORCH-T2589: a new mesh machine pairs at POST /mesh/join (Tailscale whois, then orchestrator mesh admit).
        MeshJoin = new TailscaleMeshJoin(options.DataDir),
        // M.ORCH-T3780: join-code enrolment at POST /mesh/enrol, bound to the certificate this gateway presents.
        MeshEnrol = (step, from, body, ct) => TicketsRunner.RunMeshEnrolAsync(step, from, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(certificate.RawData)), body, ct),
        // M.ORCH-T2693: a peer's poke goes on the daemon's inbox, which relays it to the dashboards.
        // M.ORCH-T3044: a ui poke also has the UI stream's feed read at once.
        MeshPoked = poke =>
        {
            if (poke.What == MeshPokeBus.Ui) meshUiFeed.Hint();
            MeshPokeBus.TrySend(poke);
        },
        MeshUi = meshUi,
        Topics = topics,
        TopicsTaken = MindAttic.SideBar.Mesh.PeerTopics.Publish,
        // M.ORCH-T3355: a peer's repo-pushed event goes on the daemon's inbox, which dedupes it; the daemon's last events are served
        // from its heads file in this folder, for a peer back from offline.
        RepoPushed = (message, eventId) => MeshRepoPushWire.TrySend(message, eventId),
        RepoHeads = () => MeshRepoPushWire.ReadHeads(options.DataDir),
        // M.ORCH-T3360: a signed GitHub push goes on the daemon's inbox, which makes it a github-webhook repo-pushed event and sends it
        // to every peer; the webhook's secret is the Vault's, read again at most once a minute so storing it needs no restart.
        GitHubWebhookSecret = GitHubWebhookSecretReader.Cached(),
        GitHubPushed = message => GitHubPushWebhook.TrySend(message),
        // Hub phase 2 (M.ORCH-T1641): members start and stop their own CLIs (orchestrator start as the host's user, or, phase 2b,
        // a CliHost under the member's own Windows account). Only reachable while the ACL snapshot carries the hub policy.
        Launcher = new OrchestratorLauncher(members),
        SessionAccounts = new MemberAwareAccounts(HostUserAccounts.Instance, memberHosts),
        MirrorProbes = mirrorProbes,
        MeshPaths = meshLinks is null ? null : () => MindAttic.SideBar.Mesh.MeshPaths.Of(meshLinks.Manager.Links,
            MindAttic.SideBar.Term.MeshOverlayChoice.Of(MindAttic.SideBar.Term.MeshOverlayKind.MindAtticTransport)?.Peers()),
        MeshRendezvous = meshLinks is null ? null : () => meshLinks.Rendezvous,
        // M.ORCH-T4117: what this node's links and their channels carried, from the process's one Flow registry.
        // Beside them the peers reached at their gateway address, the Tailscale path (M.ORCH-T4229), from the same registry.
        MeshFlow = meshLinks?.Manager.Flow is { } meshFlow
            ? () => [.. meshFlow.Report(meshLinks.Manager.Links), .. MindAttic.SideBar.Flow.MeshHttpFlow.Report(sample: false)]
            : () => MindAttic.SideBar.Flow.MeshHttpFlow.Report(),
        MeshLink = meshLinks is null ? null : new MeshLinkEndpoint(meshLinks.AcceptWssAsync, options.MeshLinks.KeepAlive, options.MeshLinks.IdleTimeout),
        // M.ORCH-T3798: orchestrator mesh deploy on this machine ships a build over a peer's link at POST /mesh/deploy.
        MeshDeploy = meshLinks is null ? null : GatewayMeshDeploy.For(meshLinks.Manager, options.MeshDeploy),
        // M.ORCH-T5189: and orchestrator mesh send sends a file over it at POST /mesh/send.
        MeshSend = meshLinks is null ? null : GatewayPeerFile.For(meshLinks.Manager, options.MeshDeploy.Files),
        // M.ORCH-T5174: this machine's prompt-log rows go to the hub at POST /mesh/hub/activity.
        HubActivity = meshLinks is null || hubStore is null ? null : GatewayHubActivity.For(hubStore, meshLinks.Manager.Self.NodeId, () => flowRoster.Roster,
            MindAttic.SideBar.Mesh.MeshConfig.HubCall, options.MeshHub),
        // M.ORCH-T5167: and the hub's store operations for a peer's token at POST /mesh/hub/{op}, while Tailscale is kept.
        HubHttp = hubStore is null ? null : new GatewayHubHttp(hubStore, () => flowRoster.Roster, options.MeshHub.MaxRequestKb),
        // M.ORCH-T5603: this machine's processes without a link call the hub's store at POST /mesh/hub-call.
        HubCall = meshLinks is null || hubStore is null ? null : GatewayHubCall.For(hubStore, meshLinks.Manager.Self.NodeId, () => flowRoster.Roster,
            MindAttic.SideBar.Mesh.MeshConfig.HubCall, options.MeshHub),
        // M.ORCH-T3880: this machine's dashboard attaches to a peer's session over that peer's link.
        PeerStream = meshLinks is null ? null : GatewayPeerStream.For(meshLinks.Manager),
        // M.ORCH-T4732: and opens a peer's chat over that peer's link.
        PeerChat = meshLinks is null ? null : GatewayPeerChatStream.For(meshLinks.Manager),
        // M.ORCH-T4084: orchestrator mesh handshake and doctor on this machine ask a peer's gateway health over that peer's link.
        PeerRpc = meshLinks is null ? null : GatewayPeerRpc.For(meshLinks.Manager),
        // M.ORCH-T4243: orchestrator mesh join on this machine asks a peer to admit it over that peer's link.
        PeerJoin = meshLinks is null ? null : GatewayPeerRpc.JoinFor(meshLinks.Manager),
        // M.ORCH-T5480: and this machine's sidebar peeks at a peer's CLI, answers it or replies to it.
        PeerCli = meshLinks is null ? null : GatewayPeerCli.For(meshLinks.Manager),
        // M.ORCH-T4462: and calls a peer's gateway routes over its link.
        PeerHttp = meshLinks is null ? null : GatewayPeerHttp.For(meshLinks.Manager),
    };
    // M.ORCH-T4084: enrolled peers call this node's rpc methods (its health) over their links.
    if (meshLinks is not null)
    {
        var rpcRoster = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
        GatewayPeerRpc.Register(meshLinks.Manager.Channels, () => rpcRoster.Roster, log.Write, services.MeshJoin, services.Throttle,
            (from, why) => GatewayApp.AuditRefusal(services, "", from, why),
            cli: (machine, method, args, cancel) => GatewayPeerCli.AnswerAsync(services, machine, method, args, cancel),
            store: hubStore?.Methods,
            memberCli: (machine, method, args, cancel) => GatewayPeerCli.MemberAsync(services, machine, method, args, cancel));
    }
    // M.ORCH-T3705: enrolled peers attach to this node's sessions over their links' term-stream channels, as the peer they proved.
    if (meshLinks is not null)
    {
        var roster = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
        GatewayTermChannel.Register(meshLinks.Manager.Channels, services, node => roster.Roster?.Member(node)?.Machine, roster.Refuses);
        // M.ORCH-T4735: and to its chats over their links' chat-session channels, through the same rules as /chats/{id}/stream.
        GatewayChatChannel.Register(meshLinks.Manager.Channels, services, node => roster.Roster?.Member(node)?.Machine, roster.Refuses);
        // M.ORCH-T4459: and call the routes a peer key may call over their links' gateway channels, replayed on loopback as that peer.
        GatewayPeerHttp.Register(meshLinks.Manager.Channels, services, node => roster.Roster?.Member(node)?.Machine, roster.Refuses,
            options.ListenAddresses().FirstOrDefault(System.Net.IPAddress.IsLoopback) ?? System.Net.IPAddress.Loopback, options.Port, pin);
    }

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
    builder.WebHost.ConfigureKestrel(k =>
    {
        k.AddServerHeader = false;
        k.Limits.MaxConcurrentConnections = 256;
        // A mesh node binds each of its overlays' addresses (M.ORCH-T2559, M.ORCH-T3388): the local dashboard and CLIs still reach
        // it on loopback, and no other network does.
        foreach (var address in options.ListenAddresses())
            k.Listen(address, options.Port, listen => listen.UseHttps(certificate));
    });
    var app = GatewayApp.Build(builder, services);
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        using var self = Process.GetCurrentProcess();
        TermGateway.WriteStatus(new TermGatewayStatus
        {
            Pid = Environment.ProcessId, ProcessStartUtc = self.StartTime.ToUniversalTime(), Bind = options.Bind, Port = options.Port,
            CertSha256 = pin, Config = options.Config, Version = GatewayApp.Version, Exe = Environment.ProcessPath ?? "",
            Managed = Environment.GetEnvironmentVariable(TermGateway.ManagedVariable) == "1",
        }, options.DataDir);
        // Whatever a previous run left: nobody is attached yet.
        watchers.Reset();
        log.Write($"gateway {GatewayApp.Version} listening on https://{options.Bind}:{options.Port} for {options.Owner}, certificate " +
                  $"{(options.UsesDevCert ? "self-signed dev" : "configured")} SHA-256 {pin}, Tailscale {(MeshOverlayChoice.ForbidTailscale ? "forbidden" : "allowed")}");
    });
    // The daemon restarts this gateway; this gateway asks for a daemon that is gone, so with no frontend open one still comes back
    // (M.ORCH-T4999). Only the gateway the daemon started: node run restarts its own daemon.
    if (Environment.GetEnvironmentVariable(TermGateway.ManagedVariable) == "1")
        _ = Task.Run(() => new MindAttic.SideBar.Setup.DaemonWatch(log.Write).RunAsync(app.Lifetime.ApplicationStopping));
    var feeding = meshUiFeed.RunAsync(app.Lifetime.ApplicationStopping);
    services.Consents.Changed += () => MindAttic.SideBar.Status.ChangeBus.Say(MindAttic.SideBar.Mesh.PeerTopics.Consents);
    var topicsFed = MindAttic.SideBar.Status.StatusStreamClient.RunAsync((MindAttic.SideBar.Status.StatusEnvelope e) => topics.Take(e), _ => { }, app.Lifetime.ApplicationStopping);
    var joining = Task.WhenAll(joinMailboxes.Select(m => m.RunAsync(app.Lifetime.ApplicationStopping)));
    // M.ORCH-T5183: and a joiner on this network, with no rendezvous, reaches the same enrol step at a join listener on the mesh QUIC
    // port that is there only while a code is live; its wrong tries count with /mesh/enrol's.
    var joiningLan = Task.CompletedTask;
    if (meshLinks is not null && options.MeshLanDiscovery && MindAttic.SideBar.Mesh.Transport.QuicPlatform.Available
        && MindAttic.SideBar.Mesh.Transport.QuicPeerLink.IsSupported)
        joiningLan = new MindAttic.SideBar.Mesh.Transport.LanJoinIssuer(meshLinks.Manager.Self.Certificate,
            new(options.MeshLinks.QuicPort, options.MeshTraversal.LanAnnounce, TimeSpan.FromSeconds(3), options.MeshLinks.Handshake, options.MeshLinks.IdleTimeout),
            MindAttic.SideBar.Mesh.Transport.JoinCodes.DefaultFile, TicketsRunner.RunMeshEnrolAsync,
            from => services.Throttle.TryBegin(from, out var attempt) ? () => services.Throttle.Succeeded(from, attempt) : null,
            log.Write).RunAsync(app.Lifetime.ApplicationStopping);
    await app.RunAsync().ConfigureAwait(false);
    await Task.WhenAny(Task.WhenAll(feeding, joining, joiningLan, topicsFed), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
    foreach (var client in joinRendezvous) client.Dispose();
    uiSync?.Dispose();
    if (meshLinks is not null) await meshLinks.DisposeAsync().ConfigureAwait(false);
    watchers.Reset();
    watchers.Drain(TimeSpan.FromSeconds(1));
    // A reset whose first send missed is retried off this thread: wait for it (bounded) before exiting (M.ORCH-T1017).
    TermBus.WaitForRetries();
    TermGateway.DeleteStatus(options.DataDir);
    log.Write("gateway stopped");
    return 0;
}
catch (Exception ex)
{
    log.Error(ex, "the gateway failed; exiting");
    Console.Error.WriteLine($"Gateway failed: {ex.Message}");
    return 1;
}
