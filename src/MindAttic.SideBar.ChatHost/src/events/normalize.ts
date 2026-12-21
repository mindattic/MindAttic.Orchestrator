import { randomUUID } from "node:crypto";
import type { SDKAssistantMessage, SDKMessage, SDKPartialAssistantMessage, SDKResultMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import type { ChatEventBody, ChatTodo } from "../protocol/chat-events.js";

export interface NormalizerOptions {
  /** The most characters of a tool result's text an event carries. */
  readonly toolResultMaxChars?: number;
}

export const defaultToolResultMaxChars = 20_000;
const retryableErrors: readonly string[] = ["rate_limit", "overloaded", "server_error"];

interface Block {
  readonly blockId: string;
  readonly tool: { readonly id: string; readonly name: string } | null;
}

/** The message being streamed for the chat itself or for one subagent. */
interface Stream {
  readonly messageId: string;
  readonly blocks: Map<number, Block>;
}

/** The message a turn's first frame is stamped with. */
interface Answering {
  readonly user_message_uuid?: string;
  readonly user_message_uuids?: string[];
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

/** A tool call block of any kind (tool_use, server_tool_use, mcp_tool_use): its id and name, and its input when whole. */
export function toolCall(block: unknown): { id: string; name: string; input: unknown } | null {
  if (!isRecord(block) || typeof block.type !== "string" || !block.type.endsWith("tool_use")) return null;
  if (typeof block.id !== "string" || typeof block.name !== "string") return null;
  return { id: block.id, name: block.name, input: block.input };
}

export function todos(input: unknown): ChatTodo[] | null {
  if (!isRecord(input) || !Array.isArray(input.todos)) return null;
  return input.todos.filter(isRecord).map((todo) => ({
    content: typeof todo.content === "string" ? todo.content : "",
    status: typeof todo.status === "string" ? todo.status : "pending",
    activeForm: typeof todo.activeForm === "string" ? todo.activeForm : "",
  }));
}

/** A tool result's content as text; a part that is not text is named by its type. */
export function resultText(content: unknown): string {
  if (typeof content === "string") return content;
  if (!Array.isArray(content)) return "";
  return content
    .filter(isRecord)
    .map((part) => (part.type === "text" && typeof part.text === "string" ? part.text : `[${String(part.type)}]`))
    .join("\n");
}

/**
 * Turns one chat's SDK messages into its events. A turn starts at the first frame after the last one ended and ends
 * at its result; text and thinking come from the partial stream, and from the whole assistant message only when that
 * message was not streamed.
 */
export class Normalizer {
  readonly #toolResultMaxChars: number;
  readonly #streams = new Map<string, Stream>();
  readonly #streamed = new Set<string>();
  #pending: string[] = [];
  /** The sent messages that were slash commands (M.ORCH-T5510): a local command such as /context answers without a model turn. */
  readonly #slash = new Set<string>();
  /** The running turn answers a slash command. */
  #turnSlash = false;
  #turnId: string | null = null;
  #cost = 0;

  constructor(options: NormalizerOptions = {}) {
    this.#toolResultMaxChars = options.toolResultMaxChars ?? defaultToolResultMaxChars;
  }

  /** A user message was queued on the query: a turn that names none answers the oldest one. */
  sent(messageId: string, slashCommand = false): void {
    this.#pending.push(messageId);
    if (slashCommand) this.#slash.add(messageId);
  }

  normalize(message: SDKMessage): ChatEventBody[] {
    switch (message.type) {
      case "system":
        if (message.subtype !== "init") return [];
        return [
          {
            kind: "session.init",
            sdkSessionId: message.session_id,
            model: message.model,
            tools: message.tools,
            slashCommands: message.slash_commands,
            permissionMode: message.permissionMode,
            cwd: message.cwd,
          },
        ];
      case "stream_event":
        return [...this.#begin(message), ...this.#partial(message)];
      case "assistant":
        return [...this.#begin(message), ...this.#assistant(message)];
      case "user":
        return this.#toolResults(message);
      case "result":
        return [...this.#begin(message), ...this.#result(message)];
      default:
        return [];
    }
  }

  /** The query ended or failed: every turn running or still queued on it ends with `message` as its error. */
  ended(message: string): ChatEventBody[] {
    this.#streams.clear();
    this.#streamed.clear();
    const out: ChatEventBody[] = [];
    while (this.#turnId !== null || this.#pending.length > 0) {
      out.push(...this.#begin({}));
      out.push(
        { kind: "error", message, retryable: true },
        {
          kind: "turn.end",
          turnId: this.#turnId ?? "",
          usage: { input: 0, output: 0, cacheRead: 0, cacheCreation: 0 },
          costUsd: 0,
          durationMs: 0,
          stopReason: null,
        },
      );
      this.#turnId = null;
    }
    return out;
  }

  #begin(message: Answering): ChatEventBody[] {
    if (this.#turnId !== null) return [];
    this.#turnId = randomUUID();
    const answered = message.user_message_uuids ?? (message.user_message_uuid === undefined ? [] : [message.user_message_uuid]);
    let userMessageId = message.user_message_uuid ?? null;
    if (answered.length > 0) this.#pending = this.#pending.filter((id) => !answered.includes(id));
    else userMessageId = this.#pending.shift() ?? null;
    const ids = answered.length > 0 ? answered : userMessageId === null ? [] : [userMessageId];
    this.#turnSlash = ids.some((id) => this.#slash.has(id));
    for (const id of ids) this.#slash.delete(id);
    return [{ kind: "turn.start", turnId: this.#turnId, userMessageId }];
  }

  #partial(message: SDKPartialAssistantMessage): ChatEventBody[] {
    const parentToolUseId = message.parent_tool_use_id;
    const key = parentToolUseId ?? "";
    const event = message.event;
    switch (event.type) {
      case "message_start":
        this.#streams.set(key, { messageId: event.message.id, blocks: new Map() });
        this.#streamed.add(event.message.id);
        return [];
      case "content_block_start": {
        const stream = this.#streams.get(key);
        if (stream === undefined) return [];
        const blockId = `${stream.messageId}:${String(event.index)}`;
        const call = toolCall(event.content_block);
        stream.blocks.set(event.index, { blockId, tool: call });
        if (call !== null) return [{ kind: "tool.input.delta", toolUseId: call.id, name: call.name, partialJson: "" }];
        if (event.content_block.type === "text" && event.content_block.text !== "") {
          return [{ kind: "text.delta", blockId, text: event.content_block.text, parentToolUseId }];
        }
        return [];
      }
      case "content_block_delta": {
        const block = this.#streams.get(key)?.blocks.get(event.index);
        if (block === undefined) return [];
        const delta = event.delta;
        if (delta.type === "text_delta") return [{ kind: "text.delta", blockId: block.blockId, text: delta.text, parentToolUseId }];
        if (delta.type === "thinking_delta") {
          return [{ kind: "thinking.delta", blockId: block.blockId, text: delta.thinking, parentToolUseId }];
        }
        if (delta.type === "input_json_delta" && block.tool !== null) {
          return [{ kind: "tool.input.delta", toolUseId: block.tool.id, name: block.tool.name, partialJson: delta.partial_json }];
        }
        return [];
      }
      case "content_block_stop": {
        const stream = this.#streams.get(key);
        const block = stream?.blocks.get(event.index);
        if (stream === undefined || block === undefined) return [];
        stream.blocks.delete(event.index);
        return [{ kind: "block.end", blockId: block.blockId }];
      }
      case "message_stop":
        this.#streams.delete(key);
        return [];
      default:
        return [];
    }
  }

  #assistant(message: SDKAssistantMessage): ChatEventBody[] {
    const parentToolUseId = message.parent_tool_use_id;
    const streamed = this.#streamed.has(message.message.id);
    const out: ChatEventBody[] = [];
    const said: string[] = [];
    message.message.content.forEach((block, index) => {
      const blockId = `${message.uuid}:${String(index)}`;
      const call = toolCall(block);
      if (call !== null) {
        out.push({ kind: "tool.use", toolUseId: call.id, name: call.name, input: call.input, parentToolUseId });
        const items = call.name === "TodoWrite" ? todos(call.input) : null;
        if (items !== null) out.push({ kind: "todo.update", items });
      } else if (block.type === "text") {
        said.push(block.text);
        if (!streamed) out.push({ kind: "text.delta", blockId, text: block.text, parentToolUseId }, { kind: "block.end", blockId });
      } else if (block.type === "thinking" && !streamed) {
        out.push({ kind: "thinking.delta", blockId, text: block.thinking, parentToolUseId }, { kind: "block.end", blockId });
      }
    });
    if (message.error !== undefined) {
      out.push({ kind: "error", message: said.join("\n") || message.error, retryable: retryableErrors.includes(message.error) });
    }
    return out;
  }

  #toolResults(message: SDKUserMessage): ChatEventBody[] {
    const content = message.message.content;
    if (typeof content === "string") return [];
    const out: ChatEventBody[] = [];
    for (const block of content) {
      if (block.type !== "tool_result") continue;
      const text = resultText(block.content);
      const truncated = text.length > this.#toolResultMaxChars;
      out.push({
        kind: "tool.result",
        toolUseId: block.tool_use_id,
        isError: block.is_error === true,
        content: truncated ? text.slice(0, this.#toolResultMaxChars) : text,
        truncated,
        parentToolUseId: message.parent_tool_use_id,
      });
    }
    return out;
  }

  #result(message: SDKResultMessage): ChatEventBody[] {
    const out: ChatEventBody[] = [];
    if (message.subtype !== "success") {
      out.push({
        kind: "error",
        message: message.errors.join("\n") || message.subtype,
        retryable: message.subtype === "error_during_execution",
      });
    } else if (message.is_error) {
      out.push({ kind: "error", message: message.result, retryable: true });
    } else if (message.num_turns === 0 && message.result.trim() !== "" && this.#turnSlash) {
      // A local slash command's output (/context, /cost…, M.ORCH-T5510): it answers without the model, in the result's text,
      // and is shown as the turn's answer, as Claude Code prints it.
      const blockId = `local-${this.#turnId ?? randomUUID()}`;
      out.push({ kind: "text.delta", blockId, text: message.result, parentToolUseId: null }, { kind: "block.end", blockId });
    } else if (message.num_turns === 0 && message.result.trim() !== "") {
      // The prompt never reached the model (M.ORCH-T4915): a hook blocked it, and the SDK says so only in the result's text,
      // which the page would otherwise never show.
      out.push({ kind: "error", message: message.result, retryable: false });
    }
    // The SDK's cost is the query's running total; a query that resumes a session may start again below the last one.
    const total = message.total_cost_usd;
    const costUsd = total >= this.#cost ? total - this.#cost : total;
    this.#cost = total;
    out.push({
      kind: "turn.end",
      turnId: this.#turnId ?? "",
      usage: {
        input: message.usage.input_tokens,
        output: message.usage.output_tokens,
        cacheRead: message.usage.cache_read_input_tokens,
        cacheCreation: message.usage.cache_creation_input_tokens,
      },
      costUsd,
      durationMs: message.duration_ms,
      stopReason: message.stop_reason,
    });
    this.#turnId = null;
    this.#streams.clear();
    this.#streamed.clear();
    return out;
  }
}
