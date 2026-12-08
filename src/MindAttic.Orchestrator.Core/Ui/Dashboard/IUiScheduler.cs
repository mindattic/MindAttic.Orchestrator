namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// Where the dashboard model's work that touches its shown state runs (M.ORCH-T3679): the WPF dispatcher in the desktop app,
/// one ordered thread-pool queue in UiHost. Core models post to it instead of reaching for a Dispatcher, so they run without WPF.
/// </summary>
public interface IUiScheduler
{
    /// <summary>Queues <paramref name="work"/> after what is already queued.</summary>
    void Post(Action work);

    /// <summary>Queues <paramref name="work"/> behind input and rendering: for what can wait, such as showing a background read.</summary>
    void PostIdle(Action work);
}
