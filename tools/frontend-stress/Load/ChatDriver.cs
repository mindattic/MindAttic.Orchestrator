using System.Globalization;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Verbs;

namespace MindAttic.Orchestrator.FrontendStress.Load;

/// <summary>The harness exe as the chat driver load leaves running (M.ORCH-T4777): on the fake ChatHost of chatHostFile it
/// sends each idle fake stress-chat-N chat a turn every 60 / chatTurnsPerMinute seconds, and exits once none is listed or
/// the ChatHost's socket closes.</summary>
public sealed class ChatDriver : IVerb
{
    public const string VerbName = "chat-driver";

    public string Name => VerbName;
    public string Summary => "send turns to the fake chats load opened, until none is left";

    public int Run(StressOptions options, TextWriter output)
    {
        try
        {
            return RunAsync(options).GetAwaiter().GetResult();
        }
        catch (Exception e) when (ChatLoad.IsGone(e))
        {
            output.WriteLine($"{VerbName}: {e.Message}");
            return 0;
        }
    }

    static async Task<int> RunAsync(StressOptions options)
    {
        var timeout = TimeSpan.FromSeconds(options.DriveTimeoutSeconds);
        await using var host = await UiHostClient.ConnectAsync(options.ChatHostFilePath(), timeout, ChatLoad.HostName);
        var every = TimeSpan.FromSeconds(60 / options.ChatTurnsPerMinute);
        var poll = every < TimeSpan.FromSeconds(1) ? every : TimeSpan.FromSeconds(1);
        var due = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        long turn = 0;
        while (true)
        {
            var chats = (await ChatLoad.ListAsync(host)).Where(c => c.Fake && c.Title.StartsWith(ChatLoad.TitlePrefix, StringComparison.Ordinal)).ToList();
            if (chats.Count == 0) return 0;

            var now = DateTime.UtcNow;
            foreach (var chat in chats)
            {
                // A chat first seen waits a random part of the interval, so the chats' turns spread out.
                if (!due.TryGetValue(chat.Id, out var at)) due[chat.Id] = at = now + every * Random.Shared.NextDouble();
                if (chat.State != "idle" || now < at) continue;
                turn++;
                await host.CallAsync("chat.send", new
                {
                    chatId = chat.Id,
                    text = string.Create(CultureInfo.InvariantCulture, $"{chat.Title} turn {turn}: answer with the scripted reply."),
                });
                due[chat.Id] = now + every;
            }
            await Task.Delay(poll);
        }
    }
}
