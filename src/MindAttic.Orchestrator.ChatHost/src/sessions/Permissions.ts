import { randomUUID } from "node:crypto";
import type { CanUseTool, PermissionResult } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import type { ChatEventBody, ChatPermissionDecision, ChatPermissionRequest } from "../protocol/chat-events.js";

type AskOptions = Parameters<CanUseTool>[2];

interface Pending {
  readonly request: ChatPermissionRequest;
  readonly input: Record<string, unknown>;
  readonly suggestions: AskOptions["suggestions"];
  readonly settle: (result: PermissionResult, decision: ChatPermissionDecision) => void;
}

/** What `chat.permission.respond` hands a request. */
export interface PermissionAnswer {
  readonly decision: ChatPermissionDecision;
  readonly message?: string | undefined;
  readonly updatedInput?: Record<string, unknown> | undefined;
}

const deniedMessage = "The person denied this tool.";

/**
 * A chat's tool permission requests: each tool Claude Code asks about raises `permission.request` and waits for the
 * person's answer. A request is never allowed but by an answer; one the query stops waiting for, or that the chat's
 * interrupt or close ends, is denied. Each request that ends sends `permission.resolved`.
 */
export class Permissions {
  readonly #append: (body: ChatEventBody) => void;
  readonly #pending = new Map<string, Pending>();

  constructor(append: (body: ChatEventBody) => void) {
    this.#append = append;
  }

  /** The requests waiting for an answer, oldest first, for a page that subscribes. */
  get pending(): ChatPermissionRequest[] {
    return [...this.#pending.values()].map((p) => p.request);
  }

  /** Claude Code's `canUseTool`: raises the request and resolves with the person's answer. */
  readonly ask: CanUseTool = (toolName, input, options) => {
    if (options.signal.aborted) return Promise.resolve({ behavior: "deny", message: "The tool call was cancelled." });
    const requestId = randomUUID();
    const suggestions = options.suggestions ?? [];
    const request: ChatPermissionRequest = {
      requestId,
      toolUseId: options.toolUseID,
      toolName,
      input,
      suggestions,
      title: options.title ?? null,
      description: options.description ?? null,
      allowAlways: suggestions.length > 0 && options.suppressAlwaysAllowRule !== true,
    };
    return new Promise<PermissionResult>((resolve) => {
      const onAbort = (): void => {
        this.#settle(requestId, { behavior: "deny", message: "The tool call was cancelled." }, "deny");
      };
      this.#pending.set(requestId, {
        request,
        input,
        suggestions: options.suggestions,
        settle: (result, decision) => {
          options.signal.removeEventListener("abort", onAbort);
          resolve(result);
          this.#append({ kind: "permission.resolved", requestId, decision });
        },
      });
      options.signal.addEventListener("abort", onAbort, { once: true });
      this.#append({ kind: "permission.request", ...request });
    });
  };

  /**
   * Answers a request. allow runs the tool with `updatedInput` when given; allowAlways also hands Claude Code the
   * request's own suggestions, the rules it offered, to keep; deny refuses it with `message`. False when the request is
   * not waiting.
   */
  respond(requestId: string, answer: PermissionAnswer): boolean {
    const pending = this.#pending.get(requestId);
    if (pending === undefined) return false;
    if (answer.decision === "deny") {
      const message = answer.message?.trim() ?? "";
      this.#settle(requestId, { behavior: "deny", message: message === "" ? deniedMessage : message }, "deny");
      return true;
    }
    if (answer.decision === "allowAlways" && !pending.request.allowAlways) {
      throw new BridgeError("refused", "This request offers no rule to keep; allow it once or deny it.");
    }
    const result: PermissionResult = { behavior: "allow", updatedInput: answer.updatedInput ?? pending.input };
    if (answer.decision === "allowAlways" && pending.suggestions !== undefined) result.updatedPermissions = pending.suggestions;
    this.#settle(requestId, result, answer.decision);
    return true;
  }

  /** Denies every waiting request with `message`: the chat was interrupted or closed, or its query ended. */
  denyAll(message: string): void {
    for (const requestId of [...this.#pending.keys()]) this.#settle(requestId, { behavior: "deny", message }, "deny");
  }

  #settle(requestId: string, result: PermissionResult, decision: ChatPermissionDecision): void {
    const pending = this.#pending.get(requestId);
    if (pending === undefined) return;
    this.#pending.delete(requestId);
    pending.settle(result, decision);
  }
}
