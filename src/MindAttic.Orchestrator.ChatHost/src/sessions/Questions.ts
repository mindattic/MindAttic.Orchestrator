import { randomUUID } from "node:crypto";
import type { CanUseTool, PermissionResult } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import type { ChatEventBody, ChatQuestion, ChatQuestionRequest } from "../protocol/chat-events.js";

type AskOptions = Parameters<CanUseTool>[2];

/** The tool Claude Code asks the person questions with. */
export const askUserQuestionTool = "AskUserQuestion";

interface Pending {
  readonly request: ChatQuestionRequest;
  readonly input: Record<string, unknown>;
  readonly settle: (result: PermissionResult, answers: Readonly<Record<string, string>> | null) => void;
}

/** What `chat.question.respond` hands a request: each question's chosen labels, and the free text typed for any. */
export interface QuestionAnswer {
  readonly answers: Readonly<Record<string, string | readonly string[]>>;
  readonly other?: Readonly<Record<string, string>> | undefined;
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** The questions of an AskUserQuestion call's input, or null when it holds none of the shape the tool takes. */
function questionsOf(input: Record<string, unknown>): ChatQuestion[] | null {
  const { questions } = input;
  if (!Array.isArray(questions) || questions.length === 0) return null;
  const read: ChatQuestion[] = [];
  for (const q of questions as unknown[]) {
    if (typeof q !== "object" || q === null) return null;
    const { question, header, multiSelect, options } = q as Record<string, unknown>;
    if (typeof question !== "string" || question === "" || !Array.isArray(options)) return null;
    read.push({
      question,
      header: text(header),
      multiSelect: multiSelect === true,
      options: (options as unknown[]).map((o) => {
        const option = typeof o === "object" && o !== null ? (o as Record<string, unknown>) : {};
        return { label: text(option.label), description: text(option.description) };
      }),
    });
  }
  return read;
}

/**
 * A chat's AskUserQuestion calls: each raises `question.request` with its questions and waits for the person's answer,
 * which runs the tool with the answers in its input, as Claude Code's own question prompt does. One the query stops
 * waiting for, or that the chat's interrupt or close ends, is denied. Each request that ends sends `question.resolved`.
 */
export class Questions {
  readonly #append: (body: ChatEventBody) => void;
  readonly #pending = new Map<string, Pending>();

  constructor(append: (body: ChatEventBody) => void) {
    this.#append = append;
  }

  /** The requests waiting for an answer, oldest first, for a page that subscribes. */
  get pending(): ChatQuestionRequest[] {
    return [...this.#pending.values()].map((p) => p.request);
  }

  /** `canUseTool` for an AskUserQuestion call: raises the request and resolves with the person's answers. */
  ask(input: Record<string, unknown>, options: AskOptions): Promise<PermissionResult> {
    if (options.signal.aborted) return Promise.resolve({ behavior: "deny", message: "The question was cancelled." });
    const questions = questionsOf(input);
    if (questions === null) return Promise.resolve({ behavior: "deny", message: "The question's input could not be read." });
    const requestId = randomUUID();
    const request: ChatQuestionRequest = { requestId, toolUseId: options.toolUseID, questions };
    return new Promise<PermissionResult>((resolve) => {
      const onAbort = (): void => {
        this.#settle(requestId, { behavior: "deny", message: "The question was cancelled." }, null);
      };
      this.#pending.set(requestId, {
        request,
        input,
        settle: (result, answers) => {
          options.signal.removeEventListener("abort", onAbort);
          resolve(result);
          this.#append({ kind: "question.resolved", requestId, answers });
        },
      });
      options.signal.addEventListener("abort", onAbort, { once: true });
      this.#append({ kind: "question.request", ...request });
    });
  }

  /**
   * Answers a request: every question needs a chosen option or free text, a single-select question at most one option,
   * and each chosen label must be one of its options. A multi-select question's labels, and the free text after them,
   * are joined with ", " as Claude Code joins them. False when the request is not waiting.
   */
  respond(requestId: string, answer: QuestionAnswer): boolean {
    const pending = this.#pending.get(requestId);
    if (pending === undefined) return false;
    const { questions } = pending.request;
    const asked = new Set(questions.map((q) => q.question));
    for (const key of [...Object.keys(answer.answers), ...Object.keys(answer.other ?? {})]) {
      if (!asked.has(key)) throw new BridgeError("refused", `"${key}" is not one of this request's questions.`);
    }
    const answers: Record<string, string> = {};
    for (const q of questions) {
      const given = answer.answers[q.question] ?? [];
      const chosen = (typeof given === "string" ? [given] : [...given]).filter((label) => label !== "");
      if (!q.multiSelect && chosen.length > 1) throw new BridgeError("refused", `"${q.question}" takes one option.`);
      const unknown = chosen.find((label) => !q.options.some((o) => o.label === label));
      if (unknown !== undefined) throw new BridgeError("refused", `"${unknown}" is not an option of "${q.question}".`);
      const other = answer.other?.[q.question]?.trim() ?? "";
      if (other !== "" && !q.multiSelect) chosen.length = 0;
      if (other !== "") chosen.push(other);
      if (chosen.length === 0) throw new BridgeError("refused", `"${q.question}" has no answer.`);
      answers[q.question] = chosen.join(", ");
    }
    this.#settle(requestId, { behavior: "allow", updatedInput: { ...pending.input, answers } }, answers);
    return true;
  }

  /** Denies every waiting request with `message`: the chat was interrupted or closed, or its query ended. */
  denyAll(message: string): void {
    for (const requestId of [...this.#pending.keys()]) this.#settle(requestId, { behavior: "deny", message }, null);
  }

  #settle(requestId: string, result: PermissionResult, answers: Readonly<Record<string, string>> | null): void {
    const pending = this.#pending.get(requestId);
    if (pending === undefined) return;
    this.#pending.delete(requestId);
    pending.settle(result, answers);
  }
}
