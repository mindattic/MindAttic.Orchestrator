using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>A CLI the Foreman closed to free its memory (M.ORCH-T5558), with all that brings it back on its conversation.</summary>
public sealed record ParkedCli
{
    /// <summary>The CliHost session it ran in, which its sidebar row keeps as its id.</summary>
    public required string Id { get; init; }
    /// <summary>What its row is called.</summary>
    public required string Title { get; init; }
    /// <summary>The login it was on (its email).</summary>
    public string? Login { get; init; }
    /// <summary>The repos it was given work from.</summary>
    public IReadOnlyList<string> Repos { get; init; } = [];
    /// <summary>The Claude session it resumes.</summary>
    public required string SessionId { get; init; }
    /// <summary>What starts it again, <c>--resume</c> included.</summary>
    public required PaneRequest Request { get; init; }
    /// <summary>When it was parked.</summary>
    public DateTime ParkedUtc { get; init; }
    /// <summary>Since when it had been idle.</summary>
    public DateTime IdleSinceUtc { get; init; }
}

/// <summary>
/// The CLIs parked on this machine (M.ORCH-T5558), one <c>terms\&lt;id&gt;.parked</c> file each beside the session registry, so the
/// daemon that parks a CLI and the UiHost that shows its row share them. Resuming one first takes its file (an atomic rename), so a
/// click and the Foreman never both start the same conversation; a start that failed puts it back.
/// </summary>
public static class ParkedClis
{
    /// <summary>A parked CLI's file extension, and what is added to it while it is being resumed.</summary>
    public const string Extension = ".parked", Taken = ".resuming";

    /// <summary>A file taken this long ago was left by a process that ended while resuming it.</summary>
    private static readonly TimeSpan TakenLife = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Raised in the process that resumed or dropped one.</summary>
    public static event Action? Changed;

    private static string DirectoryOf(string? directory) => directory ?? TermSessions.DefaultDirectory;

    private static string PathOf(string id, string? directory) => Path.Combine(DirectoryOf(directory), TermProtocol.Sanitize(id) + Extension);

    /// <summary>Keeps <paramref name="cli"/>; false when it couldn't be written, and then it must not be closed.</summary>
    public static bool Write(ParkedCli cli, string? directory = null)
    {
        var path = PathOf(cli.Id, directory);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Directory.CreateDirectory(DirectoryOf(directory));
            File.WriteAllText(temp, JsonSerializer.Serialize(cli, Json), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try { File.Delete(temp); } catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    /// <summary>Every parked CLI, the longest parked first; one that can't be read is left out. Never throws.</summary>
    public static IReadOnlyList<ParkedCli> All(string? directory = null)
    {
        var dir = DirectoryOf(directory);
        try
        {
            if (!Directory.Exists(dir)) return [];
            foreach (var left in Directory.GetFiles(dir, "*" + Extension + Taken))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(left) > TakenLife)
                    try { File.Move(left, left[..^Taken.Length]); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return [.. Directory.GetFiles(dir, "*" + Extension).Select(Read).OfType<ParkedCli>().OrderBy(p => p.ParkedUtc)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The parked CLI <paramref name="id"/>; null when there is none.</summary>
    public static ParkedCli? Get(string id, string? directory = null) => string.IsNullOrWhiteSpace(id) ? null : Read(PathOf(id, directory));

    private static ParkedCli? Read(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ParkedCli>(File.ReadAllText(path), Json) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>Drops <paramref name="id"/>'s row for good; its conversation stays in Claude's own history. False when there is none.</summary>
    public static bool Forget(string id, string? directory = null)
    {
        if (Get(id, directory) is null) return false;
        try { File.Delete(PathOf(id, directory)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Starts parked CLI <paramref name="id"/> again through <paramref name="start"/> and answers its new session id. Throws
    /// <see cref="InvalidOperationException"/> with why when it can't, and then it stays parked. A conversation that is open already
    /// is answered with the session it is open in, never started twice.</summary>
    /// <param name="openIn">The live session a Claude session is open in, if any (seam; the badges by default).</param>
    public static string Resume(string id, Func<PaneRequest, string> start, string? directory = null, Func<string, string?>? openIn = null)
    {
        var path = PathOf(id, directory);
        if (TermSessions.Get(id, directory) is not null) throw new InvalidOperationException("it still runs");
        var taken = path + Taken;
        ParkedCli cli;
        try
        {
            File.Move(path, taken);
            File.SetLastWriteTimeUtc(taken, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("it isn't parked, or is being resumed already", ex); }
        try
        {
            cli = Read(taken) ?? throw new InvalidOperationException("what was kept of it can't be read");
            var now = (openIn ?? OpenIn)(cli.SessionId) ?? start(cli.Request);
            try { File.Delete(taken); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { OrchestratorLog.For("Foreman").Warning(ex, "Couldn't delete {Path:l}", taken); }
            Changed?.Invoke();
            return now;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { if (File.Exists(taken)) File.Move(taken, path); }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException) { }
            if (ex is InvalidOperationException) throw;
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private static string? OpenIn(string sessionId)
    {
        var live = TermSessions.Enumerate().Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TermActivity.Read(DateTime.UtcNow).Where(b => live.Contains(b.Key) && string.Equals(b.Value.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
            .Select(b => b.Key).FirstOrDefault();
    }
}
