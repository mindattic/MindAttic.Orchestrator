using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.Chats;

/// <summary>
/// Opens a chat in ChatHost from a process with no standing link to it, the daemon (M.ORCH-T4858): one local connection
/// (<see cref="ChatHostSocket"/>, the token in ChatHost's data folder) says <c>session.hello</c>, calls <c>chat.create</c> and sends
/// the first prompt with <c>chat.send</c>, then closes. ChatHost fetches the login's launch from UiHost itself, as for any chat. Throws
/// when ChatHost isn't running or refuses, so a dispatch falls back to a terminal.
/// </summary>
public static class ChatHostDirect
{
    public const string ClientName = "MindAttic.Orchestrator.Daemon";

    /// <summary>The longest the whole exchange may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Opens <paramref name="request"/>'s chat and sends its prompt; answers the chat's id.</summary>
    public static async Task<string> OpenAsync(ChatOpenRequest request, IChatHostConnector? connector = null, CancellationToken cancel = default)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        within.CancelAfter(Timeout);
        var (channel, token) = await (connector ?? new ChatHostSocket()).ConnectAsync(within.Token).ConfigureAwait(false);
        await using (channel)
        {
            var next = 0;
            async Task<JsonNode?> Call(string method, JsonObject parameters)
            {
                var id = ++next;
                await channel.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString(),
                    within.Token).ConfigureAwait(false);
                while (true)
                {
                    var text = await channel.ReceiveAsync(within.Token).ConfigureAwait(false)
                        ?? throw new InvalidOperationException($"ChatHost closed the connection during {method}.");
                    if (JsonNode.Parse(text) is not JsonObject reply || reply["id"] is not JsonValue v || !v.TryGetValue<int>(out var got) || got != id)
                        continue;
                    if (reply["error"] is JsonObject error)
                        throw new InvalidOperationException($"ChatHost refused {method}: {error["message"]?.GetValue<string>() ?? "no reason given"}");
                    return reply["result"];
                }
            }
            await Call("session.hello", new JsonObject
            {
                ["token"] = token,
                ["protocolVersion"] = 1,
                ["client"] = ClientName,
                ["role"] = "daemon",
            }).ConfigureAwait(false);
            var create = new JsonObject { ["login"] = request.Login, ["cwd"] = request.Cwd };
            if (request.Model is not null) create["model"] = request.Model;
            if (request.Resume is not null) create["resume"] = request.Resume;
            if (!string.IsNullOrWhiteSpace(request.Title)) create["title"] = request.Title.Trim();
            if (request.AgentId is not null) create["agentId"] = request.AgentId;
            var chatId = (await Call("chat.create", create).ConfigureAwait(false))?["chatId"]?.GetValue<string>()
                ?? throw new InvalidOperationException("ChatHost opened no chat.");
            if (!string.IsNullOrWhiteSpace(request.Prompt))
                await Call("chat.send", new JsonObject { ["chatId"] = chatId, ["text"] = request.Prompt }).ConfigureAwait(false);
            return chatId;
        }
    }
}
