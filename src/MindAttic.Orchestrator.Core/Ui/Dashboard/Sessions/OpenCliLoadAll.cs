using System.Diagnostics;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>
/// Quick Load All (M.ORCH-T1869) over <see cref="IOpenClis"/> (M.ORCH-T4112), so WPF and UiHost run the same code,
/// <c>cmd.sessions.quickLoadAll</c>: the newer of the last save state and the last run's autosave, restored. Every saved tab not
/// open now comes back (its parked tab resumed, else reopened through the seam), then each CLI gets <c>/quickload</c> on its
/// handoff (else a "carry on"), then its /crossrepo and /allocate as they were; the tab that was on screen is shown again.
/// </summary>
public static class OpenCliLoadAll
{
    /// <summary>How long a reopened CLI is given to come up (<see cref="IOpenCli.Ready"/>) before it's typed into anyway.</summary>
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long is left between two prompts typed into one CLI, and between two looks at a reopened one.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    /// <summary>Handles <see cref="SessionsQuickLoadAllCommand"/> on <paramref name="commands"/> over <paramref name="model"/>'s
    /// open CLIs, read at each run, and tells the person what the run did; false when one is already running.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model) =>
        commands.Handle<SessionsQuickLoadAllCommand, bool>(SessionsQuickLoadAllCommand.Name, async (_, _) =>
        {
            var clis = OpenClis.For(model);
            var result = await RunAsync(model.Sessions, clis);
            if (result.Note == SessionsModel.LoadRunning) return false;
            clis.Notify("Quick Load All", result.Total == 0 ? result.Note : $"{result.Acted} of {result.Total} CLI(s) resumed. {result.Note}");
            return true;
        });

    /// <summary>Runs Quick Load All on <paramref name="clis"/>; one CLI failing never holds the rest up. <paramref name="store"/>
    /// holds the save states (the machine's own by default).
    /// <para>On start (M.ORCH-T2069) it runs with <paramref name="alive"/>, the CLIs whose TermHost outlived the last run: they
    /// never lost their place, so each gets only its /crossrepo and /allocate back (what Quick Save All turned off), never a
    /// /quickload over the work it's still doing, and the tab on screen is left as it is.</para></summary>
    public static async Task<QuickAllResult> RunAsync(SessionsModel sessions, IOpenClis clis, IReadOnlySet<IOpenCli>? alive = null,
        SaveStateStore? store = null, TimeSpan? ready = null, TimeSpan? poll = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(clis);
        if (!sessions.TryBeginLoad()) return new(TimeSpan.Zero, 0, 0, SessionsModel.LoadRunning);
        var clock = Stopwatch.StartNew();
        try
        {
            store ??= new SaveStateStore();
            var state = SaveStateStore.Pick(store.Latest(), clis.Previous);
            if (state is null) return new(clock.Elapsed, 0, 0, "There's no save state yet: Quick Save All makes one.");
            store.MarkLoaded(state);

            var log = OrchestratorLog.For("SaveState");
            var plan = QuickLoadPlan<IOpenCli>.Build(state, alive, clis.OpenOf, tab =>
            {
                // A parked stub of it (M.ORCH-T2073) resumes in its own tab rather than a second tab opening beside it.
                if (clis.ResumeParked(tab) is not { } stub) return null;
                log.Information("Quick Load All: {Title:l}: resumed its parked tab", stub.Name);
                return stub;
            }, tab =>
            {
                var (opened, line) = clis.Reopen(tab);
                log.Information("Quick Load All: {Line:l}", line);
                return opened;
            });
            if (plan.Shown is { } shown && alive is null) clis.Show(shown);

            // Awaited on the caller's context: a host's CLIs are read on the thread the run began on.
            var targets = plan.Targets;
            var sent = await QuickAll.PerRepoAsync(targets, t => t.Tab.Request.Directory, t => ResumeOneAsync(t, ready ?? ReadyTimeout, poll ?? Poll));
            var note = QuickAll.LoadNote(state, plan);
            var resumed = QuickAll.ResumedLines(plan, sent, c => c.Name);
            return new(clock.Elapsed, sent.Count(s => s), targets.Count, note) { Resumed = resumed };
        }
        finally { sessions.EndLoad(); }
    }

    /// <summary>One CLI back where it was: (once a reopened one is up) its handoff loaded, then /crossrepo and /allocate as
    /// saved, each typed as its own prompt (Claude queues one typed while it's busy). True once the first was typed. A CLI that
    /// outlived the last run (M.ORCH-T2069) gets no resume prompt, only the two modes.</summary>
    private static async Task<bool> ResumeOneAsync(QuickLoadTarget<IOpenCli> target, TimeSpan ready, TimeSpan poll)
    {
        var (cli, tab) = (target.Pane, target.Tab);
        try
        {
            if (target.Reopened)
            {
                var deadline = DateTime.UtcNow + ready;
                while (!cli.Ready && !cli.Ended && DateTime.UtcNow < deadline) await Task.Delay(poll);
                await Task.Delay(poll);
            }
            if (cli.Ended) return false;
            if (target.Alive)
            {
                var typed = false;
                foreach (var command in QuickAll.ModeCommands(tab))
                {
                    if (typed) await Task.Delay(poll);
                    typed |= await cli.TypeAsync(command);
                }
                return typed;
            }
            if (!await cli.TypeAsync(SaveStateStore.ResumePrompt(tab))) return false;
            foreach (var command in QuickAll.ModeCommands(tab))
            {
                await Task.Delay(poll);
                await cli.TypeAsync(command);
            }
            await Task.Delay(poll);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("SaveState").Error(ex, "Resuming {Title:l} failed; contained", tab.Request.Title);
            return false;
        }
    }
}
