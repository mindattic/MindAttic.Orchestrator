using System.Collections.Concurrent;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Commit and push projects' list: each roster project on this machine with its changed-file count.</summary>
public sealed record CommitChangesCommand
{
    public const string Name = "cmd.commit.changes";
}

/// <summary>A roster project on this machine and how many files its working tree has changed; null when it isn't a git checkout.</summary>
public sealed record ProjectChangeCount(string Name, string Path, int? Changed);

/// <summary>Commit and push projects' Commit and push: the picked projects' roster names and the one message for all of them.</summary>
public sealed record CommitRunCommand(IReadOnlyList<string> Projects, string Message)
{
    public const string Name = "cmd.commit.run";
}

/// <summary>How a <see cref="CommitRunCommand"/> went, counted as its window's last line does; <see cref="Error"/> is a failure
/// the run contained (counted in <see cref="Failed"/>).</summary>
public sealed record CommitRunTotals(int Pushed, int NothingToDo, int Failed, string? Error = null);

/// <summary>Commit + push all dirty projects: the message, or none for <see cref="CommitRuns.DefaultAllMessage"/>.</summary>
public sealed record CommitAllCommand(string? Message = null)
{
    public const string Name = "cmd.commit.all";
}

/// <summary>A <see cref="ProjectCommitResult"/> of a <see cref="CommitRunCommand"/> as it lands (<see cref="CommitRuns.ResultEvent"/>).</summary>
public sealed record CommitResultLine(string Project, string Outcome, string Detail, string? TicketId, bool TicketCreated);

/// <summary>A line a <see cref="CommitAllCommand"/> run prints (<see cref="CommitRuns.LineEvent"/>).</summary>
public sealed record CommitOutputLine(string Line);

/// <summary>
/// The commit windows' work without WPF (M.ORCH-T4102): the changed-file count of every roster project on this machine
/// (<see cref="ProjectCommit.ChangedFiles"/>, <see cref="ChangesParallelism"/> at a time, as CommitProjectsWindow reads them), a
/// run that commits and pushes picked projects under one message (<see cref="ProjectCommit.CommitAndPushAll"/>) telling each
/// result as an event as it lands and logging it, and Commit + push all dirty projects (<see cref="CommitAllAsync"/>, the run
/// CommitAllWindow shows), each printed line an event and the exit code the answer. A host forwards <see cref="Published"/> to
/// its UIs.
/// </summary>
public sealed class CommitRuns(Func<CancellationToken, Task<IReadOnlyList<RosterProject>?>> roster, string? workspaceRoot, IProcessRunner? runner = null)
{
    /// <summary>The message a blank Commit + push all uses for every project.</summary>
    public const string DefaultAllMessage = "Commit working changes";

    /// <summary>The event carrying a <see cref="CommitResultLine"/>.</summary>
    public const string ResultEvent = "commitResult";

    /// <summary>The event carrying a <see cref="CommitOutputLine"/>.</summary>
    public const string LineEvent = "commitLine";

    /// <summary>How many projects' git status is read at once.</summary>
    public const int ChangesParallelism = 6;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, CommitRuns> Owned = [];

    /// <summary>An event's name and payload, as each lands.</summary>
    public event Action<string, object>? Published;

    /// <summary><paramref name="model"/>'s one commit runs over its projects slice (read first when it isn't loaded); made on first use.</summary>
    public static CommitRuns For(DashboardModel model) => Owned.GetValue(model, m =>
    {
        var projects = ProjectsModel.For(m);
        return new(async ct =>
        {
            if (!projects.Source.Value.Loaded) await projects.RefreshAsync(ct).ConfigureAwait(false);
            var slice = projects.Source.Value;
            return slice.Loaded ? [.. slice.Projects.Select(p => new RosterProject(p.Name, p.Path, null) { NotCloned = p.NotCloned })] : null;
        }, m.Aggregator.Options.WorkspaceRoot);
    });

