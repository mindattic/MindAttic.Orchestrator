using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MindAttic.SideBar.Sessions;

/// <summary>What one crash or reboot cut off (M.ORCH-T5769): the tabs whose CliHost died with it, kept until somebody says the
/// recovery is done.</summary>
public sealed record Recovery
{
    /// <summary>Its number, the N of <c>recovery.N.json</c>: given once, never shifted.</summary>
    public required int Number { get; init; }

    /// <summary>When it was opened (UTC): the first start after the crash.</summary>
    public DateTime OpenedUtc { get; init; }

    /// <summary>When it was signed off (UTC); null while it is open.</summary>
    public DateTime? SignedOffUtc { get; init; }

    /// <summary>The last state saved before the crash, only its lost tabs.</summary>
    public required RestoreState State { get; init; }
}

/// <summary>
/// The recoveries kept beside the session-restore files (M.ORCH-T5769), <c>recovery.N.json</c>. The autosaves
/// (<see cref="SessionRestoreStore"/>) shift up a number at every start and the sixth is deleted, so a few restarts after a crash
/// lost the list of what to reopen; a recovery's number and content stay. Only one is open at a time: until it is signed off
/// (<see cref="SignOff"/>) no new one is written, so a start that half worked can't replace the list it was working from.
/// </summary>
public sealed class RecoveryStore(string? directory = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Where they are kept: the session-restore folder unless one is passed.</summary>
    public string Directory { get; } = directory ?? new SessionRestoreStore().Directory;

    /// <summary>Recovery <paramref name="number"/>'s file.</summary>
    public string PathOf(int number) => Path.Combine(Directory, $"recovery.{number}.json");

    /// <summary>The open recovery (the newest, should there be two); null when every one is signed off. Throws
    /// <see cref="InvalidDataException"/> on one that can't be read, which is never taken for signed off.</summary>
    public Recovery? Open() => Numbers().OrderDescending().Select(Read).FirstOrDefault(r => r.SignedOffUtc is null);

    /// <summary>Opens a recovery for <paramref name="lost"/> and returns it; null, writing nothing, while another is open.</summary>
    public Recovery? Begin(RestoreState lost)
    {
        ArgumentNullException.ThrowIfNull(lost);
        if (Open() is not null) return null;
        var recovery = new Recovery { Number = Numbers().DefaultIfEmpty(0).Max() + 1, OpenedUtc = DateTime.UtcNow, State = lost };
        Write(recovery);
        return recovery;
    }

    /// <summary>Marks <paramref name="recovery"/> done; its file stays.</summary>
    public Recovery SignOff(Recovery recovery)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        var done = recovery with { SignedOffUtc = DateTime.UtcNow };
        Write(done);
        return done;
    }

    /// <summary>Rewrites <paramref name="recovery"/>'s file, through a temp file so a crash mid-write leaves the last whole one.</summary>
    public void Write(Recovery recovery)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        System.IO.Directory.CreateDirectory(Directory);
        var temp = PathOf(recovery.Number) + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(recovery, Json), new UTF8Encoding(false));
        File.Move(temp, PathOf(recovery.Number), overwrite: true);
    }

    private Recovery Read(int number)
    {
        try { return JsonSerializer.Deserialize<Recovery>(File.ReadAllText(PathOf(number)), Json) ?? throw new JsonException("empty"); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"{PathOf(number)} can't be read: {ex.Message}", ex);
        }
    }

    private List<int> Numbers() => !System.IO.Directory.Exists(Directory) ? [] :
        [.. System.IO.Directory.EnumerateFiles(Directory, "recovery.*.json")
            .Select(f => Regex.Match(Path.GetFileName(f), @"^recovery\.(\d{1,9})\.json$", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];
}
