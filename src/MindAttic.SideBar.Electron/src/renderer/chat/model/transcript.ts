import type {
  ChatPermissionDecision,
  ChatQuestion,
  ChatQueuedMessage,
  ChatTodo,
  ChatTranscriptEvent,
  ChatUsage,
} from "../../../shared/chat-contract";

/**
 * A tool call: `input` once `tool.use` gave the whole of it, `partialJson` while it is written; `result` once it ran.
 * `children` are the calls a Task/Agent call's subagent made, in order.
 */
export interface ToolBlock {
  readonly type: "tool";
  readonly id: string;
  readonly name: string;
  readonly input: unknown;
  readonly partialJson: string;
  readonly result: { readonly isError: boolean; readonly content: string; readonly truncated: boolean } | null;
  readonly children: readonly ToolBlock[];
}

/**
 * Claude's reasoning (M.ORCH-T3667). `startedAt` is the `at` (ms) of the event before the block's first, the same live
 * and from a compacted `thinking.block`; `endedAt` is its `block.end`'s, or the turn's end when that never came.
 */
export interface ThinkingBlock {
  readonly type: "thinking";
  readonly id: string;
  readonly text: string;
  readonly done: boolean;
  readonly startedAt: number;
  readonly endedAt: number | null;
}

/** One piece of an assistant turn, in the order Claude wrote it. `id` is the block's, tool call's or request's id. */
export type TurnBlock =
  | { readonly type: "text"; readonly id: string; readonly text: string; readonly done: boolean }
  | ThinkingBlock
  | ToolBlock
  | {
      readonly type: "permission";
      readonly id: string;
      readonly toolUseId: string;
      readonly toolName: string;
      /** The tool's input as the request gave it. */
      readonly input: unknown;
      readonly title: string | null;
      /** The SDK's PermissionUpdate rules Allow always keeps (M.ORCH-T3671); `allowAlways` is false when none may be kept. */
      readonly suggestions: readonly unknown[];
      readonly allowAlways: boolean;
      readonly decision: ChatPermissionDecision | null;
    }
  | {
      readonly type: "question";
      readonly id: string;
      readonly toolUseId: string;
      readonly questions: readonly ChatQuestion[];
      /** Undefined while it waits; null when it was cancelled. */
      readonly answers: Readonly<Record<string, string>> | null | undefined;
    };

/** One row of the chat page; `key` is stable for the row's life. */
export type TranscriptItem =
  /** `text` is null for a message sent from elsewhere, whose text the events do not carry. */
  | {
      readonly kind: "user";
      readonly key: string;
      readonly messageId: string;
      readonly text: string | null;
      /** The images it carried, as data URLs (M.ORCH-T4901). */
      readonly images: readonly string[];
    }
  | { readonly kind: "assistant"; readonly key: string; readonly turnId: string; readonly blocks: readonly TurnBlock[] }
  | {
      readonly kind: "footer";
      readonly key: string;
      readonly turnId: string;
      readonly costUsd: number;
      readonly durationMs: number;
      readonly usage: ChatUsage;
      readonly stopReason: string | null;
    }
  | { readonly kind: "notice"; readonly key: string; readonly tone: "error" | "info"; readonly text: string };

export interface Transcript {
  readonly items: readonly TranscriptItem[];
  /** The last event's seq; 0 before any. */
  readonly lastSeq: number;
  /** The last event's `at`; null before any. */
  readonly lastAt: string | null;
  /** A turn has started and not ended. */
  readonly streaming: boolean;
  readonly title: string | null;
  readonly model: string | null;
  readonly permissionMode: string | null;
  readonly todos: readonly ChatTodo[];
  readonly queue: readonly ChatQueuedMessage[];
  /** The text of each message this page sent or saw queued, by message id: the events name a turn's message only by id. */
  readonly sent: ReadonlyMap<string, string>;
}

export const emptyTranscript: Transcript = {
  items: [],
  lastSeq: 0,
  lastAt: null,
  streaming: false,
  title: null,
  model: null,
  permissionMode: null,
  todos: [],
  queue: [],
  sent: new Map(),
};

