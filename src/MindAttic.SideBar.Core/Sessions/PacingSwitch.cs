namespace MindAttic.SideBar.Sessions;

/// <summary>
/// The machine-wide pacing switch (M.ORCH-T5374). It never changes how CLIs opened later start, which
/// is <see cref="Settings.OrchestratorSettings.NewClisPaced"/>'s (M.ORCH-T5772): off marks only the CLIs open right then <c>/pacing off</c> (their <c>unthrottled-&lt;pid&gt;</c> marks), on clears
/// those marks. The stored <see cref="Settings.OrchestratorSettings.Pacing"/> stays on.
/// </summary>
public static class PacingSwitch
{
    /// <summary>Marks every open Claude CLI /pacing off (<paramref name="on"/> false) or clears every /pacing off mark; the process
    /// ids it changed.</summary>
    public static IReadOnlyList<int> Set(ContextCycler cycler, bool on)
    {
        var changed = new List<int>();
        if (on)
        {
            if (!Directory.Exists(cycler.Directory)) return changed;
            foreach (var f in Directory.EnumerateFiles(cycler.Directory, "unthrottled-*"))
                if (int.TryParse(Path.GetFileName(f)["unthrottled-".Length..], out var pid))
                    try { File.Delete(f); changed.Add(pid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return changed;
        }
        Directory.CreateDirectory(cycler.Directory);
        foreach (var pid in cycler.Load().Select(s => s.Pid).OfType<int>().Distinct().Where(ContextCycler.IsClaude))
        {
            if (cycler.IsUnthrottled(pid)) continue;
            try { File.WriteAllText(Path.Combine(cycler.Directory, "unthrottled-" + pid), DateTime.UtcNow.ToString("o")); changed.Add(pid); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return changed;
    }

    /// <summary>One CLI's own /pacing (M.ORCH-T5466): <paramref name="on"/> clears process <paramref name="pid"/>'s
    /// <c>unthrottled-&lt;pid&gt;</c> mark in <paramref name="directory"/>, off writes it; whether anything changed.</summary>
    public static bool SetOne(string directory, int pid, bool on)
    {
        if (pid <= 0) return false;
        var mark = Path.Combine(directory, "unthrottled-" + pid);
        try
        {
            if (on)
            {
                if (!File.Exists(mark)) return false;
                File.Delete(mark);
                return true;
            }
            if (File.Exists(mark)) return false;
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(mark, DateTime.UtcNow.ToString("o"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
