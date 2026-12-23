using System.IO.Pipes;
using System.Text;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Platform.Ipc;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Connects to a CliHost session's pipe as a second viewer and types text then Enter into its CLI (M.ORCH-T2262): the same
/// frames a paste followed by a real Enter keystroke sends (<c>TerminalPaste</c>, M.ORCH-T868) -- TEXT as one Input frame
/// (bracketed when the CLI has bracketed paste on, from the Replay's modes), then a bare CR as an Input frame of its own,
/// never inside the bracket markers, so the CLI takes it as a submit rather than another pasted line
/// (<c>RelayInput.IsSubmit</c>). Moved here from the Cli project's <c>send-keys</c> command (M.ORCH-T2409) so
/// <see cref="TermSessionReadiness"/>'s own bare-Enter submit, once a dispatched CLI comes up under CliHost (M.ORCH-T2406),
/// reuses the same attach dance rather than a second copy of it.
/// </summary>
public static partial class TermSendKeys
{
    /// <summary>How long connecting to the pipe (with its Hello), the attach that follows, and the final writes may each take.</summary>
    public static TimeSpan Timeout => SessionTimings.TermSendKeysTimeout;

    /// <summary>How long, once attached, this waits for a Title or Exit frame the host already had queued behind Live (its
    /// Attach sends them right after it): long enough to catch an already-exited CLI, short enough never to wait on live
    /// output that may never come.</summary>
    public static TimeSpan TrailingFrameWindow => SessionTimings.TermSendKeysTrailingFrameWindow;

