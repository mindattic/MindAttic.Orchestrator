using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Setup;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Open Project's New Repo (M.ORCH-T5239): makes repo <paramref name="Name"/> on GitHub, brings it into the workspace and
/// opens a CLI in it on <paramref name="Login"/>'s tab with provider <paramref name="Kind"/>; null when it did, else what stopped it.</summary>
public sealed record CreateProjectCommand(string Login, string Name, string Kind)
{
    public const string CommandName = "cmd.project.create";
}

/// <summary>
/// New Repo (M.ORCH-T5239), from just a name: the repo is made private on GitHub with a README (so main exists), then joins the
/// workspace the one way the agent standard allows, <c>clone-repo.ps1</c> (clone, the <c>wip</c> topic the Launcher reads,
/// docs\workspace-repos.json); a workspace without the standard clones it with <c>gh repo create --clone</c> on the signed-in
/// account, as the Welcome's first repo does. It is then put on the project roster and a CLI opens in it, its window shown.
/// </summary>
public static class ProjectCreate
{
    /// <summary>The GitHub owner a workspace with the agent standard makes its repos under (clone-repo.ps1's default).</summary>
    internal const string StandardOwner = "mindattic";

    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<CreateProjectCommand, string?>(CreateProjectCommand.CommandName, "Open Project's New Repo: a new GitHub repo, cloned, with a CLI in it (M.ORCH-T5239)",
            p => Problems(p.Name, p.Login));
        commands.Handle<CreateProjectCommand, string?>(CreateProjectCommand.CommandName, (p, ct) => CreateAsync(model, p, ct));
    }

    /// <summary>The checks a New Repo's name and login must pass.</summary>
    internal static string[] Problems(string? name, string? login) =>
        string.IsNullOrWhiteSpace(login) ? ["A login is needed."]
        : !WelcomeModel.IsRepoName((name ?? "").Trim()) ? ["A repo name is letters, digits, '.', '-' or '_' (no spaces)."]
        : [];

    private static async Task<string?> CreateAsync(DashboardModel model, CreateProjectCommand p, CancellationToken ct)
    {
        var log = OrchestratorLog.For("Dashboard");
        var name = p.Name.Trim();
        var root = model.Aggregator.Options.WorkspaceRoot;
        var dir = Path.Combine(root, name);
        if (Directory.Exists(dir)) return Fail($"{dir} already exists: pick another name.");
        if (SetupTools.Find("gh") is not { } gh) return Fail("The GitHub CLI (gh) isn't installed.");
        var cloneScript = AgentStandard.PathOf(root, "clone-repo.ps1");
        if (File.Exists(cloneScript))
        {
            var made = await SetupTools.RunAsync(gh, ["repo", "create", $"{StandardOwner}/{name}", "--private", "--add-readme"], root).ConfigureAwait(false);
            if (made.Code != 0) return Fail($"GitHub didn't create it: {made.Output.Trim()}");
            var cloned = await SetupTools.RunAsync("powershell",
                ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", cloneScript, "-Repo", name, "-WorkspaceRoot", root], root).ConfigureAwait(false);
            if (cloned.Code != 0 || !Directory.Exists(dir)) return Fail($"It's on GitHub but the clone failed: {cloned.Output.Trim()}");
        }
        else
        {
            var made = await SetupTools.RunAsync(gh, ["repo", "create", name, "--private", "--add-readme", "--clone"], root).ConfigureAwait(false);
            if (made.Code != 0 || !Directory.Exists(dir)) return Fail($"GitHub didn't create or clone it: {made.Output.Trim()}");
        }
        ct.ThrowIfCancellationRequested();
        ProjectsModel.Add(root, [dir]);
        await ProjectsModel.For(model).RefreshAsync(ct).ConfigureAwait(false);
        var started = await Task.Run(() => NewCli.Start(model, new NewCliCommand(p.Login, dir) { Provider = p.Kind, OpenWindow = true }), ct).ConfigureAwait(false);
        log.Information("New Repo {Repo:l}: made on GitHub, cloned to {Dir:l}, CLI {Started:l}", name, dir, started ? "opened" : "didn't start");
        return started ? null : $"{name} is made and cloned to {dir}, but its CLI didn't start; the log says why.";

        string Fail(string why)
        {
            log.Warning("New Repo {Repo:l}: {Why:l}", name, why);
            return why;
        }
    }
}
