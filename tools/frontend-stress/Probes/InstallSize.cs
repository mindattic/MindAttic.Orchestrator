namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>One folder frontends are installed in: its files without the host folders inside it. Frontends installed side
/// by side share one folder and one row.</summary>
public sealed record InstallFolder(string Folder, IReadOnlyList<string> Frontends, bool Installed, long Bytes, int Files);

/// <summary>The hosts' folders found inside the frontends' folders, each counted once however many frontends hold it.</summary>
public sealed record InstallSizes(IReadOnlyList<InstallFolder> Folders, IReadOnlyList<string> HostFolders, long HostBytes, int HostFiles);

/// <summary>The installed size of each frontend's folder (M.ORCH-T4268). A subfolder holding a host's image is a host's and
/// is totalled apart, once; a host whose image sits in the frontend's own folder can't be told from it and stays in its
/// size.</summary>
public static class InstallSize
{
    static readonly EnumerationOptions Everything = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public static InstallSizes Measure(StressOptions options)
    {
        var images = options.Hosts.Select(h => h.Image).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hostFolders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var hostFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<InstallFolder>();

        foreach (var group in options.Frontends.GroupBy(FolderOf, StringComparer.OrdinalIgnoreCase))
        {
            var names = group.Select(f => f.Name).ToList();
            if (!group.Any(f => File.Exists(StressOptions.ExePath(f))))
            {
                folders.Add(new InstallFolder(group.Key, names, false, 0, 0));
                continue;
            }

            var files = new DirectoryInfo(group.Key).EnumerateFiles("*", Everything).ToList();
            var hosts = files
                .Where(f => images.Contains(f.Name) && !string.Equals(f.DirectoryName, group.Key, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.DirectoryName! + Path.DirectorySeparatorChar)
                .ToList();
            hostFolders.UnionWith(hosts);

            long bytes = 0;
            var count = 0;
            foreach (var file in files)
            {
                if (hosts.Any(h => file.FullName.StartsWith(h, StringComparison.OrdinalIgnoreCase))) hostFiles[file.FullName] = file.Length;
                else { bytes += file.Length; count++; }
            }
            folders.Add(new InstallFolder(group.Key, names, true, bytes, count));
        }
        return new InstallSizes(folders, [.. hostFolders], hostFiles.Values.Sum(), hostFiles.Count);
    }

    static string FolderOf(FrontendOptions frontend) =>
        Path.GetDirectoryName(Path.GetFullPath(StressOptions.ExePath(frontend))) ?? "";
}