    /// <summary>How this CLI names itself in its Hello (the host logs it): with this machine's name (<see cref="TermProtocol.ViewerIdOn"/>),
    /// so keys sent from another mesh node through its gateway show as that node's typing (M.ORCH-T2809).</summary>
    public static string ViewerId => TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"{TermProtocol.SendKeysPrefix}{Environment.ProcessId}"));

    /// <summary>Types <paramref name="text"/> into session <paramref name="sessionId"/>'s CLI, then presses Enter.</summary>
    public static Task SendAsync(string sessionId, string text) => SendAsync(TermProtocol.PipeName(sessionId), text, ConnectPipeAsync);

    /// <summary>Presses Enter in session <paramref name="sessionId"/>'s CLI with nothing typed first (<see cref="TermSessionReadiness"/>'s
    /// own submit, once a dispatched CLI is up and has settled): the same attach dance as <see cref="SendAsync(string, string)"/>, but
    /// with no text, so only the bare CR frame is written.</summary>
    public static Task SendEnterAsync(string sessionId) => SendAsync(sessionId, "");

    /// <summary>Connects (the seam <paramref name="connect"/> is a real pipe outside tests), attaches as an interactive
    /// viewer, and types <paramref name="text"/> then Enter.</summary>
    internal static Task SendAsync(string pipeName, string text, Func<string, CancellationToken, Task<Stream>> connect) =>
        SendAsync(ct => connect(pipeName, ct), text);

    /// <summary>Types <paramref name="text"/> then Enter over any frame stream <paramref name="connect"/> opens: a host's pipe, or
    /// another mesh node's gateway stream (<c>GatewayClient.ConnectAsync</c>, M.ORCH-T2809), which carries the same frames.</summary>
    public static Task SendAsync(Func<CancellationToken, Task<Stream>> connect, string text) => SendAsync(connect, text, null);

    /// <summary>Types <paramref name="text"/> with <paramref name="images"/> (none when null) then Enter over any frame stream
    /// <paramref name="connect"/> opens. <paramref name="ct"/> stops it until the first key is typed; from there it finishes, so a line
    /// is never left half typed. <paramref name="ready"/> (null: always) is asked once attached, right before that key; false types nothing.
    /// <paramref name="writing"/> is called right before that key is written: a failure before it has typed nothing (M.ORCH-T5574).</summary>
    public static async Task SendAsync(Func<CancellationToken, Task<Stream>> connect, string text, ImageSend? images, CancellationToken ct = default,
        Func<CancellationToken, Task<bool>>? ready = null, Action? writing = null)
    {
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connecting.CancelAfter(Timeout);
        await using var stream = await connect(connecting.Token).ConfigureAwait(false);

        // 0x0: never takes the session's size, and its typing can't apply one (ViewerPolicy.Join/OwnerSize, M.ORCH-T2302).
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello,
            TermProtocol.Hello(TermProtocol.MultiViewer, 0, 0, interactive: true, ViewerId)), connecting.Token).ConfigureAwait(false);

        var bracketed = false;
        var live = false;
        using var attaching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attaching.CancelAfter(Timeout);
        while (!live)
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, attaching.Token).ConfigureAwait(false);
            switch (kind)
            {
                case TermFrameKind.Replay when TermProtocol.ReadReplay(payload) is { } replay:
                    bracketed = (replay.Modes & TermModes.BracketedPaste) != 0;
                    break;
                case TermFrameKind.Modes:
                    bracketed = (TermProtocol.ReadModes(payload) & TermModes.BracketedPaste) != 0;
                    break;
                case TermFrameKind.Exit:
                    throw new IOException($"That CLI has already exited (code {TermProtocol.ReadExit(payload)}).");
                case TermFrameKind.Live:
                    live = true;
                    break;
            }
        }

        using (var trailing = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            trailing.CancelAfter(TrailingFrameWindow);
            try
            {
                while (true)
                {
                    var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, trailing.Token).ConfigureAwait(false);
                    if (kind == TermFrameKind.Exit) throw new IOException($"That CLI has already exited (code {TermProtocol.ReadExit(payload)}).");
                }
            }
            // Nothing more was already queued within the window: the CLI is still running, and its live output isn't waited on.
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        if (ready is not null && !await ready(ct).ConfigureAwait(false)) return;
        ct.ThrowIfCancellationRequested();
        writing?.Invoke();

        if (images is { Paths.Count: > 0 } && Steps(text, images.Paths) is var steps && steps.Any(s => s.ImagePath is not null))
        {
            await PasteWithImagesAsync(stream, steps, bracketed, images).ConfigureAwait(false);
            return;
        }

        using var written = new CancellationTokenSource(Timeout);
        var pasted = TermProtocol.PastePayload(text, bracketed);
        if (pasted.Length > 0)
            await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Input, Encoding.UTF8.GetBytes(pasted)), written.Token).ConfigureAwait(false);
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Input, "\r"u8), written.Token).ConfigureAwait(false);
    }

    /// <summary>Types <paramref name="text"/> with its images into session <paramref name="sessionId"/>'s CLI, then presses Enter
    /// (M.ORCH-T3334): each <c>[Image #k]</c> in the text (k counting <paramref name="imagePaths"/> from 1) is where the k-th image
    /// goes, and an image the text never names follows it. A null path (an image this node couldn't materialize) is left out.
    /// <paramref name="chipTimeout"/> is how long each image's pasted path may take to turn into the CLI's chip;
    /// <paramref name="replay"/> tries one that didn't through the clipboard and Alt+V.</summary>
    public static Task SendAsync(string sessionId, string text, IReadOnlyList<string?> imagePaths, TimeSpan chipTimeout, bool replay) =>
        SendAsync(ct => ConnectPipeAsync(TermProtocol.PipeName(sessionId), ct), text,
            // The clipboard image goes through Windows PowerShell's WinForms (M.ORCH-T4646): elsewhere the path stays as text.
            new ImageSend(imagePaths, chipTimeout, replay && OperatingSystem.IsWindows() ? SetClipboardImageAsync : null));

    /// <summary>The images of one send: their cache files in order (null for one that's missing), how long each chip may take, and
    /// what puts an image file on the clipboard (null: no Alt+V fallback).</summary>
    public sealed record ImageSend(IReadOnlyList<string?> Paths, TimeSpan ChipTimeout, Func<string, Task<bool>>? SetClipboard);

    /// <summary>One thing pasted: a run of text, or an image's path.</summary>
    public sealed record PasteStep(string? Text, string? ImagePath);

    /// <summary>What a send of <paramref name="text"/> with <paramref name="imagePaths"/> pastes, in order: the text split at each
    /// <c>[Image #k]</c> naming an image (first mention only; a later one, or a k past the images, stays as text), each named image
    /// in its place, then any image the text never names. Empty text runs and missing images are left out.</summary>
    public static IReadOnlyList<PasteStep> Steps(string text, IReadOnlyList<string?> imagePaths)
    {
        var steps = new List<PasteStep>();
        var placed = new bool[imagePaths.Count];
        var at = 0;
        foreach (System.Text.RegularExpressions.Match m in ImageToken().Matches(text))
        {
            if (!int.TryParse(m.Groups[1].Value, out var k) || k < 1 || k > imagePaths.Count || placed[k - 1]) continue;
            placed[k - 1] = true;
            if (m.Index > at) steps.Add(new(text[at..m.Index], null));
            if (imagePaths[k - 1] is { Length: > 0 } path) steps.Add(new(null, path));
            at = m.Index + m.Length;
        }
        if (at < text.Length) steps.Add(new(text[at..], null));
        for (var i = 0; i < imagePaths.Count; i++)
            if (!placed[i] && imagePaths[i] is { Length: > 0 } path)
            {
                if (steps.Count > 0 && steps[^1].Text is { } last && !char.IsWhiteSpace(last[^1])) steps.Add(new(" ", null));
                steps.Add(new(null, path));
            }
        return steps;
    }

    /// <summary>Alt+V as the win32-input-mode key records a terminal sends (down then up, LEFT_ALT_PRESSED 2), the chord Claude Code
    /// pastes the clipboard's image on.</summary>
    public const string AltV = "\u001b[86;47;118;1;2;1_\u001b[86;47;118;0;2;1_";

    private static readonly Serilog.ILogger log = OrchestratorLog.For("TermSendKeys");

    /// <summary>Pastes <paramref name="steps"/>, waiting after each image path for a chip numbered as none seen before; one that
    /// doesn't come is erased and pasted through the clipboard and Alt+V when the send has a clipboard, else left as text. Then Enter.</summary>
    private static async Task PasteWithImagesAsync(Stream stream, IReadOnlyList<PasteStep> steps, bool bracketed, ImageSend images)
    {
        var chips = new ChipWatch();
        using var reading = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            try
            {
                while (!reading.IsCancellationRequested)
                {
                    var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, reading.Token).ConfigureAwait(false);
                    if (kind == TermFrameKind.Output) chips.Feed(payload);
                    else if (kind == TermFrameKind.Modes) bracketed = (TermProtocol.ReadModes(payload) & TermModes.BracketedPaste) != 0;
                    else if (kind == TermFrameKind.Exit) { chips.End(); return; }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or EndOfStreamException or ObjectDisposedException) { chips.End(); }
        });

        async Task WriteAsync(string data)
        {
            using var writing = new CancellationTokenSource(Timeout);
            await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Input, Encoding.UTF8.GetBytes(data)), writing.Token).ConfigureAwait(false);
        }

        try
        {
            foreach (var step in steps)
            {
                if (step.Text is { Length: > 0 } run)
                {
                    await WriteAsync(TermProtocol.PastePayload(run, bracketed)).ConfigureAwait(false);
                    continue;
                }
                if (step.ImagePath is not { } path) continue;
                var before = chips.Seen();
                await WriteAsync(TermProtocol.PastePayload(path, bracketed)).ConfigureAwait(false);
                if (await chips.WaitNewAsync(before, images.ChipTimeout).ConfigureAwait(false)) continue;
                if (chips.Ended) throw new IOException("That CLI exited while its queued prompt was being typed.");
                if (images.SetClipboard is null)
                {
                    log.Warning("No [Image #] chip for {Path} within {Timeout}; its path stays in the prompt as text", path, images.ChipTimeout);
                    continue;
                }
                // The path didn't attach: take it back out, then paste the image itself from the clipboard.
                await WriteAsync(new string('\u007f', path.Length)).ConfigureAwait(false);
                before = chips.Seen();
                var onClipboard = false;
                try { onClipboard = await images.SetClipboard(path).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Couldn't put {Path} on the clipboard", path); }
                if (onClipboard)
                {
                    await WriteAsync(AltV).ConfigureAwait(false);
                    if (await chips.WaitNewAsync(before, images.ChipTimeout).ConfigureAwait(false)) continue;
                    if (chips.Ended) throw new IOException("That CLI exited while its queued prompt was being typed.");
                }
                log.Warning("No [Image #] chip for {Path} from its path or Alt+V; its path goes in the prompt as text", path);
                await WriteAsync(TermProtocol.PastePayload(path, bracketed)).ConfigureAwait(false);
            }
            await WriteAsync("\r").ConfigureAwait(false);
        }
        finally
        {
            await reading.CancelAsync().ConfigureAwait(false);
            try { await reader.ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
    }

    /// <summary>Puts the image file <paramref name="path"/> on the clipboard as an image, through an STA Windows PowerShell
    /// (<c>Clipboard.SetImage</c>), the path handed over in an environment variable; true when it did.</summary>
    private static async Task<bool> SetClipboardImageAsync(string path)
    {
        const string script = "Add-Type -AssemblyName System.Windows.Forms,System.Drawing; "
            + "$i = [System.Drawing.Image]::FromFile($env:MINDATTIC_PROMPT_IMAGE); "
            + "try { [System.Windows.Forms.Clipboard]::SetImage($i) } finally { $i.Dispose() }";
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in (string[])["-NoLogo", "-NoProfile", "-NonInteractive", "-STA", "-ExecutionPolicy", "Bypass",
            "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))]) psi.ArgumentList.Add(a);
        psi.Environment["MINDATTIC_PROMPT_IMAGE"] = path;
        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null) return false;
        using var waiting = new CancellationTokenSource(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(waiting.Token);
        var stderr = process.StandardError.ReadToEndAsync(waiting.Token);
        try { await process.WaitForExitAsync(waiting.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return false;
        }
        if (process.ExitCode != 0) log.Warning("Setting the clipboard image failed ({Code}): {Error}", process.ExitCode, (await stderr.ConfigureAwait(false)).Trim());
        _ = await stdout.ConfigureAwait(false);
        return process.ExitCode == 0;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[Image #(\d+)\]")]
    private static partial System.Text.RegularExpressions.Regex ImageToken();

    /// <summary>The <c>[Image #N]</c> chip numbers a CLI's output has shown since attach, fed frame by frame (a token split across
    /// two frames still counts), and a wait for one not seen before.</summary>
    internal sealed class ChipWatch
    {
        private readonly object gate = new();
        private readonly HashSet<int> seen = [];
        private readonly Decoder decoder = Encoding.UTF8.GetDecoder();
        private string tail = "";
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Ended { get; private set; }

        public void Feed(byte[] data)
        {
            TaskCompletionSource old;
            lock (gate)
            {
                var chars = new char[decoder.GetCharCount(data, flush: false)];
                decoder.GetChars(data, chars, flush: false);
                var s = tail + new string(chars);
                foreach (System.Text.RegularExpressions.Match m in ImageToken().Matches(s))
                    if (int.TryParse(m.Groups[1].Value, out var n)) seen.Add(n);
                tail = s.Length > 24 ? s[^24..] : s;
                old = changed;
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            old.TrySetResult();
        }

        public void End()
        {
            TaskCompletionSource old;
            lock (gate) { Ended = true; old = changed; }
            old.TrySetResult();
        }

        public HashSet<int> Seen() { lock (gate) return [.. seen]; }

        /// <summary>True once a chip not in <paramref name="before"/> has shown; false after <paramref name="timeout"/> or the end.</summary>
        public async Task<bool> WaitNewAsync(HashSet<int> before, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                Task next;
                lock (gate)
                {
                    if (seen.Any(n => !before.Contains(n))) return true;
                    if (Ended) return false;
                    next = changed.Task;
                }
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return false;
                await Task.WhenAny(next, Task.Delay(left)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Connects to a CliHost pipe (current user only), giving up after <paramref name="ct"/> cancels (mirrors
    /// <c>RelayConnection.ConnectPipeAsync</c>, which the WPF dashboard's viewers use the same way; UiHost's <c>/term</c> attaches
    /// with it too, M.ORCH-T3692).</summary>
    public static async Task<Stream> ConnectPipeAsync(string pipeName, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", IpcPipes.Name(pipeName), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ct).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
