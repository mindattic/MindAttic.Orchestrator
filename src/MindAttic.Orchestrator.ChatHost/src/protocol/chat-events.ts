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
  /** `userMessageId` is the `chat.send` message the turn answers; null when Claude Code started the turn itself. */
  | { readonly kind: "turn.start"; readonly turnId: string; readonly userMessageId: string | null }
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
  | { readonly kind: "error"; readonly message: string; readonly retryable: boolean };

export type ChatEventKind = ChatEventBody["kind"];

/** `seq` starts at 1 and has no gaps within a chat; `at` is an ISO 8601 UTC time. */
export type ChatEvent = { readonly chatId: string; readonly seq: number; readonly at: string } & ChatEventBody;

/** The notification's name on the wire: the kit sends a host's events as `event.<name>`. */
export const chatEventName = "chat.event";

/** `chat.subscribe`'s result: the chat's events from `fromSeq` on, and the seq its next event gets. */
export interface ChatSubscribed {
  readonly events: readonly ChatEvent[];
  readonly nextSeq: number;
}
