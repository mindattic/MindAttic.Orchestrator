using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace MindAttic.SideBar.Sessions;

/// <summary>How <see cref="GatewayClient.SendFileAsync"/> went: the peer kept the file; it (or this machine's disk) wouldn't let this
/// one file go; the roster names no such machine; or the peer couldn't be reached, so no other file would get there either.</summary>
public enum MeshSendOutcome { Sent, FileFailed, UnknownMachine, Unreachable }

public sealed partial class GatewayClient
{
    /// <summary>
    /// <c>POST /mesh/send</c> on this machine's own gateway (M.ORCH-T5189): sends <paramref name="file"/> to <paramref name="machine"/>
    /// over its mesh link, into its mesh inbox. Why it didn't arrive comes with every outcome but <see cref="MeshSendOutcome.Sent"/>.
    /// Never throws, unless <paramref name="ct"/> is cancelled.
    /// </summary>
    public async Task<(MeshSendOutcome Outcome, string? Why)> SendFileAsync(string machine, string file, TimeSpan timeout, CancellationToken ct)
    {
        const string route = "/mesh/send";
        if (BaseUrl is null) return (MeshSendOutcome.Unreachable, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (MeshSendOutcome.Unreachable, "couldn't get a token from this machine's gateway: " + (mintProblem ?? "no owner key here"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + route) { Content = JsonContent.Create(new { machine, file }) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            return SendFileAnswer(response.StatusCode, text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (MeshSendOutcome.Unreachable, $"not finished within {timeout.TotalMinutes:0.#} minutes; sending it again resumes");
        }
        catch (HttpRequestException ex) { return (MeshSendOutcome.Unreachable, "this machine's gateway can't be reached: " + Describe(ex)); }
    }

    /// <summary>What the route's answer means.</summary>
    internal static (MeshSendOutcome Outcome, string? Why) SendFileAnswer(HttpStatusCode status, string text)
    {
        switch (status)
        {
            case HttpStatusCode.OK:
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.GetProperty("ok").GetBoolean()) return (MeshSendOutcome.Sent, null);
                    return (MeshSendOutcome.FileFailed, doc.RootElement.TryGetProperty("reason", out var reason) && reason.GetString() is { } why ? why : "the peer didn't keep it");
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
                return (MeshSendOutcome.Unreachable, "this machine's gateway answered without a result");
            // The route's own 404 says why; one with no body is a gateway without the route or its links.
            case HttpStatusCode.NotFound when text.Length > 0: return (MeshSendOutcome.UnknownMachine, text);
            case HttpStatusCode.NotFound: return (MeshSendOutcome.Unreachable, "this machine's gateway has no /mesh/send (it is older than this CLI, or this node isn't enrolled in the mesh)");
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden: return (MeshSendOutcome.Unreachable, "this machine's gateway didn't accept its owner key");
            case HttpStatusCode.BadRequest: return (MeshSendOutcome.FileFailed, text);
            default: return (MeshSendOutcome.Unreachable, text.Length > 0 ? text : $"this machine's gateway answered {(int)status}");
        }
    }
}
