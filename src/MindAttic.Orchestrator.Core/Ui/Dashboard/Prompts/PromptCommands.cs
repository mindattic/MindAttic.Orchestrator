using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Prompts;

/// <summary>
/// The prompt queue's commands (M.ORCH-T3685), each a <see cref="PromptQueue"/> write to the shared UI replica, so they act the same
/// from the WPF dashboard, UiHost or any mesh node: <see cref="Enqueue"/> (<c>cmd.prompts.enqueue</c>), <see cref="Reorder"/>,
/// <see cref="Remove"/> and <see cref="DeliverNow"/>. An item already <see cref="PromptQueue.Sending"/> is never moved or removed.
/// </summary>
public static class PromptCommands
{
    /// <summary>Whether item <paramref name="itemId"/> may still be moved, edited or removed: it is in the queue and not yet sending.</summary>
    public static bool CanChange(MeshUiReplica replica, string sessionId, string? itemId) =>
        !string.IsNullOrEmpty(itemId) && PromptQueue.Get(replica, sessionId, itemId) is { IsSending: false };

    /// <summary>Queues the command's text on each of its targets (blank and repeated targets skipped), with the images its text
    /// names (<see cref="PromptComposeDraft.Finish"/>), each stored in that target's queue, as <paramref name="by"/>. Queues
    /// nothing, and says why, when the text is blank, there is no target or an image is empty or over <paramref name="maxBytes"/>.</summary>
    public static PromptEnqueueResult Enqueue(MeshUiReplica replica, PromptEnqueue command, string by, int maxBytes, string? cacheDir = null)
    {
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(command);
        var targets = (command.Targets ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        var clips = command.Images ?? [];
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(command.Text)) problems.Add("The prompt is blank.");
        if (targets.Count == 0) problems.Add("No CLI to queue it on.");
        foreach (var clip in clips)
            if (PromptComposeDraft.Refusal(clip, maxBytes) is { } why) problems.Add(why);
        if (problems.Count > 0) return new([], problems);

        var queued = new List<QueuedPrompt>();
        foreach (var target in targets)
        {
            var stored = clips.Select(c => PromptImages.Put(replica, target, c.Bytes, c.Ext, maxBytes, cacheDir)).ToList();
            var (text, images) = PromptComposeDraft.Finish(command.Text, stored);
            queued.Add(PromptQueue.Add(replica, target, text, by, images: images));
        }
        return new(queued, []);
    }

    /// <summary>The compose box's Send (M.ORCH-T4050), as WPF's PromptComposeBox queues its draft: each pasted image decoded and
    /// named by its media type, then <see cref="Enqueue"/> on every one of the command's CLIs. An image that isn't base64 is said
    /// and nothing is queued.</summary>
    public static PromptQueued Queue(MeshUiReplica replica, PromptQueueCommand command, string by, int maxBytes, string? cacheDir = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var clips = new List<ClipImage>();
        var problems = new List<string>();
        foreach (var image in command.Images ?? [])
        {
            try { clips.Add(new(Convert.FromBase64String(image.DataBase64 ?? ""), MediaExtension(image.Mime), image.Name)); }
            catch (FormatException) { problems.Add($"{image.Name} isn't an image's bytes."); }
        }
        if (problems.Count > 0) return new([], problems);
        var targets = (command.SessionIds ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        var result = Enqueue(replica, new PromptEnqueue(targets, command.Text ?? "", clips), by, maxBytes, cacheDir);
        return new(result.Problems.Count == 0 ? targets : [], result.Problems);
    }

    /// <summary>The file extension of an image of media type <paramref name="mime"/> (<c>image/jpeg</c> is <c>jpg</c>).</summary>
    internal static string MediaExtension(string? mime)
    {
        var subtype = (mime ?? "").Split('/') is [_, var s] ? s.Split(';')[0].Trim().ToLowerInvariant() : "";
        return PromptImages.Extension(subtype == "jpeg" ? "jpg" : subtype);
    }

    /// <summary>Moves the item to the command's index among the others; false when it is sending or gone.</summary>
    /// <summary>Image <see cref="PromptImageRequest.Sha256"/> of the queue as a <c>data:</c> URL a page can draw; null when the queue
    /// doesn't hold it or it's over <paramref name="maxBytes"/> (M.ORCH-T4029).</summary>
    public static string? ImageDataUrl(MeshUiReplica replica, PromptImageRequest request, int maxBytes) =>
        PromptImages.Bytes(replica, request.SessionId, request.Sha256) is { } bytes && bytes.Length <= maxBytes
            ? $"data:{ImageType(request.Ext)};base64,{Convert.ToBase64String(bytes)}" : null;

    /// <summary>The media type of an image with extension <paramref name="ext"/>.</summary>
    internal static string ImageType(string? ext) => PromptImages.Extension(ext) switch
    {
        "jpg" or "jpeg" => "image/jpeg",
        "gif" => "image/gif",
        "webp" => "image/webp",
        "bmp" => "image/bmp",
        _ => "image/png",
    };

    public static bool Reorder(MeshUiReplica replica, PromptReorder command) =>
        CanChange(replica, command.SessionId, command.ItemId)
        && PromptQueue.Move(replica, command.SessionId, command.ItemId, command.Index) is not null;

    /// <summary>Takes the item out of its queue (<see cref="PromptQueue.Cancel"/>); false when it is sending or gone.</summary>
    public static bool Remove(MeshUiReplica replica, PromptRemove command) =>
        CanChange(replica, command.SessionId, command.ItemId) && PromptQueue.Cancel(replica, command.SessionId, command.ItemId);

    /// <summary>Replaces the item's text (<see cref="PromptQueue.Edit"/>); false when it is sending or gone, or the text is blank or
    /// unchanged.</summary>
    public static bool Edit(MeshUiReplica replica, PromptEdit command) =>
        !string.IsNullOrWhiteSpace(command.Text) && CanChange(replica, command.SessionId, command.ItemId)
        && PromptQueue.Get(replica, command.SessionId, command.ItemId)?.Text != command.Text
        && PromptQueue.Edit(replica, command.SessionId, command.ItemId, command.Text) is not null;

    /// <summary>Moves the item to the head of its queue, the next one delivered; false when it is sending or gone.</summary>
    public static bool DeliverNow(MeshUiReplica replica, PromptDeliverNow command) =>
        Reorder(replica, new PromptReorder(command.SessionId, command.ItemId, 0));
}
