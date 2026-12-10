using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// Moves an install from the WPF dashboard's old name, <c>MindAttic.Orchestrator.Desktop.exe</c>, to <see cref="Installer.ExeName"/>
/// (M.ORCH-T3636): every shortcut and scheduled task that starts the old exe is pointed at the new one beside it, and the old exe's
/// files are removed. <see cref="Plan"/> decides, from what it is shown, and touches nothing; <see cref="Run"/> reads the machine,
/// plans and carries the plan out. Nothing is planned until the new exe is in place, and a second run finds nothing left to do.
/// </summary>
public static class LegacyExeMigration
{
    /// <summary>The old exe's file name.</summary>
    public const string OldExeName = Term.AppExes.LegacyWpf + ".exe";

    /// <summary>The files a framework-dependent or self-contained build of the old exe leaves in the install folder.</summary>
    public static readonly IReadOnlyList<string> OldFileNames =
        [.. new[] { ".exe", ".dll", ".pdb", ".deps.json", ".runtimeconfig.json" }.Select(ext => Term.AppExes.LegacyWpf + ext)];

    /// <summary>A shortcut file as read: its target, arguments, working folder and icon (<c>path,index</c>).</summary>
    public sealed record Shortcut(string Path, string Target, string Arguments, string WorkingDirectory, string IconLocation);

    /// <summary>A scheduled task's exec action: the task's full path (<c>\Folder\Name</c>), and the program it runs.</summary>
    public sealed record ScheduledTask(string Name, string ActionPath, string Arguments);

    /// <summary>One thing the migration does.</summary>
    public abstract record Step;

    /// <summary>Points <paramref name="Shortcut"/> at <paramref name="Target"/> and shows <paramref name="IconLocation"/>; its
    /// arguments and working folder stay as they are.</summary>
    public sealed record RewriteShortcut(Shortcut Shortcut, string Target, string IconLocation) : Step;

    /// <summary>Registers <paramref name="Task"/> again with its action running <paramref name="ActionPath"/>.</summary>
    public sealed record ReregisterTask(ScheduledTask Task, string ActionPath) : Step;

    /// <summary>Deletes the old exe's file at <paramref name="Path"/>.</summary>
    public sealed record DeleteFile(string Path) : Step;

    /// <summary>
    /// What moves the install in <paramref name="installDir"/> off the old exe: each shortcut whose target or icon is the old exe
    /// rewritten to the new one, each task whose action runs it re-registered, and each of <see cref="OldFileNames"/> there deleted.
    /// Nothing at all while the new exe isn't there (<paramref name="fileExists"/>), and no file is deleted while
    /// <paramref name="oldExeRunning"/>: an old dashboard still up is waited out, and its files go on a later run.
    /// </summary>
    public static IReadOnlyList<Step> Plan(string installDir, IEnumerable<Shortcut> shortcuts, IEnumerable<ScheduledTask> scheduledTasks,
        Func<string, bool>? fileExists = null, bool oldExeRunning = false)
    {
        fileExists ??= File.Exists;
        var oldExe = Path.Combine(installDir, OldExeName);
        var newExe = Path.Combine(installDir, Installer.ExeName);
        if (!fileExists(newExe)) return [];
        var steps = new List<Step>();
        foreach (var link in shortcuts)
        {
            var (iconPath, iconIndex) = SplitIcon(link.IconLocation);
            var targetIsOld = Installer.SamePath(link.Target, oldExe);
            var iconIsOld = Installer.SamePath(iconPath, oldExe);
            if (targetIsOld || iconIsOld)
                steps.Add(new RewriteShortcut(link, targetIsOld ? newExe : link.Target, iconIsOld ? $"{newExe},{iconIndex}" : link.IconLocation));
        }
        foreach (var task in scheduledTasks)
            if (Installer.SamePath(task.ActionPath, oldExe))
                steps.Add(new ReregisterTask(task, newExe));
        if (!oldExeRunning)
            foreach (var name in OldFileNames)
                if (Path.Combine(installDir, name) is var file && fileExists(file))
                    steps.Add(new DeleteFile(file));
        return steps;
    }

    private static (string Path, string Index) SplitIcon(string iconLocation)
    {
        var comma = iconLocation.LastIndexOf(',');
        return comma < 0 ? (iconLocation, "0") : (iconLocation[..comma], iconLocation[(comma + 1)..]);
    }

    /// <summary>Test seam: reads the machine's shortcuts and scheduled tasks. Tests replace it so an install into a temp folder never
    /// walks the real Start menu or Task Scheduler; restore <see cref="DefaultFind"/> afterwards.</summary>
    internal static Func<(IReadOnlyList<Shortcut> Shortcuts, IReadOnlyList<ScheduledTask> Tasks)> Find = DefaultFind;

    internal static (IReadOnlyList<Shortcut> Shortcuts, IReadOnlyList<ScheduledTask> Tasks) DefaultFind() => (FindShortcuts(), FindTasks());

