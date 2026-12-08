namespace MindAttic.Orchestrator.Ui;

/// <summary>
/// A Core area model that publishes one dashboard slice (M.ORCH-T3646): the contract state path it publishes at, its current
/// value and a signal when that value changed. UI-neutral: a host (UiHost's SliceAdapter) reads <see cref="Slice"/> after
/// <see cref="Changed"/>, gathering a burst into one publish, so the model raises it freely, from any thread.
/// </summary>
public interface IUiSliceSource
{
    /// <summary>The state path in the UI contract (<c>OrchestratorStatePaths</c>), e.g. <c>tabs</c>.</summary>
    string StatePath { get; }

    /// <summary>The slice as it is now: a plain record whose JSON matches the path's contract type. Safe from any thread.</summary>
    object Slice();

    /// <summary>Raised after the slice changed.</summary>
    event Action? Changed;
}
