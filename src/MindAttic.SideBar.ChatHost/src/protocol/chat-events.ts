/**
 * What a chat tells its UIs (docs/electron/protocol.md section 7): one sequenced stream per chat that every UI renders
 * from. This file imports nothing, so a UI can hold a copy of it.
 */

export interface ChatTodo {
  readonly content: string;
  readonly status: string;
  readonly activeForm: string;
}

export interface ChatUsage {
  readonly input: number;
  readonly output: number;
  readonly cacheRead: number;
  readonly cacheCreation: number;
}

/** `parentToolUseId` names the subagent's tool call a block belongs to; null is the chat's own reply. */
export type ChatEventBody =
  | {
      readonly kind: "session.init";
      readonly sdkSessionId: string;
      readonly model: string;
      readonly tools: readonly string[];
      readonly slashCommands: readonly string[];
      readonly permissionMode: string;
      readonly cwd: string;
    }
  /** A query started to resume the chat's Claude session did; its `session.init` follows. */
  | { readonly kind: "session.resumed"; readonly sdkSessionId: string }
  /** The chat's Claude session could not be resumed, so the messages sent go to a fresh one, whose `session.init` follows. */
  | { readonly kind: "session.resumeFailed"; readonly reason: string }
  /** The chat's title, after `chat.rename` or taken from its first message. */
  | { readonly kind: "title.changed"; readonly title: string }
  /** `userMessageId` is the `chat.send` message the turn answers; null when Claude Code started the turn itself. */
  | {
      readonly kind: "turn.start";
      readonly turnId: string;
      readonly userMessageId: string | null;
      /** The message's text (M.ORCH-T4856), so every window shows it, not only the one that sent it; absent from older transcripts. */
      readonly userText?: string | null;
      /** The images sent with it (M.ORCH-T4901), so every window shows what was sent; absent when none. */
      readonly userImages?: readonly { readonly mediaType: string; readonly dataBase64: string }[];
    }
  | { readonly kind: "text.delta"; readonly blockId: string; readonly text: string; readonly parentToolUseId: string | null }
  | { readonly kind: "thinking.delta"; readonly blockId: string; readonly text: string; readonly parentToolUseId: string | null }
  | { readonly kind: "block.end"; readonly blockId: string }
  /** The whole call, after its `tool.input.delta`s. */
  | {
      readonly kind: "tool.use";
      readonly toolUseId: string;
      readonly name: string;
      readonly input: unknown;
      readonly parentToolUseId: string | null;
    }
  /** A piece of a tool call's input JSON as it is written; `name` is on the first. */
  | { readonly kind: "tool.input.delta"; readonly toolUseId: string; readonly name: string; readonly partialJson: string }
  /** `content` is the result's text, cut to the host's limit when `truncated`. */
  | {
      readonly kind: "tool.result";
      readonly toolUseId: string;
      readonly isError: boolean;
      readonly content: string;
      readonly truncated: boolean;
      readonly parentToolUseId: string | null;
    }
  | { readonly kind: "todo.update"; readonly items: readonly ChatTodo[] }
  /** `costUsd` is this turn's own estimated cost. */
  | {
      readonly kind: "turn.end";
      readonly turnId: string;
      readonly usage: ChatUsage;
      readonly costUsd: number;
      readonly durationMs: number;
      readonly stopReason: string | null;
    }
  | { readonly kind: "error"; readonly message: string; readonly retryable: boolean }
  /**
   * The chat went back to just before the prompt `userMessageId` (M.ORCH-T5519, double-Esc): that prompt and everything
   * after it are gone from the conversation. `sdkSessionId` is the session it forks from on the next message, or null when
   * the next message starts a fresh one.
   */
  | { readonly kind: "transcript.rewound"; readonly userMessageId: string; readonly sdkSessionId: string | null }
  /** The permission mode now in effect, after `chat.setMode`. */
  | { readonly kind: "mode.changed"; readonly permissionMode: string }
  /** The model the next responses use, after `chat.setModel`. */
  | { readonly kind: "model.changed"; readonly model: string }
  /** The messages `chat.send` holds while a turn runs, oldest first; each goes to Claude when the turn before it ends. */
  | { readonly kind: "queue.changed"; readonly pending: readonly ChatQueuedMessage[] }
  /** A CliLite chat's turn waits for free RAM before it starts (M.ORCH-T5494): the MB free, and how many turns may run on it. */
  | { readonly kind: "memory.waiting"; readonly freeMb: number; readonly allowed: number }
  /** A tool waits for the person's answer, given with `chat.permission.respond`. */
  | {
      readonly kind: "permission.request";
      readonly requestId: string;
      readonly toolUseId: string;
      readonly toolName: string;
      readonly input: unknown;
      readonly suggestions: readonly unknown[];
      readonly title: string | null;
      readonly description: string | null;
      readonly allowAlways: boolean;
    }
  /** A request was answered, or denied because the chat was interrupted or closed or the call was cancelled. */
  | { readonly kind: "permission.resolved"; readonly requestId: string; readonly decision: ChatPermissionDecision }
  /** Claude asks the person questions with AskUserQuestion, answered with `chat.question.respond`. */
  | {
      readonly kind: "question.request";
      readonly requestId: string;
      readonly toolUseId: string;
      readonly questions: readonly ChatQuestion[];
    }
  /** A question request was answered, `answers` by question as Claude reads them, or cancelled (`answers` null). */
  | { readonly kind: "question.resolved"; readonly requestId: string; readonly answers: Readonly<Record<string, string>> | null };

