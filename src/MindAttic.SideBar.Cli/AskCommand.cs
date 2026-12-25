using System.ComponentModel;
using MindAttic.SideBar;
using MindAttic.SideBar.Sessions;
using Spectre.Console.Cli;

/// <summary><c>orchestrator ask &lt;vendor&gt; &lt;question&gt;</c> (M.ORCH-T5639): puts a question to the other vendor's CLI
/// (<c>codex</c> or <c>claude</c>), run headless and unable to change anything, and prints only its answer, so an agent in
/// one CLI reads it straight off stdout.</summary>
internal sealed class AskCommand : AsyncCommand<AskCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<VENDOR>")]
        [Description("Who to ask: codex or claude.")]
        public string Vendor { get; init; } = "";

        [CommandArgument(1, "<QUESTION>")]
        public string Question { get; init; } = "";

        [CommandOption("--repo <NAME|PATH>")]
        [Description("The folder it answers from: a repo's name in the workspace, or a path. Default: the current folder.")]
        public string? Repo { get; init; }

        [CommandOption("--model <ID>")]
        [Description("The model to ask. Default: the vendor's own.")]
        public string? Model { get; init; }

        [CommandOption("--timeout <SECONDS>")]
        [Description("How long it may take before it is stopped (default 600).")]
        public int Timeout { get; init; } = 600;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        if (settings.Timeout <= 0)
        {
            Console.Error.WriteLine("--timeout is a number of seconds above 0.");
            return 1;
        }
        if (Folder(settings.Repo) is not { } directory)
        {
            Console.Error.WriteLine($"No folder for --repo {settings.Repo}: not a path, and not a repo in the workspace.");
            return 1;
        }
        var result = await VendorAsk.AskAsync(settings.Vendor, settings.Question, directory, settings.Model, TimeSpan.FromSeconds(settings.Timeout));
        if (!result.Ok)
        {
            Console.Error.WriteLine($"No answer: {result.Error}.");
            return 1;
        }
        Console.WriteLine(result.Answer);
        return 0;
    }

    /// <summary>The folder <paramref name="repo"/> names: the current one when none is named, a path that exists, else the
    /// workspace's folder of that name; null when there is none.</summary>
    internal static string? Folder(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo)) return Environment.CurrentDirectory;
        if (Directory.Exists(repo)) return Path.GetFullPath(repo);
        var inWorkspace = Path.Combine(OrchestratorOptions.Load(Ctx.Store()).WorkspaceRoot, repo.Trim());
        return Directory.Exists(inWorkspace) ? inWorkspace : null;
    }
}
