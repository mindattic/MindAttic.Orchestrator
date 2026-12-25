using System.Text.Json.Serialization;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>What <c>POST /mesh/send</c> takes: the machine to send to and the full path of the file on this one.</summary>
internal sealed record MeshSendRequest(
    [property: JsonPropertyName("machine")] string? Machine,
    [property: JsonPropertyName("file")] string? File);

/// <summary>What <c>POST /mesh/send</c> answers once the file was offered to the peer: whether it kept it, why not, and the chunk the
/// transfer resumed at.</summary>
internal sealed record MeshSendResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("resumedFrom")] long ResumedFrom);

/// <summary>
/// <c>orchestrator mesh send</c>'s way to this node's link manager (M.ORCH-T5189, docs/electron/mesh-transport.md section 9): the
/// machine is resolved to its roster NodeId and the file goes over that peer's link on the file-transfer channel, under its own name,
/// into the peer's <c>mesh-inbox</c>, where <c>orchestrator mesh collect</c> takes it from.
/// </summary>
internal static class GatewayPeerFile
{
    public const string Route = "/mesh/send";

    /// <summary>The route's sender on a node enrolled in the mesh: whether the roster names the machine, and how the transfer went.</summary>
    public static Func<MeshSendRequest, CancellationToken, Task<(bool Known, FileTransferResult? Result)>> For(PeerConnectionManager manager, FileTransferOptions options)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager.Channels, manager.Link, () => roster.Roster, options);
    }

    public static Func<MeshSendRequest, CancellationToken, Task<(bool Known, FileTransferResult? Result)>> For(ChannelRegistry channels, Func<string, IPeerLink?> link,
        Func<RosterBody?> roster, FileTransferOptions options) => async (request, cancel) =>
    {
        var body = roster();
        var now = DateTimeOffset.UtcNow;
        var nodes = body?.Members.Where(m => string.Equals(m.Machine, request.Machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)).ToList();
        if (nodes is not { Count: > 0 }) return (false, null);
        var peer = nodes.Select(m => link(m.NodeId)).FirstOrDefault(l => l is not null) ?? throw new NoPeerLinkException(request.Machine!);
        string sha256;
        try { sha256 = await Task.Run(() => FileTransfer.Hash(request.File!), cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new UnreadableFileException(ex.Message); }
        await using var channel = await channels.OpenAsync(peer, ChannelKinds.FileTransfer, cancel: cancel).ConfigureAwait(false);
        return (true, await FileTransfer.SendAsync(channel, request.File!, Path.GetFileName(request.File!), sha256, options, cancel: cancel).ConfigureAwait(false));
    };

    /// <summary>Why <paramref name="request"/> can't be sent, or null.</summary>
    public static string? Malformed(MeshSendRequest? request)
    {
        if (request?.Machine is not { Length: > 0 and <= 64 } machine || !machine.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return "machine isn't a machine name";
        if (request.File is not { Length: > 0 } file || !Path.IsPathFullyQualified(file) || !File.Exists(file)) return "file isn't the full path of a file on this machine";
        return null;
    }

    /// <summary>Sends the file and answers how it went: 404 with a reason for a machine the roster doesn't name, 502 when the
    /// file never reached the peer. The caller has already checked who may.</summary>
    public static async Task<IResult> ServeAsync(GatewayServices g, MeshSendRequest? request, CancellationToken cancel)
    {
        if (g.MeshSend is not { } send) return Results.NotFound();
        if (Malformed(request) is { } bad) return Results.Text(bad, statusCode: StatusCodes.Status400BadRequest);
        var name = Path.GetFileName(request!.File);
        try
        {
            var (known, result) = await send(request, cancel).ConfigureAwait(false);
            if (!known || result is null) return Results.Text($"the mesh roster names no machine {request.Machine}", statusCode: StatusCodes.Status404NotFound);
            g.Log.Write($"mesh send of {name} to {request.Machine}: {(result.Ok ? "kept" : result.Reason)}");
            return Results.Json(new MeshSendResponse(result.Ok, result.Reason, result.ResumedFrom));
        }
        catch (UnreadableFileException ex) { return Results.Text("the file can't be read: " + ex.Message, statusCode: StatusCodes.Status400BadRequest); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return Results.Empty; }
        catch (Exception ex) when (ex is NoPeerLinkException or IOException or InvalidDataException or OperationCanceledException)
        {
            // A cancel that isn't the caller's is a transfer that waited MeshFileStallSeconds on the peer.
            var why = ex is OperationCanceledException ? $"{request.Machine} stopped answering; sending it again resumes" : ex.Message;
            g.Log.Write($"mesh send of {name} to {request.Machine}: {why}");
            return Results.Text(why, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>The file to send couldn't be read here, so nothing went to the peer.</summary>
    private sealed class UnreadableFileException(string reason) : Exception(reason);
}
