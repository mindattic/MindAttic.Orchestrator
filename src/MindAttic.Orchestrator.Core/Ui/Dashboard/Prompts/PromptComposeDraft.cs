using System.Text.RegularExpressions;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Prompts;

/// <summary>One image attached to a <see cref="PromptComposeDraft"/>: the stored image, its number in the draft and the clip it came from.</summary>
public sealed record PromptDraftImage(QueuedImage Image, int Number, ClipImage Clip)
{
    /// <summary>"[Image #k]", as the draft's text names it.</summary>
    public string Label => PromptComposeDraft.Tag(Number);
}

/// <summary>
/// The compose box's draft of the next prompt for one CLI, with no WPF (M.ORCH-T3685, from the dashboard's PromptComposeBox,
/// M.ORCH-T3335): <see cref="Attach"/> stores each image in the CLI's queue (<see cref="PromptImages.Put"/>) and numbers it for an
/// <c>[Image #k]</c> placeholder, refusing an empty one or one over the size cap with <see cref="Message"/> saying so;
/// <see cref="Submit"/> queues the draft with the images its text still names, renumbered (<see cref="Finish"/>), and clears it.
/// </summary>
public sealed partial class PromptComposeDraft
{
    private readonly PromptQueueModel queue;
    private readonly List<PromptDraftImage> images = [];

    public PromptComposeDraft(PromptQueueModel queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        this.queue = queue;
    }

    /// <summary>The CLI the draft goes to.</summary>
    public string SessionId => queue.SessionId;

    private string text = "";

    /// <summary>The draft.</summary>
    public string Text
    {
        get => text;
        set => text = value ?? "";
    }

    /// <summary>The images attached to the draft, <c>[Image #k]</c> being the k-th.</summary>
    public IReadOnlyList<PromptDraftImage> Images => images;

    private string message = "";

    /// <summary>Why the last attach or queue didn't do all it was asked (an image over the cap, an unreadable clipboard); empty otherwise.</summary>
    public string Message
    {
        get => message;
        set => message = value ?? "";
    }

    /// <summary>"[Image #k]".</summary>
    public static string Tag(int number) => $"[Image #{number}]";

    /// <summary>"The image is N KB; queued images are held to M KB (PromptImageMaxKB)."</summary>
    public static string SizeCapMessage(string what, long bytes, int maxBytes) =>
        $"{what} is {Math.Max(1, (bytes + 1023) / 1024)} KB; queued images are held to {maxBytes / 1024} KB (PromptImageMaxKB).";

    /// <summary>Why <paramref name="clip"/> can't be queued (empty, or over <paramref name="maxBytes"/>); null when it can.</summary>
    public static string? Refusal(ClipImage clip, int maxBytes) =>
        clip.Bytes.Length == 0 ? $"{clip.Name} is empty."
        : clip.Bytes.Length > maxBytes ? SizeCapMessage(clip.Name, clip.Bytes.Length, maxBytes)
        : null;

    /// <summary>Stores each of <paramref name="clips"/> as an image of the CLI's queue and adds it to <see cref="Images"/>; answers
    /// the ones taken, whose placeholders go in the text where the caret is. Problems, with <paramref name="problems"/> already found
    /// reading the clipboard, go to <see cref="Message"/>.</summary>
    public IReadOnlyList<PromptDraftImage> Attach(IReadOnlyList<ClipImage> clips, IReadOnlyList<string> problems, int maxBytes, string? cacheDir = null)
    {
        var added = new List<PromptDraftImage>();
        var said = new List<string>(problems);
        foreach (var clip in clips)
        {
            if (Refusal(clip, maxBytes) is { } why) { said.Add(why); continue; }
            try
            {
                var image = new PromptDraftImage(queue.PutImage(clip.Bytes, clip.Ext, maxBytes, cacheDir), images.Count + 1, clip);
                images.Add(image);
                added.Add(image);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                said.Add($"{clip.Name} couldn't be attached: {ex.Message}");
            }
        }
        Message = string.Join(" ", said);
        return added;
    }

    /// <summary>Queues the draft at the end of the CLI's queue, as <paramref name="by"/>, with the images its text still names,
    /// renumbered in the order it names them, then clears the draft. Null (nothing queued) when the draft is blank.</summary>
    public QueuedPrompt? Submit(string by)
    {
        var (prompt, kept) = Finish(Text, [.. images.Select(i => i.Image)]);
        if (string.IsNullOrWhiteSpace(prompt)) return null;
        var queued = queue.Add(prompt, by, kept);
        Text = "";
        images.Clear();
        Message = "";
        return queued;
    }

    /// <summary><paramref name="text"/> with its newlines as <c>\n</c> and its <c>[Image #k]</c> placeholders renumbered in the order
    /// they first appear, and the images they name in that order: an image the text no longer names is left out, and a placeholder
    /// past <paramref name="images"/> stays as it is.</summary>
    public static (string Text, IReadOnlyList<QueuedImage> Images) Finish(string text, IReadOnlyList<QueuedImage> images)
    {
        var numbers = new Dictionary<int, int>();
        var kept = new List<QueuedImage>();
        var result = Placeholder().Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out var k) || k < 1 || k > images.Count) return m.Value;
            if (!numbers.TryGetValue(k, out var n))
            {
                kept.Add(images[k - 1]);
                numbers[k] = n = kept.Count;
            }
            return Tag(n);
        });
        return (result, kept);
    }

    [GeneratedRegex(@"\[Image #(\d+)\]")]
    private static partial Regex Placeholder();
}
