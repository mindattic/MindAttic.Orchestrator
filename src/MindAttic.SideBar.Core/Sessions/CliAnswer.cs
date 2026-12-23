using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>What became of an answer or a quick reply.</summary>
public enum KeysOutcome
{
    /// <summary>Its keys were written to the CLI's host.</summary>
    Sent,
    /// <summary>Nothing was typed, nor will be.</summary>
    NotSent,
    /// <summary>It may have been typed: contact was lost while or after it was.</summary>
    Unknown,
}

/// <summary>An answer's or reply's outcome, with why unless it was sent.</summary>
public sealed record KeysSent(KeysOutcome Outcome, string? Why = null)
{
    public static KeysSent Not(string why) => new(KeysOutcome.NotSent, why);
}

/// <summary>An answer or a quick reply, and what it was written for (M.ORCH-T5571).</summary>
/// <param name="Reply">A line of text then Enter; else Enter (<paramref name="Yes"/>) or Escape alone.</param>
/// <param name="Yes">An answer's Yes.</param>
/// <param name="Text">A reply's text.</param>
/// <param name="State">What the CLI was doing when the reply was written: <see cref="TermActivity.Idle"/> or <see cref="TermActivity.Asking"/>.</param>
/// <param name="PromptId">The question it was written for (<see cref="AskedPrompt.Id"/>).</param>
public sealed record CliKeys(bool Reply, bool Yes, string Text, string? State, string? PromptId)
{
    /// <summary>Whether it is for a question rather than an idle CLI.</summary>
    public bool ForQuestion => !Reply || State == TermActivity.Asking;
}