type Assistant = Extract<TranscriptItem, { kind: "assistant" }>;

/** Records a sent message's text, filling its card when its turn has already started. */
export function noteSent(transcript: Transcript, messageId: string, text: string): Transcript {
  const sent = new Map(transcript.sent).set(messageId, text);
  const at = transcript.items.findIndex((item) => item.kind === "user" && item.messageId === messageId);
  if (at < 0) return { ...transcript, sent };
  return { ...transcript, sent, items: replaceAt(transcript.items, at, { ...transcript.items[at], text } as TranscriptItem) };
}

/** Folds one ChatHost event into the transcript. An event at or below `lastSeq` changes nothing. */
export function reduceTranscript(transcript: Transcript, event: ChatTranscriptEvent): Transcript {
  if (event.seq <= transcript.lastSeq) return transcript;
  const t: Transcript = { ...transcript, lastSeq: event.seq, lastAt: event.at };
  const startedAt = () => Date.parse(transcript.lastAt ?? event.at);
  switch (event.kind) {
    case "session.init":
      return { ...t, model: event.model, permissionMode: event.permissionMode };
    case "session.resumed":
      return t;
    case "session.resumeFailed":
      return push(t, { kind: "notice", key: `n:${String(event.seq)}`, tone: "info", text: `A new session started: ${event.reason}` });
    case "title.changed":
      return { ...t, title: event.title };
    case "mode.changed":
      return { ...t, permissionMode: event.permissionMode };
    case "model.changed":
      return { ...t, model: event.model };
    case "todo.update":
      return { ...t, todos: event.items };
    case "queue.changed": {
      const sent = new Map(t.sent);
      for (const message of event.pending) sent.set(message.messageId, message.text);
      return { ...t, queue: event.pending, sent };
    }
    case "memory.waiting":
      return push(t, {
        kind: "notice",
        key: `n:${String(event.seq)}`,
        tone: "info",
        text: `Waiting for memory: ${String(event.freeMb)} MB free lets ${String(event.allowed)} CliLite turns run at once; this message starts when one ends.`,
      });
    case "turn.start": {
      let next = t;
      if (event.userMessageId !== null)
        next = push(next, {
          kind: "user",
          key: `u:${event.userMessageId}`,
          messageId: event.userMessageId,
          text: next.sent.get(event.userMessageId) ?? event.userText ?? null,
          images: (event.userImages ?? []).map((image) => `data:${image.mediaType};base64,${image.dataBase64}`),
        });
      next = push(next, { kind: "assistant", key: `t:${event.turnId}`, turnId: event.turnId, blocks: [] });
      return { ...next, streaming: true };
    }
    case "text.delta":
    case "thinking.delta": {
      if (event.parentToolUseId !== null) return t;
      const type = event.kind === "text.delta" ? "text" : "thinking";
      return updateTurn(t, (blocks) => {
        const at = blocks.findIndex((b) => b.id === event.blockId && b.type === type);
        if (at < 0)
          return [
            ...blocks,
            type === "text"
              ? { type, id: event.blockId, text: event.text, done: false }
              : { type, id: event.blockId, text: event.text, done: false, startedAt: startedAt(), endedAt: null },
          ];
        const block = blocks[at] as Extract<TurnBlock, { type: "text" | "thinking" }>;
        return replaceAt(blocks, at, { ...block, text: block.text + event.text });
      });
    }
    case "text.block":
    case "thinking.block": {
      if (event.parentToolUseId !== null) return t;
      return updateTurn(t, (blocks) =>
        upsert(
          blocks,
          event.kind === "text.block"
            ? { type: "text", id: event.blockId, text: event.text, done: true }
            : { type: "thinking", id: event.blockId, text: event.text, done: true, startedAt: startedAt(), endedAt: Date.parse(event.at) },
        ),
      );
    }
    case "block.end":
      return updateTurn(t, (blocks) => {
        const at = blocks.findIndex((b) => b.id === event.blockId && (b.type === "text" || b.type === "thinking"));
        const block = blocks[at];
        return block === undefined ? blocks : replaceAt(blocks, at, endBlock(block, Date.parse(event.at)));
      });
    case "tool.input.delta":
      return updateTurn(t, (blocks) => {
        const at = blocks.findIndex((b) => b.type === "tool" && b.id === event.toolUseId);
        if (at < 0)
          return [...blocks, { type: "tool", id: event.toolUseId, name: event.name, input: undefined, partialJson: event.partialJson, result: null, children: [] }];
        const tool = blocks[at] as ToolBlock;
        return replaceAt(blocks, at, { ...tool, partialJson: tool.partialJson + event.partialJson });
      });
    case "tool.use": {
      const parent = event.parentToolUseId;
      if (parent !== null) {
        const child: ToolBlock = { type: "tool", id: event.toolUseId, name: event.name, input: event.input, partialJson: "", result: null, children: [] };
        return updateBlock(t, (b) => b.type === "tool" && b.id === parent, (b) => {
          const tool = b as ToolBlock;
          const at = tool.children.findIndex((c) => c.id === child.id);
          return { ...tool, children: at < 0 ? [...tool.children, child] : replaceAt(tool.children, at, { ...child, result: tool.children[at]?.result ?? null }) };
        });
      }
      return updateTurn(t, (blocks) => {
        const at = blocks.findIndex((b) => b.type === "tool" && b.id === event.toolUseId);
        if (at < 0) return [...blocks, { type: "tool", id: event.toolUseId, name: event.name, input: event.input, partialJson: "", result: null, children: [] }];
        return replaceAt(blocks, at, { ...(blocks[at] as ToolBlock), name: event.name, input: event.input });
      });
    }
    case "tool.result": {
      const result = { isError: event.isError, content: event.content, truncated: event.truncated };
      const parent = event.parentToolUseId;
      if (parent !== null)
        return updateBlock(t, (b) => b.type === "tool" && b.id === parent, (b) => {
          const tool = b as ToolBlock;
          return { ...tool, children: tool.children.map((c) => (c.id === event.toolUseId ? { ...c, result } : c)) };
        });
      return updateBlock(t, (b) => b.type === "tool" && b.id === event.toolUseId, (b) => ({ ...(b as ToolBlock), result }));
    }
    case "permission.request":
      return updateTurn(t, (blocks) => [
        ...blocks,
        {
          type: "permission",
          id: event.requestId,
          toolUseId: event.toolUseId,
          toolName: event.toolName,
          input: event.input,
          title: event.title,
          suggestions: event.suggestions,
          allowAlways: event.allowAlways,
          decision: null,
        },
      ]);
    case "permission.resolved":
      return updateBlock(
        t,
        (b) => b.type === "permission" && b.id === event.requestId,
        (b) => ({ ...b, decision: event.decision }) as TurnBlock,
      );
    case "question.request":
      return updateTurn(t, (blocks) => [
        ...blocks,
        { type: "question", id: event.requestId, toolUseId: event.toolUseId, questions: event.questions, answers: undefined },
      ]);
    case "question.resolved":
      return updateBlock(
        t,
        (b) => b.type === "question" && b.id === event.requestId,
        (b) => ({ ...b, answers: event.answers }) as TurnBlock,
      );
    case "turn.end": {
      const ended = updateTurn(t, (blocks) =>
        blocks.some((b) => (b.type === "text" || b.type === "thinking") && !b.done)
          ? blocks.map((b) => (b.type === "text" || b.type === "thinking" ? endBlock(b, Date.parse(event.at)) : b))
          : blocks,
      );
      return {
        ...push(ended, {
          kind: "footer",
          key: `f:${event.turnId}`,
          turnId: event.turnId,
          costUsd: event.costUsd,
          durationMs: event.durationMs,
          usage: event.usage,
          stopReason: event.stopReason,
        }),
        streaming: false,
      };
    }
    case "error":
      return push(t, { kind: "notice", key: `n:${String(event.seq)}`, tone: "error", text: event.message });
    case "transcript.rewound": {
      // The prompt and everything after it are gone (M.ORCH-T5519); with no such prompt on the page, nothing is cut.
      const at = t.items.findIndex((item) => item.kind === "user" && item.messageId === event.userMessageId);
      return at < 0 ? { ...t, streaming: false } : { ...truncate(t, at), streaming: false, todos: [] };
    }
  }
}

