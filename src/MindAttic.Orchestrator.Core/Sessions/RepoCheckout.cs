using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>What <see cref="RepoCheckout.EnsureLatestAsync"/> did to a repo's checkout.</summary>
public enum RepoCheckoutOutcome
{
    /// <summary>The folder was missing; it was cloned.</summary>
    Cloned,
    /// <summary>The checkout was behind origin's main line; it was fast-forwarded.</summary>
    Pulled,
    /// <summary>The checkout already had origin's main line.</summary>
    UpToDate,
    /// <summary>The checkout is dirty, diverged or off its main line, so it wasn't touched (<see cref="RepoCheckoutResult.Reason"/>).</summary>
    LeftAlone,
    /// <summary>The clone or fetch failed (<see cref="RepoCheckoutResult.Reason"/>); whatever is on disk is used.</summary>
    Failed,
}

/// <summary>The outcome of <see cref="RepoCheckout.EnsureLatestAsync"/>, why when left alone or failed, and the progress lines it reported.</summary>
public sealed record RepoCheckoutResult(string Repo, string Path, RepoCheckoutOutcome Outcome, string? Reason, IReadOnlyList<string> Progress)
{
    /// <summary>Whether the checkout is on disk to work in (anything but a failed clone).</summary>
    public bool Usable => Outcome != RepoCheckoutOutcome.Failed || Directory.Exists(System.IO.Path.Combine(Path, ".git"));

    /// <summary>One line for a log or a pane: the outcome, with the reason when there is one.</summary>
    public string Summary => Outcome switch
    {
        RepoCheckoutOutcome.Cloned => $"{Repo}: cloned into {Path}",
        RepoCheckoutOutcome.Pulled => $"{Repo}: pulled the latest",
        RepoCheckoutOutcome.UpToDate => $"{Repo}: up to date",
        RepoCheckoutOutcome.LeftAlone => $"{Repo}: left alone ({Reason})",
        _ => $"{Repo}: failed ({Reason})",
    };
}

/// <summary>
/// Brings a repo's checkout up to date when it's opened (M.ORCH-T3345, epic M.ORCH-T3308): a repo with no folder at
/// <c>&lt;WorkspaceRoot&gt;\&lt;repo&gt;</c> is cloned there from its GitHub remote (git's own credential helper answers; no prompt is
/// ever shown, and no credential passes through here); one already there gets <see cref="MeshLeases.SyncCheckout(string, bool, out MeshLeases.CheckoutSync)"/>
/// fast-forward only, so a dirty or diverged checkout is left as it is. Never throws for git's sake: every failure is a
/// <see cref="RepoCheckoutOutcome.Failed"/> result with its reason.
/// </summary>
public static class RepoCheckout
{
    /// <summary>Clones or pulls <paramref name="repo"/> (a roster project: its name, folder and remote), reporting each step to
    /// <paramref name="progress"/>. The clone gets <see cref="OrchestratorSettings.CloneTimeoutSeconds"/> from
    /// <paramref name="settings"/> (this machine's when null).</summary>
    public static Task<RepoCheckoutResult> EnsureLatestAsync(RosterProject repo, IProgress<string>? progress = null,
        OrchestratorSettings? settings = null, CancellationToken ct = default) =>
        EnsureLatestAsync(repo.Name, repo.Path, repo.RepoUrl, progress, settings, ct);

    /// <summary>Clones or pulls the repo named <paramref name="repo"/> at <c>&lt;WorkspaceRoot&gt;\&lt;repo&gt;</c>, its remote
    /// <c>https://github.com/&lt;owner&gt;/&lt;repo&gt;</c> with the setup's GitHub owner.</summary>
    public static Task<RepoCheckoutResult> EnsureLatestAsync(string repo, IProgress<string>? progress = null,
        OrchestratorSettings? settings = null, CancellationToken ct = default)
    {
        return EnsureLatestAsync(repo, System.IO.Path.Combine(OrchestratorOptions.Load().WorkspaceRoot, repo), RemoteFor(repo), progress, settings, ct);
    }

