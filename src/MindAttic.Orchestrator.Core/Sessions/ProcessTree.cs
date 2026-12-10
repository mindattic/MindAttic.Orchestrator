namespace MindAttic.Orchestrator.Sessions;

/// <summary>Parent links between running processes, to tell which Launcher tab a Claude CLI runs in.</summary>
public static class ProcessTree
{
    /// <summary>Whether <paramref name="ancestor"/> started <paramref name="pid"/>, directly or through processes between.</summary>
    public static bool IsAncestor(int ancestor, int pid) => IsAncestor(ancestor, pid, Parents());

    /// <summary>The Claude CLI (claude.exe, claude on Linux and macOS, or claude.exe.old.N once the updater renames it) that started <paramref name="pid"/>,
    /// directly or through processes between, as the gate's <c>cli_pid()</c> finds it; null when none did.</summary>
    public static int? ClaudeAncestor(int pid) => ClaudeAncestor(pid, Processes());

    /// <summary>The same walk over a given pid-to-(parent, exe name) map; it gives up after 8 steps, as the gate does.</summary>
    internal static int? ClaudeAncestor(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> processes)
    {
        for (var i = 0; i < 8 && processes.TryGetValue(pid, out var p) && p.Parent != 0; i++)
        {
            pid = p.Parent;
            if (processes.TryGetValue(pid, out var up) && IsNamed(up.Exe, ClaudeName)) return pid;
        }
        return null;
    }

    /// <summary>Whether <paramref name="host"/> is <paramref name="pid"/> itself or started it (M.ORCH-T3324): a TermHost-hosted
    /// claude.exe is found by the TermHost's own pid (<see cref="HostSessionScanner"/>), which is no ancestor of itself.</summary>
    public static bool IsSelfOrAncestor(int host, int pid, IReadOnlyDictionary<int, int> parents) => host == pid || IsAncestor(host, pid, parents);

    /// <summary>The processes above <paramref name="pid"/>, nearest first (its parent, then that one's), up to 16.</summary>
    public static IReadOnlyList<(int Pid, string Exe)> Ancestors(int pid) => Ancestors(pid, Processes());

    internal static IReadOnlyList<(int Pid, string Exe)> Ancestors(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> processes)
    {
        var result = new List<(int, string)>();
        for (var i = 0; i < 16 && processes.TryGetValue(pid, out var p) && p.Parent != 0 && p.Parent != pid; i++)
        {
            pid = p.Parent;
            if (!processes.TryGetValue(pid, out var up)) break;
            result.Add((pid, up.Exe));
        }
        return result;
    }

    /// <summary>The same walk over a given child-to-parent map; it gives up after 16 steps, so a pid cycle ends.</summary>
    public static bool IsAncestor(int ancestor, int pid, IReadOnlyDictionary<int, int> parents)
    {
        for (var i = 0; i < 16 && parents.TryGetValue(pid, out var parent) && parent != 0; i++)
        {
            if (parent == ancestor) return true;
            pid = parent;
        }
        return false;
    }

    /// <summary>Every running process's parent, by process id, at one moment: for many <see cref="IsAncestor(int, int, IReadOnlyDictionary{int, int})"/>
    /// checks off one snapshot.</summary>
    public static IReadOnlyDictionary<int, int> ParentMap() => Parents();

    private static Dictionary<int, int> Parents() =>Processes().ToDictionary(p => p.Key, p => p.Value.Parent);

    /// <summary>Every running process's parent and exe name, by process id, at one moment.</summary>
    internal static IReadOnlyDictionary<int, (int Parent, string Exe)> Snapshot() => Processes();

    /// <summary>A Claude CLI, or an Orchestrator process that hosts one (M.ORCH-T1671): <see cref="MemoryReclaim"/> never kills
    /// anything under one of these past a working-set trim, since the machine's own automation lives there.</summary>
    /// <summary>Bare names, no <c>.exe</c>, so they match on every OS (M.ORCH-T3953): see <see cref="IsNamed"/>.</summary>
    private static readonly string[] ProtectedRootNames =
        [ClaudeName, "MindAttic.Launcher", "MindAttic.Orchestrator.TermHost",
         Term.AppExes.Wpf, Term.AppExes.LegacyWpf, Term.AppExes.Electron, Term.AppExes.UiHost, Term.AppExes.ChatHost];

    private const string ClaudeName = "claude";

    /// <summary>Whether <paramref name="exe"/> is <paramref name="name"/>: bare (Linux, macOS), with <c>.exe</c>, or with the
    /// suffix the updater adds when it renames one (<c>claude.exe.old.N</c>).</summary>
    internal static bool IsNamed(string exe, string name) =>
        exe.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        && (exe.Length == name.Length || exe.AsSpan(name.Length).StartsWith(".exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="exe"/> is one of <see cref="ProtectedRootNames"/>, the same way
    /// <see cref="ClaudeAncestor(int, IReadOnlyDictionary{int, (int, string)})"/> matches the CLI.</summary>
    internal static bool IsProtectedRootName(string exe) => ProtectedRootNames.Any(r => IsNamed(exe, r));

    /// <summary>Whether <paramref name="pid"/>, or anything above it up to 16 steps, is a protected root: everywhere
    /// <see cref="MemoryReclaim"/>'s foreign trim and kill steps must stop at a trim, or stay off entirely.</summary>
    internal static bool IsProtected(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> processes)
    {
        for (var i = 0; i < 16 && processes.TryGetValue(pid, out var p); i++)
        {
            if (IsProtectedRootName(p.Exe)) return true;
            if (p.Parent == 0 || p.Parent == pid) return false;
            pid = p.Parent;
        }
        return false;
    }

    private static Dictionary<int, (int Parent, string Exe)> Processes() =>
        Platform.Processes.ProcessPlatform.Current.Snapshot().ToDictionary(p => p.Key, p => (p.Value.Parent, p.Value.Name));
}