    /// <summary>
    /// Plans and carries out the migration of <paramref name="installDir"/>, after the new exe is copied in. Never stops anything:
    /// an old dashboard still running there (the installer has already asked it to exit) keeps its files until a later run, and a
    /// TermHost, under its own folder and exe name, is never among them. Returns what it did, or null when there was nothing. Never throws.
    /// </summary>
    public static string? Run(string installDir)
    {
        var log = OrchestratorLog.For("Installer");
        IReadOnlyList<Step> steps;
        try
        {
            var (shortcuts, tasks) = Find();
            steps = Plan(installDir, shortcuts, tasks, oldExeRunning: OldExeRunning(installDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            log.Warning(ex, "Reading the shortcuts and tasks to move off {Exe:l} failed; contained", OldExeName);
            return null;
        }
        int links = 0, tasksDone = 0, files = 0;
        foreach (var step in steps)
        {
            try
            {
                switch (step)
                {
                    case RewriteShortcut s: SaveShortcut(s); links++; break;
                    case ReregisterTask t: Reregister(t); tasksDone++; break;
                    case DeleteFile d: File.Delete(d.Path); files++; break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or ArgumentException)
            {
                log.Warning(ex, "Moving off {Exe:l} failed at {Step}; the next install tries again", OldExeName, step);
            }
        }
        return links + tasksDone + files == 0 ? null
            : $"moved off {OldExeName}: {links} shortcut(s) rewritten, {tasksDone} task(s) re-registered, {files} old file(s) removed";
    }

    private static bool OldExeRunning(string installDir)
    {
        var oldExe = Path.Combine(installDir, OldExeName);
        foreach (var p in Process.GetProcessesByName(Term.AppExes.LegacyWpf))
        {
            try { if (p.MainModule?.FileName is { } path && Installer.SamePath(path, oldExe)) return true; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
            finally { p.Dispose(); }
        }
        return false;
    }

    /// <summary>The desktop, Start menu and Startup shortcuts, the user's and every user's.</summary>
    private static List<Shortcut> FindShortcuts()
    {
        var found = new List<Shortcut>();
        if (!OperatingSystem.IsWindows() || Type.GetTypeFromProgID("WScript.Shell") is not { } shellType) return found;
        dynamic shell = Activator.CreateInstance(shellType)!;
        var places = new (Environment.SpecialFolder Folder, SearchOption Depth)[]
        {
            (Environment.SpecialFolder.DesktopDirectory, SearchOption.TopDirectoryOnly),
            (Environment.SpecialFolder.CommonDesktopDirectory, SearchOption.TopDirectoryOnly),
            (Environment.SpecialFolder.Programs, SearchOption.AllDirectories),
            (Environment.SpecialFolder.CommonPrograms, SearchOption.AllDirectories),
            (Environment.SpecialFolder.Startup, SearchOption.TopDirectoryOnly),
            (Environment.SpecialFolder.CommonStartup, SearchOption.TopDirectoryOnly),
        };
        foreach (var (folder, depth) in places)
        {
            var dir = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.GetFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = depth == SearchOption.AllDirectories, IgnoreInaccessible = true }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var path in files)
            {
                try
                {
                    dynamic link = shell.CreateShortcut(path);
                    found.Add(new Shortcut(path, (string)link.TargetPath, (string)link.Arguments, (string)link.WorkingDirectory, (string)link.IconLocation));
                }
                catch (COMException) { }
            }
        }
        return found;
    }

    /// <summary>Every scheduled task's exec actions, outside Windows' own <c>\Microsoft</c> folder.</summary>
    private static List<ScheduledTask> FindTasks()
    {
        var found = new List<ScheduledTask>();
        if (!OperatingSystem.IsWindows() || Type.GetTypeFromProgID("Schedule.Service") is not { } type) return found;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        var folders = new Stack<dynamic>();
        folders.Push(service.GetFolder(@"\"));
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            try
            {
                foreach (var sub in folder.GetFolders(0))
                    if (!string.Equals((string)sub.Path, @"\Microsoft", StringComparison.OrdinalIgnoreCase)) folders.Push(sub);
                foreach (var task in folder.GetTasks(1))
                    foreach (var action in task.Definition.Actions)
                        if ((int)action.Type == 0)
                            found.Add(new ScheduledTask((string)task.Path, Environment.ExpandEnvironmentVariables(((string)action.Path).Trim('"')), (string)(action.Arguments ?? "")));
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }
        }
        return found;
    }

    private static void SaveShortcut(RewriteShortcut step)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Shortcuts are Windows-only");
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell isn't registered");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(step.Shortcut.Path);
        link.TargetPath = step.Target;
        link.IconLocation = step.IconLocation;
        link.Save();
    }

    private static void Reregister(ReregisterTask step)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Scheduled tasks are Windows-only");
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler isn't available");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        var name = step.Task.Name;
        var cut = name.LastIndexOf('\\');
        dynamic folder = service.GetFolder(cut <= 0 ? @"\" : name[..cut]);
        dynamic task = folder.GetTask(name[(cut + 1)..]);
        dynamic definition = task.Definition;
        foreach (var action in definition.Actions)
            if ((int)action.Type == 0 && Installer.SamePath(Environment.ExpandEnvironmentVariables(((string)action.Path).Trim('"')), step.Task.ActionPath))
                action.Path = step.ActionPath;
        // 6 = create or update; the task's own principal and logon type are kept.
        folder.RegisterTaskDefinition(name[(cut + 1)..], definition, 6, null, null, definition.Principal.LogonType);
    }
}