    /// <summary>The GitHub remote of <paramref name="repo"/> under this machine's setup owner (M.ORCH-T3346); null when the setup names no owner.</summary>
    public static string? RemoteFor(string repo)
    {
        var (owner, _) = ProjectRoster.ReadSetup();
        return string.IsNullOrWhiteSpace(owner) ? null : $"https://github.com/{owner}/{repo}";
    }

    /// <summary>Clones <paramref name="remote"/> into <paramref name="path"/> when the folder is missing (or empty), else
    /// fast-forwards the checkout there.</summary>
    public static Task<RepoCheckoutResult> EnsureLatestAsync(string repo, string path, string? remote, IProgress<string>? progress = null,
        OrchestratorSettings? settings = null, CancellationToken ct = default)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp((settings ?? LoadSettings()).CloneTimeoutSeconds, 30, 7200));
        return Task.Run(() => EnsureLatest(repo, path, remote, timeout, progress, Dispatcher.Git, SyncFastForward), ct);
    }

    /// <summary>The git calls <see cref="EnsureLatest"/> makes (seams: tests pass fakes).</summary>
    internal delegate (int Code, string Output) GitCall(TimeSpan timeout, string workingDirectory, params string[] args);

    internal delegate string SyncCall(string repoPath, out MeshLeases.CheckoutSync outcome);

    private static string SyncFastForward(string repoPath, out MeshLeases.CheckoutSync outcome) =>
        MeshLeases.SyncCheckout(repoPath, fastForwardOnly: true, out outcome);

    /// <summary>The work, synchronous, with git and the sync given.</summary>
    internal static RepoCheckoutResult EnsureLatest(string repo, string path, string? remote, TimeSpan cloneTimeout, IProgress<string>? progress,
        GitCall git, SyncCall sync)
    {
        var lines = new List<string>();
        void Say(string line)
        {
            lines.Add(line);
            progress?.Report(line);
        }
        RepoCheckoutResult Done(RepoCheckoutOutcome outcome, string? reason)
        {
            var result = new RepoCheckoutResult(repo, path, outcome, reason, lines);
            Say(result.Summary);
            return result;
        }

        try
        {
            if (Directory.Exists(System.IO.Path.Combine(path, ".git")) || File.Exists(System.IO.Path.Combine(path, ".git")))
            {
                Say($"{repo}: fetching origin...");
                var line = sync(path, out var outcome);
                Say(line);
                return outcome switch
                {
                    MeshLeases.CheckoutSync.UpToDate => Done(RepoCheckoutOutcome.UpToDate, null),
                    MeshLeases.CheckoutSync.FastForwarded or MeshLeases.CheckoutSync.Merged => Done(RepoCheckoutOutcome.Pulled, null),
                    MeshLeases.CheckoutSync.FetchFailed => Done(RepoCheckoutOutcome.Failed, Reason(line, path)),
                    _ => Done(RepoCheckoutOutcome.LeftAlone, Reason(line, path)),
                };
            }
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                return Done(RepoCheckoutOutcome.LeftAlone, $"{path} exists but isn't a git checkout");
            if (string.IsNullOrWhiteSpace(remote))
                return Done(RepoCheckoutOutcome.Failed, "no remote to clone it from (no GitHub owner in this machine's setup)");

            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
            Directory.CreateDirectory(parent);
            Say($"{repo}: cloning {remote} into {path} (up to {cloneTimeout.TotalSeconds:0}s)...");
            var (code, output) = git(cloneTimeout, parent, "clone", "--quiet", remote, path);
            if (code == 0) return Done(RepoCheckoutOutcome.Cloned, null);
            var why = FirstLine(output);
            Say($"{repo}: clone failed: {why}");
            return Done(RepoCheckoutOutcome.Failed, $"clone failed: {why}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Done(RepoCheckoutOutcome.Failed, ex.Message);
        }
    }

    private static string Reason(string line, string path) =>
        line.StartsWith(path + ": ", StringComparison.OrdinalIgnoreCase) ? line[(path.Length + 2)..] : line;

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no output from git";

    private static OrchestratorSettings LoadSettings()
    {
        try { return new JsonStore().LoadSettings(); }
        catch (Exception) { return new OrchestratorSettings(); }
    }
}
