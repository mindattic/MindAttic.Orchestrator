using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Guard;

/// <summary>One thing the guard or a person steering it did: when, what kind (reclaim, thresholds, hold, release, shed), what it
/// said, and the ticket it touched (a shed subagent's), if any.</summary>
public sealed record GuardAction(DateTime AtUtc, string Kind, string Text, string? TicketId = null);

/// <summary>The guard slice (M.ORCH-T3877): whether the guard is on, its level and the reading it judged (null while off or
/// unreadable) and why, whether it's dormant (RAM in use under its start line), its lines, how many more subagents fit, what is
/// held back now, whether new work is held by hand (the master /allocate switch off), and its last actions newest first.</summary>
public sealed record GuardSlice(bool Enabled, MemoryLevel? Level, MemoryReading? Reading, string Why, bool Dormant, MemoryLines Lines,
    int? Fits, IReadOnlyList<string> Held, bool HeldByHand, IReadOnlyList<GuardAction> Actions)
{
    public static GuardSlice Empty { get; } = new(true, null, null, "", true, MemoryLines.Of(new OrchestratorSettings()), null, [], false, []);
}

/// <summary>
/// The memory guard as UiHost publishes it at guard (M.ORCH-T3877): <see cref="MemoryGuard.Shared"/>'s judgment and reading, what
/// it holds back at its level, and the actions taken through it, read every <see cref="Every"/> while something listens. Its
/// rules are <see cref="MemoryGuard"/>'s and <see cref="NodeAdmission"/>'s; this shows them and steers what exists
/// (<see cref="GuardCommands"/>).
/// </summary>
public sealed class GuardModel(JsonStore store, Func<OrchestratorSettings, DateTime, MemoryState?>? observe = null) : IUiSliceSource
{
    /// <summary>How many actions the slice keeps.</summary>
    public const int KeepActions = 20;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, GuardModel> Owned = [];

    /// <summary><paramref name="model"/>'s one guard model over its store; made on first use.</summary>
    public static GuardModel For(DashboardModel model) => Owned.GetValue(model, m => new(m.Store));

    private readonly Lock gate = new();
    private readonly List<GuardAction> actions = [];
    private GuardSlice current = GuardSlice.Empty;
    private Action? changed;
    private Timer? timer;

    /// <summary>How often a listened-to model reads again.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The clock (a test's fake one).</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>The store whose settings the guard judges by and the commands write.</summary>
    public JsonStore Store => store;

    /// <summary>The slice as last worked out.</summary>
    public GuardSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Guard;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after the slice changed; the first listener starts the reads and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                timer ??= new Timer(_ => Tick(), null, TimeSpan.Zero, Every);
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                timer?.Dispose();
                timer = null;
            }
        }
    }

    /// <summary>Keeps <paramref name="action"/> first among the last actions and works the slice out again.</summary>
    public void Record(GuardAction action)
    {
        lock (gate)
        {
            actions.Insert(0, action);
            if (actions.Count > KeepActions) actions.RemoveRange(KeepActions, actions.Count - KeepActions);
        }
        Tick();
    }

    /// <summary>Reads the guard and works the slice out, raising <see cref="Changed"/> when it differs. Never throws.</summary>
    public GuardSlice Tick()
    {
        try
        {
            var now = Clock();
            var settings = store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
            var memory = (observe ?? MemoryGuard.Shared.Observe)(settings, now);
            if (MemoryGuard.Shared.LastReclaim is { Note: { } note } reclaim) Keep(new(reclaim.StartedUtc, "reclaim", note));
            foreach (var shed in GuardSheds.Load(store)) Keep(GuardSheds.Action(shed));
            IReadOnlyList<GuardAction> kept;
            lock (gate) kept = [.. actions];
            var next = Of(settings, memory, kept);
            if (!Same(Interlocked.Exchange(ref current, next), next)) changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("MemoryGuard").Warning(ex, "The guard slice couldn't be read");
        }
        return Current;
    }

    private void Keep(GuardAction action)
    {
        lock (gate)
        {
            if (actions.Any(a => a.Kind == action.Kind && a.AtUtc == action.AtUtc)) return;
            actions.Insert(0, action);
            actions.Sort((a, b) => b.AtUtc.CompareTo(a.AtUtc));
            if (actions.Count > KeepActions) actions.RemoveRange(KeepActions, actions.Count - KeepActions);
        }
    }

    private static bool Same(GuardSlice a, GuardSlice b) =>
        a with { Held = [], Actions = [] } == b with { Held = [], Actions = [] } && a.Held.SequenceEqual(b.Held) && a.Actions.SequenceEqual(b.Actions);

    /// <summary>The slice for <paramref name="memory"/> judged under <paramref name="settings"/>, with <paramref name="actions"/>.</summary>
    public static GuardSlice Of(OrchestratorSettings settings, MemoryState? memory, IReadOnlyList<GuardAction> actions) =>
        new(settings.MemoryGuard, memory?.Level, memory?.Reading, memory?.Why ?? (settings.MemoryGuard ? "No reading yet" : "The memory guard is off"),
            memory?.Reading is not { } r || r.Dormant(settings), MemoryLines.Of(settings),
            memory?.Reading is { } reading ? memory.Level == MemoryLevel.Ok ? MemoryGuard.Fits(reading, settings) : 0 : null,
            Held(memory?.Level, !settings.Allocate), !settings.Allocate, actions);

    /// <summary>What is held back at <paramref name="level"/>, each level holding what the one before it does and more, then new
    /// work held by hand.</summary>
    public static IReadOnlyList<string> Held(MemoryLevel? level, bool byHand)
    {
        var held = new List<string>();
        if (level >= MemoryLevel.Tight) held.Add("New subagents, CLIs and test runs don't start");
        if (level >= MemoryLevel.Critical) held.Add("The newest /allocate subagent is stopped each minute, its ticket requeued");
        if (level >= MemoryLevel.Emergency) held.Add("Every agent's tool calls are refused");
        if (byHand) held.Add("New work held by hand (/allocate paused globally)");
        return held;
    }
}
