using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>What <c>POST /mesh/deploy</c> takes: the node to ship to (its machine name), the core app, the commit and vN of the
/// build, the folder on this machine that holds it, and the runtime identifier that build is for (null: this machine's, M.ORCH-T4752).</summary>
internal sealed record MeshDeployRequest(
    [property: JsonPropertyName("node")] string? Node,
    [property: JsonPropertyName("app")] string? App,
    [property: JsonPropertyName("commit")] string? Commit,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("folder")] string? Folder,
    [property: JsonPropertyName("rid")] string? Rid = null);

/// <summary>What <c>POST /mesh/deploy</c> answers: a <see cref="DeployResult"/>. <c>overLink</c> false with
/// <see cref="GatewayMeshDeploy.NoLink"/> as the reason means nothing was shipped, and the caller takes its other path. <c>rid</c> is the
/// runtime identifier the node said it runs.</summary>
internal sealed record MeshDeployResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("exit")] int Exit,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("overLink")] bool OverLink,
    [property: JsonPropertyName("rid")] string? Rid = null);

/// <summary>
/// <c>orchestrator mesh deploy</c>'s way to this node's link manager (M.ORCH-T3798, docs/electron/mesh-transport.md section 9):
/// the node is resolved to its roster NodeId, and the build in the folder goes over that peer's link on the deploy channel
/// (<see cref="DeployChannel.ShipOrFallbackAsync"/>). With no roster member of that name, no link to it, or a peer that
/// refuses the channel, the answer is <see cref="NoLink"/> and nothing was sent.
/// </summary>
internal static class GatewayMeshDeploy
{
    public const string Route = "/mesh/deploy";

    public const string NoLink = "no link";

    private static readonly Regex Sha = new("^[0-9A-Fa-f]{7,40}$");

    /// <summary>The route's handler on a node enrolled in the mesh, over <paramref name="manager"/>'s links and the roster it keeps.</summary>
    public static Func<MeshDeployRequest, CancellationToken, Task<DeployResult>> For(PeerConnectionManager manager, DeployOptions options)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager.Channels, manager.Link, () => roster.Roster, options);
    }

    public static Func<MeshDeployRequest, CancellationToken, Task<DeployResult>> For(ChannelRegistry channels, Func<string, IPeerLink?> link,
        Func<RosterBody?> roster, DeployOptions options) => async (request, cancel) =>
    {
        var none = new DeployResult(false, 0, NoLink, OverLink: false);
        var member = roster()?.Members.FirstOrDefault(m => string.Equals(m.Machine, request.Node, StringComparison.OrdinalIgnoreCase));
        // A member's own machine takes no deploy (M.ORCH-T5007), and overLink keeps the caller from trying SSH instead.
        if (member?.Keeper is { } keeper) return new DeployResult(false, 0, $"it is {keeper}'s own machine, waiting for its keeper to update it");
        if (member is null || link(member.NodeId) is not { } peer) return none;
        var manifest = await Task.Run(() => DeployChannel.Manifest(request.Folder!, request.App!, request.Commit!, request.Version, request.Rid), cancel).ConfigureAwait(false);
        return await DeployChannel.ShipOrFallbackAsync(channels, peer, request.Folder!, manifest, options, _ => Task.FromResult(none), cancel).ConfigureAwait(false);
    };

    /// <summary>Why <paramref name="request"/> can't be shipped, or null.</summary>
    public static string? Malformed(MeshDeployRequest? request)
    {
        if (request?.Node is not { Length: > 0 and <= 64 } node || !node.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return "node isn't a machine name";
        if (request.App is not { } app || !MeshBuildReport.IsCoreApp(app)) return "app isn't a core app";
        if (request.Commit is not { } commit || !Sha.IsMatch(commit)) return "commit isn't a commit hash";
        if (request.Version < 0) return "version is negative";
        if (request.Rid is { } rid && !DeployChannel.IsRid(rid)) return "rid isn't a runtime identifier";
        if (request.Folder is not { Length: > 0 } folder || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) return "folder isn't a build folder on this machine";
        return null;
    }
}
