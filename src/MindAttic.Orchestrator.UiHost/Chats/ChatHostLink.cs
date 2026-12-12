using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Chats;

namespace MindAttic.Orchestrator.UiHost.Chats;

/// <summary>How <see cref="ChatHostLink"/> paces itself, from <see cref="OrchestratorSettings.ChatHostReconnectMinMs"/>,
/// <see cref="OrchestratorSettings.ChatHostReconnectMaxMs"/> and <see cref="OrchestratorSettings.ChatHostListPollSeconds"/>.</summary>
public sealed record ChatHostLinkOptions(TimeSpan ReconnectMin, TimeSpan ReconnectMax, TimeSpan ListPoll)
{
    public static ChatHostLinkOptions From(OrchestratorSettings settings)
    {
        var min = Math.Clamp(settings.ChatHostReconnectMinMs, 50, 60000);
        return new(TimeSpan.FromMilliseconds(min), TimeSpan.FromMilliseconds(Math.Max(min, Math.Clamp(settings.ChatHostReconnectMaxMs, 100, 300000))),
            TimeSpan.FromSeconds(Math.Clamp(settings.ChatHostListPollSeconds, 1, 600)));
    }
}

/// <summary>
/// UiHost's link to ChatHost (M.ORCH-T3663, docs/electron/protocol.md section 7): says <c>session.hello</c> as role uihost with
/// the events capability, hands every <c>chat.list</c> to <see cref="ChatsModel.Listed"/> and subscribes to each chat it names,
/// turns each <c>event.chat.event</c> into <see cref="ChatsModel.Touched"/> and one coalesced re-list, lists again every
/// <see cref="ChatHostLinkOptions.ListPoll"/>, and on a close or failure calls <see cref="ChatsModel.Lost"/> and reconnects,
/// waiting <see cref="ChatHostLinkOptions.ReconnectMin"/> and doubling up to <see cref="ChatHostLinkOptions.ReconnectMax"/>;
/// before each wait it calls <paramref name="ensureChatHost"/> (<see cref="ChatHostStarter.EnsureRunning"/>), which starts ChatHost
/// again when none is running (M.ORCH-T4722).
/// </summary>
public sealed class ChatHostLink(IChatHostConnector connector, ChatsModel chats, Func<ChatHostLinkOptions> options, ILogger<ChatHostLink> log,
    Action? ensureChatHost = null)
    : BackgroundService
{
    public const int ProtocolVersion = 1;
    public const string ClientName = "MindAttic.Orchestrator.UiHost";
    private const string ChatEventMethod = "event.chat.event";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private volatile Connection? current;

    /// <summary>Sends <paramref name="text"/> to the chat as <c>chat.send</c>; answers its message id.</summary>
    /// <exception cref="InvalidOperationException">ChatHost isn't connected.</exception>
    public async Task<string> SendAsync(string chatId, string text, CancellationToken cancel = default)
    {
        var connection = current ?? throw new InvalidOperationException("ChatHost isn't connected.");
        var result = await connection.CallAsync("chat.send", new JsonObject { ["chatId"] = chatId, ["text"] = text }, cancel);
        return result?["messageId"]?.GetValue<string>() ?? "";
    }

    /// <summary>Opens a chat on <paramref name="login"/> ("" the global login) in <paramref name="cwd"/> as <c>chat.create</c>, ChatHost
    /// fetching its launch through <c>chat.launchEnv</c>, then lists again so it shows; answers its chat id.</summary>
    /// <exception cref="InvalidOperationException">ChatHost isn't connected.</exception>
    public async Task<string> CreateAsync(string login, string cwd, string? model, CancellationToken cancel = default) =>
        await CreateAsync(login, cwd, model, resume: null, cancel).ConfigureAwait(false);

    /// <summary>As <see cref="CreateAsync(string, string, string?, CancellationToken)"/>, with <paramref name="resume"/> a Claude
    /// session id the chat's first query resumes (M.ORCH-T4855), or null for a fresh session.</summary>
    public Task<string> CreateAsync(string login, string cwd, string? model, string? resume, CancellationToken cancel = default) =>
        CreateAsync(new MindAttic.Orchestrator.Ui.Dashboard.ChatOpenRequest(login, cwd) { Model = model, Resume = resume }, cancel);

    /// <summary>Opens <paramref name="request"/>'s chat (its prompt is not sent here); answers its chat id.</summary>
    public async Task<string> CreateAsync(MindAttic.Orchestrator.Ui.Dashboard.ChatOpenRequest request, CancellationToken cancel = default)
    {
        var connection = current ?? throw new InvalidOperationException("ChatHost isn't connected.");
        var parameters = new JsonObject { ["login"] = request.Login, ["cwd"] = request.Cwd };
        if (request.Model is not null) parameters["model"] = request.Model;
        if (request.Resume is not null) parameters["resume"] = request.Resume;
        if (!string.IsNullOrWhiteSpace(request.Title)) parameters["title"] = request.Title.Trim();
        if (request.AgentId is not null) parameters["agentId"] = request.AgentId;
        var result = await connection.CallAsync("chat.create", parameters, cancel);
        connection.Relist();
        return result?["chatId"]?.GetValue<string>() ?? throw new ChatHostError("ChatHost opened no chat.");
    }

    /// <summary>ChatHost's <c>chat.history</c> answer for the chat's newest <paramref name="limit"/> transcript records.</summary>
    /// <exception cref="InvalidOperationException">ChatHost isn't connected.</exception>
    public Task<JsonNode?> HistoryAsync(string chatId, int limit, CancellationToken cancel = default)
    {
        var connection = current ?? throw new InvalidOperationException("ChatHost isn't connected.");
        return connection.CallAsync("chat.history", new JsonObject { ["chatId"] = chatId, ["limit"] = limit }, cancel);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = TimeSpan.Zero;
        while (true)
        {
            var helloed = false;
            try
            {
                await RunAsync(() =>
                {
                    helloed = true;
                    log.LogInformation("Connected to ChatHost");
                }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (helloed) log.LogWarning(ex, "Lost ChatHost");
                else log.LogDebug(ex, "ChatHost isn't reachable");
            }
            chats.Lost();
            ensureChatHost?.Invoke();
            var paced = options();
            wait = helloed ? paced.ReconnectMin : TimeSpan.FromTicks(Math.Min(Math.Max(wait.Ticks * 2, paced.ReconnectMin.Ticks), paced.ReconnectMax.Ticks));
            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One connection from hello to close; <paramref name="onHello"/> runs once ChatHost accepted the hello.</summary>
    private async Task RunAsync(Action onHello, CancellationToken stop)
    {
        var (channel, token) = await connector.ConnectAsync(stop);
        await using var owned = channel;
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var relist = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        var connection = new Connection(channel, closed, (chatId, at) =>
        {
            chats.Touched(chatId, at);
            relist.Writer.TryWrite(true);
        }, () => relist.Writer.TryWrite(true));
        var reading = connection.ReadAsync();
        try
        {
            await connection.CallAsync("session.hello", new JsonObject
            {
                ["token"] = token,
                ["protocolVersion"] = ProtocolVersion,
                ["client"] = ClientName,
                ["role"] = "uihost",
                ["capabilities"] = new JsonArray("events"),
            }, closed.Token);
            onHello();
            current = connection;
            var subscribed = new HashSet<string>();
            while (true)
            {
                await ListAsync(connection, subscribed, closed.Token);
                using var poll = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                poll.CancelAfter(options().ListPoll);
                try
                {
                    await relist.Reader.WaitToReadAsync(poll.Token);
                }
                catch (OperationCanceledException) when (!closed.IsCancellationRequested)
                {
                }
                relist.Reader.TryRead(out _);
            }
        }
        finally
        {
            if (current == connection) current = null;
            await closed.CancelAsync();
            await reading;
        }
    }

    private async Task ListAsync(Connection connection, HashSet<string> subscribed, CancellationToken cancel)
    {
        var listed = (await connection.CallAsync("chat.list", new JsonObject(), cancel)).Deserialize<List<ChatInfo>>(Json) ?? [];
        chats.Listed(listed);
        subscribed.IntersectWith(listed.Select(c => c.ChatId));
        foreach (var chat in listed.Where(c => !subscribed.Contains(c.ChatId)))
        {
            try
            {
                await connection.CallAsync("chat.subscribe", new JsonObject { ["chatId"] = chat.ChatId }, cancel);
                subscribed.Add(chat.ChatId);
            }
            catch (ChatHostError ex)
            {
                log.LogDebug(ex, "ChatHost refused chat.subscribe for {ChatId}", chat.ChatId);
            }
        }
    }

    /// <summary>JSON-RPC over one channel: numbered calls matched to their answers, chat events handed to <paramref name="touched"/>.</summary>
    private sealed class Connection(IChatHostChannel channel, CancellationTokenSource closed, Action<string, string> touched, Action relist)
    {
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> calls = new();
        private long nextId;

        /// <summary>Asks for one coalesced <c>chat.list</c> soon.</summary>
        public void Relist() => relist();

        public async Task<JsonNode?> CallAsync(string method, JsonObject parameters, CancellationToken cancel)
        {
            var id = Interlocked.Increment(ref nextId);
            var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls[id] = answer;
            try
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, closed.Token);
                await channel.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString(), both.Token);
                return await answer.Task.WaitAsync(both.Token);
            }
            finally
            {
                calls.TryRemove(id, out _);
            }
        }

        /// <summary>Reads until ChatHost closes or <c>closed</c> is cancelled, then cancels <c>closed</c>.</summary>
        public async Task ReadAsync()
        {
            try
            {
                while (await channel.ReceiveAsync(closed.Token) is { } text)
                    Dispatch(JsonNode.Parse(text));
            }
            catch (Exception ex) when (ex is OperationCanceledException or JsonException)
            {
            }
            finally
            {
                await closed.CancelAsync();
            }
        }

        private void Dispatch(JsonNode? message)
        {
            if (message is not JsonObject frame) return;
            if (frame["id"] is JsonValue idValue && idValue.TryGetValue<long>(out var id))
            {
                if (!calls.TryGetValue(id, out var answer)) return;
                if (frame["error"] is JsonObject error)
                    answer.TrySetException(new ChatHostError(error["message"]?.GetValue<string>() ?? "ChatHost answered with an error."));
                else
                    answer.TrySetResult(frame["result"]?.DeepClone());
                return;
            }
            if (frame["method"]?.GetValue<string>() == ChatEventMethod
                && frame["params"] is JsonObject chatEvent
                && chatEvent["chatId"]?.GetValue<string>() is { } chatId
                && chatEvent["at"]?.GetValue<string>() is { } at)
                touched(chatId, at);
        }
    }
}

/// <summary>ChatHost answered a call with a JSON-RPC error.</summary>
public sealed class ChatHostError(string message) : Exception(message);