/**
 * Folds events in order in one pass (M.ORCH-T4695): the items array is copied once and changed in place while the events
 * fold, so a 5,000-message replay costs one array, and every row no event touched keeps its identity.
 */
export function buildTranscript(events: readonly ChatTranscriptEvent[], from: Transcript = emptyTranscript): Transcript {
  if (events.length === 0) return from;
  const items = from.items.slice();
  owned = items;
  try {
    const start: Transcript = { ...from, items };
    const t = events.reduce(reduceTranscript, start);
    if (t === start) return from;
    return ownedChanged ? t : { ...t, items: from.items };
  } finally {
    owned = null;
    ownedChanged = false;
  }
}

/** The items array buildTranscript's fold made and may change in place; null outside one. */
let owned: TranscriptItem[] | null = null;
/** Whether the fold changed `owned`: when not, the transcript keeps its old array. */
let ownedChanged = false;

function push(t: Transcript, item: TranscriptItem): Transcript {
  if (t.items === owned) {
    owned.push(item);
    ownedChanged = true;
    return t;
  }
  return { ...t, items: [...t.items, item] };
}

/** Keeps the first `length` items. */
function truncate(t: Transcript, length: number): Transcript {
  if (t.items === owned) {
    owned.length = length;
    ownedChanged = true;
    return t;
  }
  return { ...t, items: t.items.slice(0, length) };
}

