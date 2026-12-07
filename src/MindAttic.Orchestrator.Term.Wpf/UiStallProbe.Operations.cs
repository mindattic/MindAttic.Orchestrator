using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// Names a dispatcher operation no <see cref="Doing"/> labels (M.ORCH-T2934) by the method it runs: a BeginInvoke's own
/// delegate, or for an await's continuation (posted by the dispatcher's SynchronizationContext with the state machine's MoveNext
/// as its state) the async method it resumes. WPF keeps the delegate in private fields, read here by reflection off the UI
/// thread and only while a stall is in progress; when they can't be read the stall keeps its priority-only name.
/// </summary>
public sealed partial class UiStallProbe
{
    private static readonly FieldInfo? MethodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? ArgsField = typeof(DispatcherOperation).GetField("_args", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static string? OperationName(DispatcherOperation? operation)
    {
        if (operation is null || MethodField?.GetValue(operation) is not Delegate method) return null;
        try
        {
            // A posted callback whose state is itself a delegate (an await's continuation, a SendOrPostCallback) runs that one;
            // a timer's tick (WPF's Restart lambda, with the timer as its state) runs the timer's Tick handlers.
            var args = ArgsField?.GetValue(operation);
            if ((args ?? method.Target) is DispatcherTimer timer) return TimerName(timer);
            return args is Delegate inner ? Describe(inner) : Describe(method);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static readonly FieldInfo? TickField = typeof(DispatcherTimer).GetField(nameof(DispatcherTimer.Tick), BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>"DispatcherTimer tick: MainWindow..ctor lambda (Interval 00:00:05)", naming each of the timer's Tick handlers.</summary>
    internal static string TimerName(DispatcherTimer timer)
    {
        var handlers = (TickField?.GetValue(timer) as Delegate)?.GetInvocationList().Select(Describe).ToArray() ?? [];
        var names = handlers.Length == 0 ? "no handler" : string.Join(", ", handlers);
        return $"DispatcherTimer tick: {names} (Interval {timer.Interval})";
    }

    private static string Describe(Delegate method)
    {
        if (method.Target?.GetType() is { IsGenericType: true } box
            && box.GetGenericArguments().FirstOrDefault(typeof(IAsyncStateMachine).IsAssignableFrom) is { } machine)
            return $"resuming {Outer(machine).Name}.{Generated(machine.Name)}";
        var declaring = method.Method.DeclaringType;
        return declaring is null ? method.Method.Name : $"{Outer(declaring).Name}.{Generated(method.Method.Name)}";
    }

    /// <summary>The user type a compiler-generated one (a closure, a state machine) is nested in.</summary>
    private static Type Outer(Type type)
    {
        while (type.Name.StartsWith('<') && type.DeclaringType is { } parent) type = parent;
        return type;
    }

    /// <summary>"RefreshAsync" from "&lt;RefreshAsync&gt;d__12", "Ctor lambda" from "&lt;.ctor&gt;b__4_0"; other names as they are.</summary>
    private static string Generated(string name)
    {
        var close = name.IndexOf('>');
        if (!name.StartsWith('<') || close < 1) return name;
        var inner = name[1..close];
        return name.AsSpan(close + 1).StartsWith("b__") ? $"{inner} lambda" : inner;
    }
}
