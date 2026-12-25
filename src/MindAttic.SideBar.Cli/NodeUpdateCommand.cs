using System.Text.RegularExpressions;
using MindAttic.SideBar.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator node update [tailnet-name] --app &lt;repo&gt; --commit &lt;sha&gt;</c> (M.ORCH-T2738): runs update-node-app.ps1 on
/// a node over SSH with the mesh install key, like <c>node install</c>, or here when no node (or this machine's name) is given.</summary>
internal sealed class NodeUpdateCommand : Command<NodeUpdateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[tailnet-name]")]
        public string Name { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        [CommandOption("--app <repo>")]
        public string App { get; init; } = "";

        [CommandOption("--commit <sha>")]
        public string Commit { get; init; } = "";

        /// <summary>A verified build already on this machine (the deploy channel's staging folder, M.ORCH-T3799) to install
        /// instead of building the commit.</summary>
        [CommandOption("--staged <folder>")]
        public string? Staged { get; init; }

        /// <summary>The version the keeper of this machine accepted (M.ORCH-T5007): the install runs only while the owner's signed notice
        /// still names that version at --commit, and SideBar shows how it ended.</summary>
        [CommandOption("--accepted <version>")]
        public string? Accepted { get; init; }

        public override ValidationResult Validate() =>
            NodeUpdate.Validate(this) is { } error ? ValidationResult.Error(error) : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        IEnumerable<string> scripts;
        try { scripts = NodeInstall.ScriptFiles(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("MINDATTIC_WORKSPACE")); }
        catch (FileNotFoundException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }

        if (NodeUpdate.IsHere(settings.Name, Environment.MachineName))
        {
            var script = scripts.First(s => Path.GetFileName(s) == NodeUpdate.ScriptName);
            if (settings.Accepted is { } version) return Accepted(MemberUpdates.Here, script, settings.App, version, settings.Commit);
            AnsiConsole.MarkupLine($"Running {NodeUpdate.ScriptName} here.");
            string[] staged = settings.Staged is { } folder ? ["-Staged", folder] : [];
            return Report(NodeInstall.Run("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-App", settings.App, "-Commit", settings.Commit, .. staged]), Environment.MachineName, settings.App);
        }

        if (KeptNodes.Refused(settings.Name)) return 1;
        var keyFile = MeshInstallKey.UnsealToTempFile();
        if (keyFile is null) { AnsiConsole.MarkupLine("[red]This machine has no mesh install key it can open; make it with orchestrator node install-key.[/]"); return 1; }
        try
        {
            var target = NodeInstall.Target(settings.User ?? Environment.UserName, settings.Name);
            if (NodeInstallCommand.Check(keyFile, target) != 0) return 2;
            AnsiConsole.MarkupLine($"Copying the setup scripts to {Markup.Escape(settings.Name)}.");
            if (NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeInstall.PrepareScript))) != 0
                || NodeInstall.Run("scp", NodeInstall.ScpArgs(keyFile, target, scripts)) != 0)
            { AnsiConsole.MarkupLine("[red]Couldn't copy the setup scripts.[/]"); return 3; }
            AnsiConsole.MarkupLine($"Running {NodeUpdate.ScriptName} there; its log follows.");
            return Report(NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeUpdate.UpdateScript(settings.App, settings.Commit)))), settings.Name, settings.App);
        }
        finally { File.Delete(keyFile); }
    }

    /// <summary>Installs what this machine's keeper accepted: checked against the owner's signed notice here, right before the script
    /// that installs it runs, and how it ended left for SideBar to show.</summary>
    private static int Accepted(MemberUpdates updates, string script, string app, string version, string commit)
    {
        if (updates.Begin(app, version, commit, Environment.ProcessId, DateTimeOffset.UtcNow) is { } refused)
        { AnsiConsole.MarkupLine($"[red]{Markup.Escape(refused)} Nothing was installed.[/]"); return 1; }
        AnsiConsole.MarkupLine($"Installing {Markup.Escape(MemberUpdates.Name(app))} {Markup.Escape(version)}, as you accepted it.");
        string? problem = "The update stopped before it finished.";
        try
        {
            var exit = NodeInstall.Run("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-App", app, "-Commit", commit]);
            // Exit 10 is a missing desktop shortcut: the build itself is in.
            problem = exit is 0 or 10 ? null : $"The update stopped: {NodeUpdate.Step(exit)}. The log says how far it got: "
                + $"{Path.Combine(MindAttic.SideBar.Term.SetupConfig.Current.TempFolder, "MindAttic", "Setup", $"update-{app}.log")}";
            return Report(exit, Environment.MachineName, app);
        }
        finally { updates.End(app, commit, problem); }
    }

    private static int Report(int exit, string node, string app)
    {
        if (exit == 0) { AnsiConsole.MarkupLine($"[green]{Markup.Escape(node)}'s {Markup.Escape(app)} is updated and redeployed.[/]"); return 0; }
        AnsiConsole.MarkupLine($"[red]{NodeUpdate.ScriptName} stopped on {Markup.Escape(node)} (exit {exit}: {NodeUpdate.Step(exit)}); its log there is <Temp and Cache folder>\\MindAttic\\Setup\\update-{Markup.Escape(app)}.log.[/]");
        return 4;
    }
}

