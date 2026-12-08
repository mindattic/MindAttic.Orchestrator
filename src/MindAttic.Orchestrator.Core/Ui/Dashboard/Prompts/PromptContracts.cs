using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Prompts;

/// <summary>One CLI's prompt queue as the dashboard shows it (M.ORCH-T3685): its session id, its items in delivery order and the
/// "N queued" text its tab shows beside its badge.</summary>
public sealed record PromptQueueState(string SessionId, IReadOnlyList<QueuedPrompt> Items, string CountText);

/// <summary>The prompts slice: every CLI's queue with anything in it, by session id (M.ORCH-T3772).</summary>
public sealed record PromptsSlice(IReadOnlyList<PromptQueueState> Queues);

/// <summary>An image to queue with a prompt: its bytes, file extension and what to call it in a message.</summary>
public sealed record ClipImage(byte[] Bytes, string Ext, string Name);

/// <summary><c>cmd.prompts.enqueue</c>: queues <see cref="Text"/> at the end of every one of <see cref="Targets"/>' queues (CLI
/// session ids), with <see cref="Images"/>, the k-th named in the text by <c>[Image #k]</c>.</summary>
public sealed record PromptEnqueue(IReadOnlyList<string> Targets, string Text, IReadOnlyList<ClipImage> Images);

/// <summary>What <c>cmd.prompts.enqueue</c> queued, one item per target, and why it queued nothing when it didn't.</summary>
public sealed record PromptEnqueueResult(IReadOnlyList<QueuedPrompt> Queued, IReadOnlyList<string> Problems);

/// <summary><c>cmd.prompts.reorder</c>: moves item <see cref="ItemId"/> of <see cref="SessionId"/>'s queue to <see cref="Index"/>
/// among the others (0 is first).</summary>
public sealed record PromptReorder(string SessionId, string ItemId, int Index);

/// <summary><c>cmd.prompts.remove</c>: takes item <see cref="ItemId"/> out of <see cref="SessionId"/>'s queue before it is sent.</summary>
public sealed record PromptRemove(string SessionId, string ItemId);

/// <summary><c>cmd.prompts.deliverNow</c>: puts item <see cref="ItemId"/> at the head of <see cref="SessionId"/>'s queue, so it is
/// the next one delivered once its CLI is idle.</summary>
public sealed record PromptDeliverNow(string SessionId, string ItemId);

/// <summary><c>cmd.prompts.edit</c>: replaces the text of item <see cref="ItemId"/> of <see cref="SessionId"/>'s queue with
/// <see cref="Text"/> before it is sent (M.ORCH-T4169).</summary>
public sealed record PromptEdit(string SessionId, string ItemId, string Text)
{
    public const string Name = "cmd.prompts.edit";
}

/// <summary><c>cmd.prompts.image</c>: image <see cref="Sha256"/> of <see cref="SessionId"/>'s queue as a data URL, its type from
/// <see cref="Ext"/> (M.ORCH-T4029).</summary>
public sealed record PromptImageRequest(string SessionId, string Sha256, string? Ext = null);

/// <summary>A pasted image of <see cref="PromptQueueCommand"/>: what to call it, its media type and its bytes in base64.</summary>
public sealed record ComposedPromptImage(string Name, string Mime, string DataBase64);

/// <summary><c>cmd.prompts.queue</c>: the compose box's Send, queuing <see cref="Text"/> with <see cref="Images"/> (the k-th named in
/// the text by <c>[Image #k]</c>) at the end of each of <see cref="SessionIds"/>' queues (M.ORCH-T4050).</summary>
public sealed record PromptQueueCommand(IReadOnlyList<string> SessionIds, string Text, IReadOnlyList<ComposedPromptImage> Images)
{
    public const string Name = "cmd.prompts.queue";
}

/// <summary>What <c>cmd.prompts.queue</c> did: the CLIs it queued on, or why it queued on none.</summary>
public sealed record PromptQueued(IReadOnlyList<string> Queued, IReadOnlyList<string> Problems);
