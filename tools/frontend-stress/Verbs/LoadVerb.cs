using System.Text.Json.Nodes;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Load;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>Starts the fake CLIs of --clis through UiHost's cmd.cli.new, each a raw command line under a TermHost on no
/// login in a tab named stress-N, and with --stop closes every such tab and nothing else, so a crashed run leaves nothing
/// (M.ORCH-T4305). With chats above 0 it also opens fake chats on a fake ChatHost, and --stop closes them and drains that
/// ChatHost (M.ORCH-T4777); each part has its own errors, so a missing UiHost does not keep the chats from loading.</summary>
public sealed class LoadVerb : IVerb
{
    internal const string TabsPath = "tabs";

    public string Name => "load";
    public string Summary => "start the fake CLIs on UiHost and fake chats on a fake ChatHost, or with --stop close them";

    public int Run(StressOptions options, TextWriter output)
    {
        var clis = Part(() => RunAsync(options, output), output);
        var chats = options.Stop ? Part(() => ChatLoad.StopAsync(options, output), output)
            : options.Chats > 0 ? Part(() => ChatLoad.StartAsync(options, output), output)
            : 0;
        return Math.Max(clis, chats);
    }

    static int Part(Func<Task<int>> part, TextWriter output)
    {
        try
        {
            return part().GetAwaiter().GetResult();
        }
        catch (Exception e) when (ChatLoad.IsGone(e))
        {
            output.WriteLine($"load: {e.Message}");
            return 1;
        }
    }

    static async Task<int> RunAsync(StressOptions options, TextWriter output)
    {
        await using var host = await UiHostClient.ConnectAsync(options.UiHostFilePath(), TimeSpan.FromSeconds(options.DriveTimeoutSeconds));
        var open = StressTabs(await host.SubscribeAsync(TabsPath));
        return options.Stop ? await StopAsync(host, open, output) : await StartAsync(options, host, open, output);
    }

    static async Task<int> StartAsync(StressOptions options, UiHostClient host, List<(string Id, string Title)> open, TextWriter output)
    {
        if (open.Count > 0)
        {
            output.WriteLine($"load: {open.Count} {CliLoad.TabPrefix} tabs are already open; load --stop closes them");
            return 1;
        }

        var count = options.Clis ?? options.CliCounts.Max();
        var started = 0;
        for (var i = 1; i <= count; i++)
        {
            var title = CliLoad.TabName(i);
            var answer = await host.CallAsync("cmd.cli.new", new
            {
                login = "",
                repo = AppContext.BaseDirectory,
                commandLine = CliLoad.CommandLine(options, i, options.BytesPerSecondPerCli),
                title,
            });
            if (answer?.GetValue<bool>() == true) started++;
            else output.WriteLine($"load: {title} was not started; UiHost's log says why");
        }

        var shown = started == 0 || await host.WaitAsync(TabsPath, tabs => StressTabs(tabs).Count >= started) is not null;
        output.WriteLine($"load: {started} of {count} fake CLIs started{(shown ? "" : "; not every one has a tab yet")}");
        return started == count && shown ? 0 : 1;
    }

    static async Task<int> StopAsync(UiHostClient host, List<(string Id, string Title)> open, TextWriter output)
    {
        foreach (var (id, title) in open)
        {
            var answer = await host.CallAsync("cmd.tab.close", new { tabId = id });
            if (answer?.GetValue<bool>() != true) output.WriteLine($"load: {title} was not closed");
        }

        var gone = open.Count == 0 || await host.WaitAsync(TabsPath, tabs => StressTabs(tabs).Count == 0) is not null;
        output.WriteLine(gone
            ? $"load: closed {open.Count} {CliLoad.TabPrefix} tabs; none is left"
            : $"load: {CliLoad.TabPrefix} tabs are still open after closing {open.Count}");
        return gone ? 0 : 1;
    }

    /// <summary>The harness's own tabs in the tabs slice, whichever login they sit under.</summary>
    internal static List<(string Id, string Title)> StressTabs(JsonNode? slice)
    {
        var found = new List<(string, string)>();
        foreach (var login in slice?["logins"] as JsonArray ?? [])
            foreach (var tab in login?["tabs"] as JsonArray ?? [])
                if (tab?["id"]?.GetValue<string>() is { } id && tab["title"]?.GetValue<string>() is { } title && CliLoad.IsTab(title))
                    found.Add((id, title));
        return found;
    }
}
