using System.Runtime.InteropServices;

namespace MindAttic.Orchestrator.Activity;

/// <summary>
/// This machine's disks as physical volumes (M.ORCH-T2771). A drive letter mapped onto a folder (setup's legacy D: and R:,
/// <c>subst</c>, a DefineDosDevice mapping) isn't a disk: Windows reports it as a fixed drive with its host volume's free space, so
/// omni showed a D: and an R: that weren't there. <see cref="Fold"/> makes each such letter an alias of the volume it lives on, and
/// letters that are one volume (the same volume ID) one entry.
/// </summary>
public static partial class DiskVolumes
{
    /// <summary>One drive letter as read: its DOS device target (<c>\Device\HarddiskVolume3</c> for a disk, <c>\??\C:\MindAttic-D</c>
    /// for a mapped folder), its volume ID (<c>\\?\Volume{guid}\</c>, null when it has none), and its space and label.</summary>
    public sealed record Letter(string Name, string? DosTarget, string? VolumeId, long Free, long Size, string? Label);

    /// <summary>One physical volume: its first letter ("C:"), its ID, the other letters that are it or are folders on it, and its
    /// free and total bytes and label.</summary>
    public sealed record Volume(string Letter, string Id, IReadOnlyList<string> Aliases, long Free, long Size, string? Label);

    /// <summary>The letter a mapped drive's DOS target lives on ("C:" for <c>\??\C:\MindAttic-D</c>); null when the target isn't
    /// a mapped folder on a lettered drive (a disk, or a network path).</summary>
    public static string? HostLetter(string? dosTarget)
    {
        if (dosTarget is null || !dosTarget.StartsWith(@"\??\", StringComparison.Ordinal)) return null;
        var path = dosTarget[4..];
        return path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? char.ToUpperInvariant(path[0]) + ":" : null;
    }

    /// <summary>Whether <paramref name="dosTarget"/> maps a drive letter onto a folder rather than a disk.</summary>
    public static bool IsMapped(string? dosTarget) => dosTarget?.StartsWith(@"\??\", StringComparison.Ordinal) == true;

    /// <summary><paramref name="letters"/> as volumes: a mapped letter joins the volume of the letter it lives on (followed through
    /// mappings of mappings) and is dropped when that isn't one of <paramref name="letters"/>; letters with the same volume ID are
    /// one volume, named by its first unmapped letter. A letter with no volume ID is its own volume.</summary>
    public static IReadOnlyList<Volume> Fold(IEnumerable<Letter> letters)
    {
        var byName = new Dictionary<string, Letter>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in letters) byName.TryAdd(Name(l.Name), l with { Name = Name(l.Name) });

        Letter? Disk(Letter l)
        {
            for (var hops = 0; hops < byName.Count && IsMapped(l.DosTarget); hops++)
            {
                if (HostLetter(l.DosTarget) is not { } host || !byName.TryGetValue(host, out var next)) return null;
                l = next;
            }
            return IsMapped(l.DosTarget) ? null : l;
        }

        var volumes = new List<(Letter Disk, List<string> Aliases)>();
        foreach (var l in byName.Values.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (Disk(l) is not { } disk) continue;
            var id = Id(disk);
            var at = volumes.FindIndex(v => string.Equals(Id(v.Disk), id, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                volumes.Add((disk, []));
                at = volumes.Count - 1;
            }
            if (!string.Equals(volumes[at].Disk.Name, l.Name, StringComparison.OrdinalIgnoreCase)) volumes[at].Aliases.Add(l.Name);
        }
        return [.. volumes.Select(v => new Volume(v.Disk.Name, Id(v.Disk), v.Aliases, v.Disk.Free, v.Disk.Size, v.Disk.Label))];
    }

    /// <summary>This machine's ready local volumes (fixed or removable, as <see cref="DiskWatch.LocalRoots"/>), folded.</summary>
    public static IReadOnlyList<Volume> Here()
    {
        var letters = new List<Letter>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        foreach (var d in drives)
            try
            {
                if (!DiskWatch.IsLocal(d.DriveType) || !d.IsReady) continue;
                var name = Name(d.Name);
                letters.Add(new(name, DosTarget(name), VolumeId(d.RootDirectory.FullName), d.AvailableFreeSpace, d.TotalSize,
                    string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return Fold(letters);
    }

    private static string Name(string root) => root.TrimEnd('\\', '/').ToUpperInvariant();

    private static string Id(Letter l) => l.VolumeId ?? l.Name;

    private static string? DosTarget(string letter)
    {
        var buffer = new char[1024];
        var n = QueryDosDevice(letter, buffer, (uint)buffer.Length);
        var end = Array.IndexOf(buffer, '\0');
        return n == 0 ? null : new string(buffer, 0, end < 0 ? (int)n : end);
    }

    private static string? VolumeId(string root)
    {
        var buffer = new char[64];
        if (!GetVolumeNameForVolumeMountPoint(root, buffer, (uint)buffer.Length)) return null;
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint QueryDosDevice(string deviceName, [Out] char[] targetPath, uint max);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint length);
}
