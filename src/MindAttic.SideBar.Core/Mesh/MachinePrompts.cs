using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Whether a prompt a machine queued may be typed into its CLI now (M.ORCH-T5551), asked by <see cref="PromptQueueDelivery"/> right
/// before it types: never over text a person left unsent or is typing, and the Foreman's never into a CLI that waits on you or whose
/// state isn't known. A person's own queued prompt isn't asked about.
/// </summary>
public static class MachinePrompts
{
    /// <summary>Who queued a prompt of the Foreman's, and one of the daemon's own (a resume).</summary>
    public const string Foreman = "foreman", Orchestrator = "orchestrator";

    /// <summary>Whether <paramref name="prompt"/> was queued by a machine.</summary>
    public static bool IsMachines(QueuedPrompt prompt) => prompt.By is Foreman or Orchestrator;

    /// <summary>What was found out about a CLI for one prompt.</summary>
    /// <param name="Typed">What a person last typed in it; null when its host can't say.</param>
    /// <param name="Screen">Its screen; null when it couldn't be read or wasn't needed.</param>
    /// <param name="Turn">Its session's turn as its state file says it now; null when there's none to read.</param>
    /// <param name="NoSession">Its badge names no session, or it has no badge: a CLI that has had no turn yet.</param>
    public sealed record Facts(TermTyped? Typed, TermScreenText? Screen, (bool Busy, bool Asking)? Turn, bool NoSession);

    /// <summary>Why a prompt from <paramref name="by"/> must wait; null when it may be typed.</summary>
    public static string? WhyWait(string by, Facts f, TimeSpan quiet, DateTime nowUtc)
    {
        if (f.Typed is { Unsent: true }) return "there is unsent text in its input box";
        if (f.Typed?.AtUtc is { } at && nowUtc - at < quiet) return $"you typed in it in the last {quiet.TotalSeconds:0} s";
        var foremans = by == Foreman;
        if (foremans && f.NoSession)
        {
            // Nothing but its screen speaks for it, so only one nobody has typed in: a CLI just opened.
            if (f.Typed is not { AtUtc: null }) return "its state isn't known";
        }
        else if (foremans)
        {
            if (f.Turn is not { } turn) return "its session's state can't be read";
            if (turn.Asking) return "it is waiting on you";
            if (turn.Busy) return "its turn is running";
        }
        if (f.Typed is not null && !foremans) return null;
        if (f.Screen is null) return "its screen can't be read";
        if (f.Screen.Asking) return "it is waiting on you";
        if (TermInputBox.Read(f.Screen) is not { } box) return "its screen shows no input box";
        if (foremans && box.Working) return "its screen says it is working";
        // The host can't say what was typed (one from before M.ORCH-T5550), so only a box that shows nothing will do.
        return f.Typed is null && box.Text.Length > 0 ? "its host can't say whether the text in its input box is typed" : null;
    }

    /// <summary><see cref="WhyWait"/> for <paramref name="prompt"/> in the session <paramref name="sessionId"/> this machine hosts, read
    /// now over its host's pipe.</summary>
    public static async Task<string?> AskAsync(string sessionId, TermActivityEntry? badge, QueuedPrompt prompt, OrchestratorSettings settings, ContextCycler cycler)
    {
        // One left queued when it was switched off is never typed, whether it has been withdrawn yet or not (M.ORCH-T5554).
        if (prompt.By == Foreman && MindAttic.SideBar.Foreman.ForemanModes.Normalize(settings.ForemanMode) != MindAttic.SideBar.Foreman.ForemanModes.On) return "the Foreman isn't on";
        var typed = await RequestAsync(sessionId, TermTyped.RequestAsync).ConfigureAwait(false);
        var foremans = prompt.By == Foreman;
        var screen = foremans || typed is null ? await RequestAsync(sessionId, TermScreenText.RequestAsync).ConfigureAwait(false) : null;
        (bool, bool)? turn = foremans && badge?.SessionId is { } session && cycler.ReadTurn(session, DateTime.UtcNow) is { } read ? (read.Busy, read.Asking) : null;
        return WhyWait(prompt.By, new Facts(typed, screen, turn, badge?.SessionId is null), OrchestratorSettings.SecondsSpan(settings.ForemanTypingQuietSeconds), DateTime.UtcNow);
    }

    private static async Task<T?> RequestAsync<T>(string sessionId, Func<Stream, string, CancellationToken, Task<T?>> ask) where T : class
    {
        try
        {
            using var limit = new CancellationTokenSource(TermSendKeys.Timeout);
            await using var pipe = await TermSendKeys.ConnectPipeAsync(TermProtocol.PipeName(sessionId), limit.Token).ConfigureAwait(false);
            return await ask(pipe, TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"queue-{Environment.ProcessId}")), limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { return null; }
    }
}
