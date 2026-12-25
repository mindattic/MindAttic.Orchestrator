using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// One read of the shared mesh database for the dashboard (M.ORCH-T4030, moved from WPF's ReadMesh): this machine's key, every
/// <c>mesh_logins</c> row, the members, the peers' heartbeats, the paired gateways' session lists, the members' own names, the
/// machines' stats and resources, whether this node's own heartbeat is late, when it was read, and the settings the sidebar and
/// the mirrored tabs follow; with every node's roster readings (<see cref="Accounts"/>, M.ORCH-T2877) and the shared schema's
/// lag behind this build (<see cref="SchemaBehind"/>).
/// </summary>
public sealed record MeshDashboardRead(string Machine, IReadOnlyList<MeshLogins.Row> Rows, IReadOnlyList<string> Members,
    IReadOnlyList<MeshPeers.Peer> Peers, IReadOnlyList<WallSource> Sources, IReadOnlyDictionary<string, string?> DisplayNames,
    IReadOnlyList<MeshStats.Row> Stats, int StaleSeconds, bool SelfLate, DateTime ReadUtc, int MirrorStaleSeconds, bool MirrorTabs,
    int MirrorRetrySeconds, IReadOnlyList<MeshResources.Row> Resources, string NodeColours)
{
    /// <summary>Every node's account readings, so a login's bars show the newest reading any node has.</summary>
    public IReadOnlyList<AccountRow> Accounts { get; init; } = [];

    /// <summary>The menu bar's notice while the shared schema is behind this build; null when it isn't.</summary>
    public string? SchemaBehind { get; init; }

    /// <summary>This read as <see cref="SidebarModel.Read"/> lays it out, this machine named <paramref name="hereName"/>.</summary>
    public SidebarRead Sidebar(string hereName) =>
        new(Machine, hereName, Members, Rows, Peers, Sources, DisplayNames, SelfLate, NodeColours);

    /// <summary>Reads the mesh at <paramref name="config"/> with <paramref name="settings"/>' timeouts. First publishes
    /// <paramref name="usage"/> (this machine's logins as its dashboard shows them, M.ORCH-T2814) and <paramref name="local"/> (this
    /// machine's own roster, never a merged one), when given. Throws <see cref="Microsoft.Data.SqlClient.SqlException"/> or
    /// <see cref="InvalidOperationException"/> when the shared database can't be reached, and on a spoke
    /// <see cref="MeshStoreException"/> when the hub can't answer.</summary>
    public static MeshDashboardRead Read(MeshConfig config, OrchestratorSettings settings, IReadOnlyList<AccountRow>? local = null,
        IReadOnlyList<MeshLogins.LocalUsage>? usage = null)
    {
        // On a spoke no SQL open notes the schema's version, which SchemaBehind below reads.
        if (config.Store(settings) is HubMeshStore hub) MeshSchema.EnsureHub(hub, config.ConnectionString);
        var logins = MeshLogins.For(settings, config)!;
        if (usage is { Count: > 0 }) logins.PublishUsage(usage);
        var rows = logins.Read();
        var mesh = MeshMembers.For(settings, config)!;
        var members = mesh.List().Select(m => m with { LastSeen = DateTime.SpecifyKind(m.LastSeen, DateTimeKind.Utc) }).ToList();
        var now = DateTime.SpecifyKind(mesh.DbNow(), DateTimeKind.Utc);
        var peers = MeshPeers.Build(config.Machine, members, [], now, settings.MeshPeerStaleSeconds, 0, null).Peers;
        var stats = MeshStats.For(settings, config)!.Read();
        var resources = MeshResources.For(settings, config)!.Read();
        var accounts = MeshAccounts.For(settings, config)!;
        if (local is not null) accounts.Publish(local);
        return new(config.Machine, rows, [.. members.Select(m => m.Machine)], peers, ReadPeerGateways(settings),
            members.ToDictionary(m => m.Machine, m => m.DisplayName, StringComparer.OrdinalIgnoreCase), stats, settings.MeshPeerStaleSeconds,
            MeshPeers.SelfLate(config.Machine, members, now, settings.MeshPeerStaleSeconds), DateTime.UtcNow, settings.MeshMirrorStaleSeconds,
            settings.MeshMirrorPeerTabs, settings.MeshMirrorRetrySeconds, resources, settings.MeshNodeColours)
        {
            Accounts = [.. accounts.Read().Select(r => r.Reading)],
            SchemaBehind = MeshSchema.Behind(config.ConnectionString),
        };
    }

    /// <summary>Every paired peer gateway's session list (M.ORCH-T2613), asked all at once within the mesh's connect timeout; one
    /// that doesn't answer is offline with why.</summary>
    public static IReadOnlyList<WallSource> ReadPeerGateways(OrchestratorSettings settings)
    {
        var remotes = settings.Gateway.Remotes.Where(r => GatewayRemotes.IsValidName(r.Name)).ToList();
        if (remotes.Count == 0) return [];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, settings.MeshConnectTimeoutSeconds)));
        return Task.WhenAll(remotes.Select(r => ReadPeerGatewayAsync(r, cts.Token))).GetAwaiter().GetResult();
    }

    private static async Task<WallSource> ReadPeerGatewayAsync(GatewayRemote remote, CancellationToken ct)
    {
        try
        {
            using var client = new GatewayClient(remote);
            var listing = await client.ListAsync(ct).ConfigureAwait(false);
            return listing.Online
                ? new(remote.Name, remote.Who, true, null, [.. listing.Sessions.Select(s => TeamWall.FromRemote(remote, s))])
                : new(remote.Name, remote.Who, false, listing.Problem, []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(remote.Name, remote.Who, false, ex.Message.Split('\n')[0].Trim(), []);
        }
    }
}