export type ChatPermissionDecision = "allow" | "allowAlways" | "deny";

/**
 * A tool call Claude Code asks permission for, as `permission.request` gives it. `suggestions` are the SDK's PermissionUpdate rules it offers to keep;
 * `allowAlways` is false when it offers none or must not offer one, and then only allow and deny are taken.
 */
export interface ChatPermissionRequest {
  readonly requestId: string;
  readonly toolUseId: string;
  readonly toolName: string;
  readonly input: unknown;
  readonly suggestions: readonly unknown[];
  readonly title: string | null;
  readonly description: string | null;
  readonly allowAlways: boolean;
}

export interface ChatQuestionOption {
  readonly label: string;
  readonly description: string;
}

/** One of an AskUserQuestion call's questions; `header` is its short chip label. */
export interface ChatQuestion {
  readonly question: string;
  readonly header: string;
  readonly multiSelect: boolean;
  readonly options: readonly ChatQuestionOption[];
}

/** An AskUserQuestion call waiting for the person, as `question.request` gives it. */
export interface ChatQuestionRequest {
  readonly requestId: string;
  readonly toolUseId: string;
  readonly questions: readonly ChatQuestion[];
}

/** A message held in a chat's queue. */
export interface ChatQueuedMessage {
  readonly messageId: string;
  readonly text: string;
  readonly attachmentCount: number;
}

export type ChatEventKind = ChatEventBody["kind"];

/** `seq` starts at 1 and has no gaps within a chat; `at` is an ISO 8601 UTC time. */
export type ChatEvent = { readonly chatId: string; readonly seq: number; readonly at: string } & ChatEventBody;

/**
 * A transcript's whole block: a block's deltas and its `block.end` kept as one record at the `block.end`'s seq, so the
 * seqs its deltas had are skipped. Only a replay from disk and `chat.history` give one; the live stream never does.
 */
export type ChatBlockBody =
  | { readonly kind: "text.block"; readonly blockId: string; readonly text: string; readonly parentToolUseId: string | null }
  | { readonly kind: "thinking.block"; readonly blockId: string; readonly text: string; readonly parentToolUseId: string | null };

export type ChatBlockEvent = { readonly chatId: string; readonly seq: number; readonly at: string } & ChatBlockBody;

/** What a chat's transcript holds: its events, with each ended block's deltas compacted into one block record. */
export type ChatTranscriptEvent = ChatEvent | ChatBlockEvent;

/** The notification's name on the wire: the kit sends a host's events as `event.<name>`. */
export const chatEventName = "chat.event";

/**
 * `chat.subscribe`'s result: the chat's events from `fromSeq` on, and the seq its next event gets. Events older than
 * the ones ChatHost holds in memory come from the transcript, compacted. `permissions` and `questions` are the requests
 * still waiting for an answer, oldest first, whatever `fromSeq` is.
 */
export interface ChatSubscribed {
  readonly events: readonly ChatTranscriptEvent[];
  readonly nextSeq: number;
  readonly permissions: readonly ChatPermissionRequest[];
  readonly questions: readonly ChatQuestionRequest[];
}

/** One of `chat.models`'s rows: `value` is what `chat.setModel` takes. */
export interface ChatModel {
  readonly value: string;
  readonly displayName: string;
  readonly description: string;
}

/** One of `chat.commands`'s rows: `name` is typed after a slash. */
export interface ChatCommand {
  readonly name: string;
  readonly description: string;
  readonly argumentHint: string;
}

/** `chat.history`'s result: a page of the transcript, oldest first, and whether older events are left. */
export interface ChatHistory {
  readonly events: readonly ChatTranscriptEvent[];
  readonly hasMore: boolean;
}