/// <summary>
/// Types a sidebar's answer or quick reply into a CLI this machine hosts, for this machine's own sidebar and a peer's alike
/// (M.ORCH-T5571): only while the CLI still asks the very question, or is still idle, that the person saw, by its session's state file,
/// its screen and what its host says a person typed, all read again right before typing. The question's id moves only when a hook
/// marks another, so a question also takes no keys once a person has typed since it was marked, or once the screen shows another
/// (<see cref="ShownPrompt"/>, M.ORCH-T5573). What can't be told is refused. Each question
/// takes one answer, whichever program sends it: the answered one is kept in a file per session, held open while one is sent. It is
/// kept just before its keys are written, so one that certainly never was stays unanswered, and each question of an AskUserQuestion
/// with several is kept by itself (M.ORCH-T5574).
/// </summary>
/// <param name="sessionId">The CliHost session.</param>
/// <param name="connect">Opens its host's pipe.</param>
/// <param name="badge">Its badge now; null when it has none.</param>
/// <param name="turn">A Claude session's turn now (<see cref="ContextCycler.ReadTurn"/>).</param>
/// <param name="directory">Where answered questions are kept; null for <see cref="DefaultDirectory"/>.</param>
public sealed partial class CliAnswer(string sessionId, Func<CancellationToken, Task<Stream>> connect, Func<TermActivityEntry?> badge,
    Func<string, SessionTurn?> turn, string? directory = null)
{
    /// <summary><c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\answered</c>.</summary>
    public static string DefaultDirectory { get; } = Path.Combine(Path.GetDirectoryName(TermActivity.DefaultPath)!, "answered");

    private readonly string directory = directory ?? DefaultDirectory;

    /// <summary>Types <paramref name="keys"/> unless something changed since it was written, giving up after <paramref name="within"/>:
    /// what hasn't started typing by then never will. Never throws for a host that can't be reached.</summary>
    public async Task<KeysSent> SendAsync(CliKeys keys, TimeSpan within, CancellationToken ct)
    {
        if (StateRefusal(keys) is { } changed) return KeysSent.Not(changed);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(within > TimeSpan.Zero ? within : TimeSpan.Zero);
        var typing = false;
        try
        {
            using var answered = Hold();
            if (answered is null) return KeysSent.Not("another answer to it is being sent");
            const string again = "that question was already answered";
            if (keys.ForQuestion && Answered(answered, keys.PromptId!)) return KeysSent.Not(again);
            string? why = null;
            var key = keys.PromptId;
            async Task<bool> Ready(CancellationToken c)
            {
                var typed = await AskAsync(TermTyped.RequestAsync, c).ConfigureAwait(false);
                var screen = await AskAsync(TermScreenText.RequestAsync, c).ConfigureAwait(false);
                SessionTurn? read = null;
                why = ScreenRefusal(keys, typed, screen) ?? StateRefusal(keys, out read);
                if (why is null && keys.ForQuestion) why = PromptRefusal(keys, typed!, screen!, read!);
                if (why is not null) return false;
                if (keys is { ForQuestion: true, Reply: false })
                {
                    key = keys.PromptId + ShownPrompt.Part(read!, screen!);
                    if (Answered(answered, key)) why = again;
                }
                if (why is not null) return false;
                c.ThrowIfCancellationRequested();
                return true;
            }
            // Right before the first key: from here it isn't known that nothing was sent.
            void Writing()
            {
                if (keys.ForQuestion) Keep(answered, keys.PromptId!, key!);
                typing = true;
            }
            if (keys.Reply) await TermSendKeys.SendAsync(connect, keys.Text, null, limit.Token, Ready, Writing).ConfigureAwait(false);
            else await CliHostInput.KeysOnlyAsync(connect, keys.Yes ? "\r" : "\u001b", limit.Token, Ready, Writing).ConfigureAwait(false);
            return typing ? new KeysSent(KeysOutcome.Sent) : KeysSent.Not(why ?? "it wasn't ready");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or WebSocketException or OperationCanceledException)
        {
            return typing ? new KeysSent(KeysOutcome.Unknown, "its host stopped answering while it was typed")
                : KeysSent.Not(ex is OperationCanceledException ? "its host didn't answer in time" : "its host couldn't be reached");
        }
    }

    /// <summary>Why <paramref name="keys"/> can't be typed by the CLI's state now; null when it is still what they were written for.</summary>
    internal string? StateRefusal(CliKeys keys) => StateRefusal(keys, out _);

    /// <summary>The same, giving the turn it read when it read one.</summary>
    private string? StateRefusal(CliKeys keys, out SessionTurn? read)
    {
        read = null;
        if (keys.Reply && keys.State is not (TermActivity.Idle or TermActivity.Asking)) return "the reply doesn't say what it was written for; the sidebar that sent it is older";
        if (keys.ForQuestion && string.IsNullOrWhiteSpace(keys.PromptId)) return "it doesn't say which question it answers; the Orchestrator on one of the two machines is older";
        if (badge() is not { } now) return "its state isn't known";
        if (now.SessionId is not { } session)
            // A CLI that has had no turn yet: only its badge speaks for it.
            return keys.ForQuestion ? "what it asks can't be read" : now.Activity == TermActivity.Idle ? null : "it isn't idle any more";
        read = turn(session);
        if (read is null) return "its session's state can't be read";
        if (keys.ForQuestion) return !read.Asking ? "it isn't asking any more" : read.AskingId != keys.PromptId ? "it asks something else now" : null;
        return read.Asking ? "it started asking something" : read.Busy || now.Activity != TermActivity.Idle ? "it isn't idle any more" : null;
    }

    /// <summary>Why <paramref name="keys"/> can't be typed by what a person <paramref name="typed"/> and its <paramref name="screen"/>; null
    /// when they may. A reply ends with Enter, so it needs the input box; an answer needs a numbered choice, a Yes its first highlighted.</summary>
    internal static string? ScreenRefusal(CliKeys keys, TermTyped? typed, TermScreenText? screen)
    {
        if (typed is null) return "its host is older and can't say whether someone is typing in it; answer it in its own window";
        if (typed.Unsent) return "someone has unsent text in it";
        if (screen is null) return "its screen can't be read";
        var box = TermInputBox.Read(screen);
        if (keys.Reply) return box is null ? "it shows a choice, not its input box; answer it with Yes or No or in its own window" : box.Working ? "it is working" : null;
        if (box is not null) return "it shows no question";
        if (Highlighted(screen) is not { } choice) return "it shows no choice that Yes or No can answer";
        return keys.Yes && choice != 1 ? "its first choice isn't the highlighted one" : null;
    }

    /// <summary>Why keys for a question can't be typed although the CLI's state still names it: a person typed since it was marked, so
    /// it may be answered and another prompt up whose notification hasn't come, or an answer's screen shows another prompt.</summary>
    internal static string? PromptRefusal(CliKeys keys, TermTyped typed, TermScreenText screen, SessionTurn read)
    {
        if (read.AskedUtc is not { } asked) return "when it asked isn't known; answer it in its own window";
        if (typed.AtUtc > asked) return "someone has typed in it since it asked, so it may show another question now; answer it in its own window";
        return keys.Reply ? null : ShownPrompt.Refusal(read, screen);
    }

    /// <summary>The number of the highlighted choice (<c>❯ 1. Yes</c>) nearest the bottom of <paramref name="screen"/>; null for none.</summary>
    internal static int? Highlighted(TermScreenText screen)
    {
        var i = HighlightedLine(screen);
        return i < 0 ? null : int.Parse(Choice().Match(screen.Lines[i]).Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The line of the highlighted choice nearest the bottom of <paramref name="screen"/>; -1 for none.</summary>
    internal static int HighlightedLine(TermScreenText screen)
    {
        for (var i = screen.Lines.Count - 1; i >= 0; i--)
            if (Choice().IsMatch(screen.Lines[i])) return i;
        return -1;
    }

    [GeneratedRegex(@"^[\s│|]*[❯>]\s*([0-9]{1,2})\.\s")]
    private static partial Regex Choice();

    private async Task<T?> AskAsync<T>(Func<Stream, string, CancellationToken, Task<T?>> ask, CancellationToken ct) where T : class
    {
        await using var pipe = await connect(ct).ConfigureAwait(false);
        return await ask(pipe, TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"answer-{Environment.ProcessId}")), ct).ConfigureAwait(false);
    }

    /// <summary>This session's answered file, opened for this process alone; null while another holds it.</summary>
    private FileStream? Hold()
    {
        Directory.CreateDirectory(directory);
        var mine = Path.Combine(directory, TermProtocol.Sanitize(sessionId.ToLowerInvariant()) + ".txt");
        FileStream held;
        try { held = new FileStream(mine, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
        foreach (var old in Directory.EnumerateFiles(directory, "*.txt"))
        {
            try { if (old != mine && DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > SessionTimings.AnsweredQuestionsKept) File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return held;
    }

    /// <summary>The answered questions kept, a line each: a prompt's id, with the part of it where it asks several.</summary>
    private static string[] Kept(FileStream answered)
    {
        answered.Position = 0;
        using var reader = new StreamReader(answered, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool Answered(FileStream answered, string key) => Kept(answered).Contains(key, StringComparer.Ordinal);

    /// <summary>Keeps <paramref name="key"/> beside its prompt's other parts; an earlier prompt's are dropped.</summary>
    private static void Keep(FileStream answered, string promptId, string key)
    {
        var lines = Kept(answered).Where(l => l == promptId || l.StartsWith(promptId + "#", StringComparison.Ordinal)).Append(key).ToArray();
        answered.SetLength(0);
        answered.Position = 0;
        answered.Write(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        answered.Flush(flushToDisk: true);
    }
}
