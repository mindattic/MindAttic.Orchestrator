namespace MindAttic.Orchestrator.Ui;

/// <summary>
/// A slice whose value whoever works it out sets (M.ORCH-T3772): for a model that publishes more than one slice, or one it is
/// handed rather than one it keeps. <see cref="Set"/> raises <see cref="Changed"/> on the caller's thread unless the value is equal.
/// </summary>
public sealed class UiSliceValue<T>(string statePath, T initial) : IUiSliceSource where T : class
{
    private T value = initial;

    /// <inheritdoc />
    public string StatePath { get; } = statePath;

    /// <summary>The value last set.</summary>
    public T Value => Volatile.Read(ref value);

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Makes <paramref name="next"/> the value, raising <see cref="Changed"/> when it differs.</summary>
    public void Set(T next)
    {
        if (Equals(Interlocked.Exchange(ref value, next), next)) return;
        Changed?.Invoke();
    }

    object IUiSliceSource.Slice() => Value;
}
