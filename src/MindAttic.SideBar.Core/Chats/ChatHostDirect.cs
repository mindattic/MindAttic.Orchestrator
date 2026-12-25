using System.Text.Json.Nodes;
using MindAttic.SideBar.Ui.Dashboard;

namespace MindAttic.SideBar.Chats;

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
    public static Task<string> OpenAsync(ChatOpenRequest request, IChatHostConnector? connector = null, CancellationToken cancel = default) =>
        RunAsync(async call =>
        {
            var create = new JsonObject { ["login"] = request.Login, ["cwd"] = request.Cwd };
            if (request.Model is not null) create["model"] = request.Model;
            if (request.Resume is not null) create["resume"] = request.Resume;
            if (!string.IsNullOrWhiteSpace(request.Title)) create["title"] = request.Title.Trim();
            if (request.AgentId is not null) create["agentId"] = request.AgentId;
            if (request.Provider is not null) create["provider"] = request.Provider;
            if (request.Elevated) create["elevated"] = true;
            if (request.PermissionMode is not null) create["permissionMode"] = request.PermissionMode;
            var chatId = (await call("chat.create", create).ConfigureAwait(false))?["chatId"]?.GetValue<string>()
                ?? throw new InvalidOperationException("ChatHost opened no chat.");
            if (!string.IsNullOrWhiteSpace(request.Prompt))
                await call("chat.send", new JsonObject { ["chatId"] = chatId, ["text"] = request.Prompt }).ConfigureAwait(false);
            return chatId;
        }, connector, cancel);

    /// <summary>Sends <paramref name="text"/> to open chat <paramref name="chatId"/> as a message (M.ORCH-T4863): ChatHost holds it
    /// while a turn runs, as for one typed on the page.</summary>
    public static Task SendAsync(string chatId, string text, IChatHostConnector? connector = null, CancellationToken cancel = default) =>
        RunAsync(async call =>
        {
            await call("chat.send", new JsonObject { ["chatId"] = chatId, ["text"] = text }).ConfigureAwait(false);
            return true;
        }, connector, cancel);

    /// <summary>Closes open chat <paramref name="chatId"/> (M.ORCH-T4894): its claude.exe ends and the index marks it closed.</summary>
    public static Task CloseAsync(string chatId, IChatHostConnector? connector = null, CancellationToken cancel = default) =>
        RunAsync(async call =>
        {
            await call("chat.close", new JsonObject { ["chatId"] = chatId }).ConfigureAwait(false);
            return true;
        }, connector, cancel);

    /// <summary>One connection: hello, then <paramref name="work"/>'s calls, then closed.</summary>
    private static Task<T> RunAsync<T>(Func<Func<string, JsonObject, Task<JsonNode?>>, Task<T>> work, IChatHostConnector? connector,
        CancellationToken cancel) => RunAsync(work, connector ?? new ChatHostSocket(), "ChatHost", "daemon", cancel);

    /// <summary>One connection to <paramref name="peer"/> through <paramref name="connector"/>: hello as <paramref name="role"/>,
    /// then <paramref name="work"/>'s calls, then closed; UiHost's too (<see cref="UiHostDirect"/>).</summary>
    internal static async Task<T> RunAsync<T>(Func<Func<string, JsonObject, Task<JsonNode?>>, Task<T>> work, IChatHostConnector connector,
        string peer, string role, CancellationToken cancel, TimeSpan? timeout = null)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        within.CancelAfter(timeout ?? Timeout);
        var (channel, token) = await connector.ConnectAsync(within.Token).ConfigureAwait(false);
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
                        ?? throw new InvalidOperationException($"{peer} closed the connection during {method}.");
                    if (JsonNode.Parse(text) is not JsonObject reply || reply["id"] is not JsonValue v || !v.TryGetValue<int>(out var got) || got != id)
                        continue;
                    if (reply["error"] is JsonObject error)
                        throw new InvalidOperationException($"{peer} refused {method}: {error["message"]?.GetValue<string>() ?? "no reason given"}");
                    return reply["result"];
                }
            }
            await Call("session.hello", new JsonObject
            {
                ["token"] = token,
                ["protocolVersion"] = 1,
                ["client"] = ClientName,
                ["role"] = role,
                // The kit's NodeHost refuses a hello without a capabilities list (closes 4400); none is needed for one call.
                ["capabilities"] = new JsonArray(),
            }).ConfigureAwait(false);
            return await work(Call).ConfigureAwait(false);
        }
    }
}