    /// <summary>Declares and handles the three commands on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var runs = For(model);
        commands.Declare<CommitChangesCommand, IReadOnlyList<ProjectChangeCount>>(CommitChangesCommand.Name,
            "Commit and push projects' changed-file counts (CommitProjectsWindow.ReadChangesAsync)");
        commands.Handle<CommitChangesCommand, IReadOnlyList<ProjectChangeCount>>(CommitChangesCommand.Name, (_, ct) => runs.ChangesAsync(ct));
        commands.Declare<CommitRunCommand, CommitRunTotals>(CommitRunCommand.Name, "Commit and push projects' Commit and push (CommitProjectsWindow.CommitAsync)",
            p => [.. p.Projects is { Count: > 0 } && !p.Projects.Any(string.IsNullOrWhiteSpace) ? [] : new[] { "Pick a project to commit." },
                .. string.IsNullOrWhiteSpace(p.Message) ? ["The commit message is blank."] : Array.Empty<string>()]);
        commands.Handle<CommitRunCommand, CommitRunTotals>(CommitRunCommand.Name, (p, ct) => runs.RunAsync(p, ct));
        commands.Declare<CommitAllCommand, int>(CommitAllCommand.Name, "Commit + push all dirty projects' Commit + push all (CommitAllWindow, CommitAllProjectsAsync)");
        commands.Handle<CommitAllCommand, int>(CommitAllCommand.Name, (p, ct) => runs.AllAsync(p, ct));
    }

    /// <summary>Every roster project on this machine (<see cref="ProjectRoster.OnThisMachine"/>'s) in roster order with its
    /// changed-file count; none while the roster can't be read.</summary>
    public async Task<IReadOnlyList<ProjectChangeCount>> ChangesAsync(CancellationToken ct = default)
    {
        var projects = (await roster(ct).ConfigureAwait(false) ?? []).Where(p => !p.NotCloned).ToList();
        var counts = new ConcurrentDictionary<RosterProject, int?>();
        await Task.Run(() => Parallel.ForEach(projects, new ParallelOptions { MaxDegreeOfParallelism = ChangesParallelism, CancellationToken = ct },
            p => counts[p] = ProjectCommit.ChangedFiles(p.Path, runner)), ct).ConfigureAwait(false);
        return [.. projects.Select(p => new ProjectChangeCount(p.Name, p.Path, counts.GetValueOrDefault(p)))];
    }

    /// <summary>Commits and pushes the roster projects on this machine <paramref name="command"/> names, one after another under
    /// its message, each result published as <see cref="ResultEvent"/> and logged as it lands (MindAttic.Tickets last, then the
    /// ticket database's sync when one was made). A name not on the roster here is left out; a failure of the run itself is
    /// contained, logged and counted.</summary>
    public async Task<CommitRunTotals> RunAsync(CommitRunCommand command, CancellationToken ct = default)
    {
        var log = OrchestratorLog.For("Dashboard");
        var wanted = new HashSet<string>(command.Projects.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        var picked = (await roster(ct).ConfigureAwait(false) ?? []).Where(p => !p.NotCloned && wanted.Contains(p.Name)).ToList();
        int pushed = 0, nothing = 0, failed = 0;
        void Heard(ProjectCommitResult r)
        {
            switch (r.Outcome)
            {
                case ProjectCommitOutcome.Pushed: pushed++; break;
                case ProjectCommitOutcome.NothingToDo: nothing++; break;
                default: failed++; break;
            }
            Published?.Invoke(ResultEvent, new CommitResultLine(r.Project.Name, r.Outcome.ToString(), r.DetailWithTicket, r.TicketId, r.TicketCreated));
            log.Information("Commit and push {Project:l}: {Outcome} {Detail:l}", r.Project.Name, r.Outcome, r.DetailWithTicket);
        }
        string? error = null;
        try
        {
            if (picked.Count > 0) await Task.Run(() => ProjectCommit.CommitAndPushAll(picked, command.Message.Trim(), Heard, runner), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            log.Error(ex, "Commit and push failed; contained");
            failed++;
            error = ex.Message;
        }
        return new(pushed, nothing, failed, error);
    }

    /// <summary>Commit + push all dirty projects over the roster, each line published as <see cref="LineEvent"/>; the exit code
    /// (<see cref="CommitAllAsync"/>'s, -1 when the roster can't be read or the run itself fails, which is contained and logged).</summary>
    public async Task<int> AllAsync(CommitAllCommand command, CancellationToken ct = default)
    {
        void Line(string line) => Published?.Invoke(LineEvent, new CommitOutputLine(line));
        try
        {
            if (await roster(ct).ConfigureAwait(false) is not { } projects) { Line("The project list isn't loaded yet."); return -1; }
            return await CommitAllAsync(projects, command.Message, Line, workspaceRoot, runner).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Commit + push all failed; contained");
            Line(ex.Message);
            return -1;
        }
    }

    /// <summary>Commit + push every cloned project of <paramref name="projects"/> under one message (M.ORCH-T1590, M.ORCH-T3430;
    /// blank: <see cref="DefaultAllMessage"/>): <see cref="ProjectCommit"/> per project (clean ones report nothing to do), each
    /// result's line to <paramref name="line"/>; 0 when none failed, else 1.</summary>
    public static async Task<int> CommitAllAsync(IEnumerable<RosterProject> projects, string? message, Action<string> line, string? workspaceRoot,
        IProcessRunner? runner = null)
    {
        var cloned = projects.Where(p => !p.NotCloned).DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var failed = 0;
        void Heard(ProjectCommitResult r)
        {
            if (r.Outcome == ProjectCommitOutcome.Failed) failed++;
            line($"{r.Project.Name}: {r.DetailWithTicket}");
        }
        var text = string.IsNullOrWhiteSpace(message) ? DefaultAllMessage : message.Trim();
        await Task.Run(() => ProjectCommit.CommitAndPushAll(cloned, text, Heard, runner, workspaceRoot)).ConfigureAwait(false);
        return failed == 0 ? 0 : 1;
    }
}