/// <summary>The command <c>node update</c> runs on a node, built and checked here so it can be tested without one.</summary>
internal static class NodeUpdate
{
    internal const string ScriptName = "update-node-app.ps1";

    /// <summary>The core apps a mesh deploy keeps in step (M.ORCH-T2735).</summary>
    internal static readonly string[] CoreApps = MeshBuildReport.CoreApps;

    private static readonly Regex Sha = new("^[0-9A-Fa-f]{7,40}$");

    internal static string? Validate(NodeUpdateCommand.Settings s)
    {
        if (s.Name.Length > 0 && NodeInstall.ValidateName(s.Name) is { } badName) return badName;
        if (s.User is { } u && NodeInstall.ValidateUser(u) is { } badUser) return badUser;
        if (!MeshBuildReport.IsCoreApp(s.App)) return $"--app '{s.App}' isn't a core app ({string.Join(", ", CoreApps)}).";
        if (!Sha.IsMatch(s.Commit)) return $"--commit '{s.Commit}' isn't a commit hash (7 to 40 hex digits).";
        if (s.Staged is not null && !IsHere(s.Name, Environment.MachineName)) return "--staged names a folder on this machine; it doesn't go with a node's name.";
        if (s.Accepted is not null && !IsHere(s.Name, Environment.MachineName)) return "--accepted is this machine's keeper's answer; it doesn't go with a node's name.";
        if (s.Accepted is not null && s.Staged is not null) return "--accepted installs the commit the keeper saw; it doesn't go with --staged.";
        if (s.Accepted is not null && s.Commit.Length != 40) return "--accepted goes with the full commit, all 40 digits.";
        return null;
    }

    /// <summary>Whether <paramref name="name"/> means this machine: empty, or its name (a MagicDNS name's first label counts).</summary>
    internal static bool IsHere(string name, string machine) =>
        name.Length == 0 || string.Equals(name.Split('.')[0], machine, StringComparison.OrdinalIgnoreCase);

    /// <summary>update-node-app.ps1 from where <c>node install</c>'s scp put it, for an app and commit <see cref="Validate"/> passed.</summary>
    internal static string UpdateScript(string app, string commit)
    {
        if (!MeshBuildReport.IsCoreApp(app)) throw new ArgumentException($"'{app}' isn't a core app.", nameof(app));
        app = MeshBuildReport.CoreApp(app);
        if (!Sha.IsMatch(commit)) throw new ArgumentException($"'{commit}' isn't a commit hash.", nameof(commit));
        return $"& (Join-Path $env:USERPROFILE '{NodeInstall.RemoteDir}/{ScriptName}') -App {NodeInstall.Quote(app)} -Commit {NodeInstall.Quote(commit)}; exit $LASTEXITCODE";
    }

    /// <summary>What update-node-app.ps1's exit code says stopped it.</summary>
    internal static string Step(int exit) => exit switch
    {
        1 => "bad arguments or no workspace",
        2 => "no checkout of the app",
        3 => "uncommitted changes",
        4 => "not on main",
        5 => "git fetch failed",
        6 => "the commit isn't on origin/main",
        7 => "not a fast-forward",
        8 => "no run.ps1",
        9 => "run.ps1 -Redeploy failed",
        10 => "no MindAttic.Orchestrator vN desktop shortcut after the redeploy",
        11 => "it's a member's own machine, which only its keeper updates",
        255 => "ssh couldn't get in",
        _ => "unexpected",
    };
}
