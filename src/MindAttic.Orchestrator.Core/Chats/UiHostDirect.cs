using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Chats;

/// <summary>
/// One call to UiHost from a process with no standing link, the CLI (M.ORCH-T4878): its socket found as the frontends find it
/// (<see cref="ChatHostSocket.UiHost"/>), <c>session.hello</c> as role <c>cli</c>, the call, then closed. For what the old WPF
/// dashboard took down its single-instance pipe, which no new frontend has, such as <c>orchestrator quickload-all</c>.
/// </summary>
public static class UiHostDirect
{
    /// <summary>Calls <paramref name="method"/> with <paramref name="parameters"/> and answers its result; throws when UiHost
    /// isn't running, can't be reached or refuses.</summary>
    public static Task<JsonNode?> CallAsync(string method, JsonObject parameters, IChatHostConnector? connector = null,
        CancellationToken cancel = default) =>
        ChatHostDirect.RunAsync(call => call(method, parameters), connector ?? ChatHostSocket.UiHost(), "UiHost", "cli", cancel);
}
