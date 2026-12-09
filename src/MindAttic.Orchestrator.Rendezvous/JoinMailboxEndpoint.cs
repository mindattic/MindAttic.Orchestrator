using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Rendezvous;

/// <summary>The issuer's answer to a letter: its id, the status and the body (base64).</summary>
internal sealed record JoinAnswerRequest(string? Id, int Status, string? Body);

/// <summary>
/// The join mailbox's routes (M.ORCH-T4493, docs/electron/mesh-transport.md section 4), the only ones on the rendezvous's port that
/// take a caller with no client certificate:
/// <list type="bullet">
/// <item><c>POST /join/{handle}</c> and <c>POST /join/{handle}/collect</c>: the joiner's <c>/mesh/enrol</c> and
/// <c>/mesh/enrol/collect</c> bodies, held opaque. The request waits up to the signal wait for the issuer's answer and gives back
/// its status and body; 504 when it hasn't answered yet (post the same body again), 429 when the source is over its attempts, 413
/// for an empty or oversize body, 503 when the mailbox is full.</item>
/// <item><c>GET /join/pending?handle=</c> and <c>POST /join/{handle}/answer</c>: the issuer, over mutual TLS, takes the letters
/// waiting on its code's handle and answers each with <see cref="JoinAnswerRequest"/>.</item>
/// </list>
/// Only the handle, the source address or NodeId and the outcome are logged, never a body.
/// </summary>
internal static class JoinMailboxEndpoint
{
    public static void MapJoinMailbox(this WebApplication app, JoinMailbox mailbox, TimeSpan wait, Func<HttpContext, (string MeshId, string NodeId)?> caller)
    {
        var log = app.Logger;

        async Task<IResult> Post(HttpContext http, string handle, JoinStep step)
        {
            var source = http.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : "?";
            if (await ReadCapped(http, mailbox.MaxBody) is not { } body)
            {
                log.LogInformation("join {Handle} {Step} from {Source}: too large", Safe(handle), step, source);
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            var (outcome, letter) = mailbox.Post(handle, step, body, source);
            if (letter is null)
            {
                log.LogInformation("join {Handle} {Step} from {Source}: {Outcome}", Safe(handle), step, source, outcome);
                return outcome switch
                {
                    JoinPost.BadHandle => Results.NotFound(),
                    JoinPost.TooLarge => Results.StatusCode(StatusCodes.Status413PayloadTooLarge),
                    JoinPost.Throttled => Results.StatusCode(StatusCodes.Status429TooManyRequests),
                    _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
                };
            }
            var reply = await letter.WaitAsync(wait, http.RequestAborted);
            log.LogInformation("join {Handle} {Step} from {Source}: {Outcome}", handle, step, source, reply is null ? "waiting" : $"answered {reply.Status}");
            if (reply is null) return Results.Json(new { error = "the issuer hasn't answered yet" }, statusCode: StatusCodes.Status504GatewayTimeout);
            http.Response.StatusCode = reply.Status;
            http.Response.ContentType = "application/json";
            await http.Response.Body.WriteAsync(reply.Body, http.RequestAborted);
            return Results.Empty;
        }

        app.MapPost("/join/{handle}", (HttpContext http, string handle) => Post(http, handle, JoinStep.Submit));
        app.MapPost("/join/{handle}/collect", (HttpContext http, string handle) => Post(http, handle, JoinStep.Collect));

        app.MapGet("/join/pending", (HttpContext http, string? handle) =>
        {
            if (caller(http) is not { } me) return Results.Unauthorized();
            if (mailbox.Pending(me.MeshId, handle ?? "") is not { } letters) return Results.NotFound();
            if (letters.Count > 0) log.LogInformation("join {Handle}: {Count} letter(s) taken by {NodeId}", handle, letters.Count, me.NodeId);
            return Results.Ok(letters);
        });

        app.MapPost("/join/{handle}/answer", (HttpContext http, string handle, JoinAnswerRequest answer) =>
        {
            if (caller(http) is not { } me) return Results.Unauthorized();
            if (answer.Id is not { Length: > 0 and <= 64 } id || answer.Status is < 200 or > 499 || Body(answer.Body, mailbox.MaxBody) is not { } body)
                return Results.BadRequest();
            var ok = mailbox.Answer(me.MeshId, handle, id, new JoinReply(answer.Status, body));
            log.LogInformation("join {Handle}: answered {Status} by {NodeId}: {Outcome}", Safe(handle), answer.Status, me.NodeId, ok ? "delivered" : "no such letter");
            return ok ? Results.Ok() : Results.NotFound();
        });
    }

    /// <summary>The handle as it may be logged: itself when it is one, else a mark that it wasn't.</summary>
    private static string Safe(string handle) => JoinMailbox.IsHandle(handle) ? handle : "(not a handle)";

    private static byte[]? Body(string? base64, int max)
    {
        if (base64 is null || base64.Length > max * 4 / 3 + 4) return null;
        try { return Convert.FromBase64String(base64); }
        catch (FormatException) { return null; }
    }

    private static async Task<byte[]?> ReadCapped(HttpContext http, int max)
    {
        if (http.Request.ContentLength > max) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