function setItem(t: Transcript, at: number, item: TranscriptItem): Transcript {
  if (t.items === owned) {
    owned[at] = item;
    ownedChanged = true;
    return t;
  }
  return { ...t, items: replaceAt(t.items, at, item) };
}

function replaceAt<T>(list: readonly T[], at: number, value: T): T[] {
  const copy = list.slice();
  copy[at] = value;
  return copy;
}

/** A text or thinking block marked done; a thinking block keeps the end it had, else ends at `at`. */
function endBlock(block: TurnBlock, at: number): TurnBlock {
  if (block.type === "thinking") return block.done ? block : { ...block, done: true, endedAt: block.endedAt ?? at };
  return block.type === "text" && !block.done ? { ...block, done: true } : block;
}

function upsert(blocks: readonly TurnBlock[], block: TurnBlock): readonly TurnBlock[] {
  const at = blocks.findIndex((b) => b.id === block.id && b.type === block.type);
  return at < 0 ? [...blocks, block] : replaceAt(blocks, at, block);
}

/** Changes the last assistant turn's blocks, starting one when the events began mid-turn or after its footer. */
function updateTurn(t: Transcript, change: (blocks: readonly TurnBlock[]) => readonly TurnBlock[]): Transcript {
  const last = t.items.at(-1);
  if (last?.kind === "assistant") {
    const blocks = change(last.blocks);
    return blocks === last.blocks ? t : setItem(t, t.items.length - 1, { ...last, blocks });
  }
  const blocks = change([]);
  if (blocks.length === 0) return t;
  const turn: Assistant = { kind: "assistant", key: `t:@${String(t.lastSeq)}`, turnId: "", blocks };
  return push(t, turn);
}

/** Changes the newest block `match` finds in any assistant turn; nothing when none does. */
function updateBlock(t: Transcript, match: (block: TurnBlock) => boolean, change: (block: TurnBlock) => TurnBlock): Transcript {
  for (let i = t.items.length - 1; i >= 0; i--) {
    const item = t.items[i];
    if (item?.kind !== "assistant") continue;
    for (let at = item.blocks.length - 1; at >= 0; at--) {
      const block = item.blocks[at];
      if (block === undefined || !match(block)) continue;
      return setItem(t, i, { ...item, blocks: replaceAt(item.blocks, at, change(block)) });
    }
  }
  return t;
}
