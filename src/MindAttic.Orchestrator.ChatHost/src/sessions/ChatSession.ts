import { randomUUID } from "node:crypto";
import type { CanUseTool, Options, SDKMessage, SDKUserMessage, SettingSource } from "@anthropic-ai/claude-agent-sdk";
import { ChatEventLog } from "../events/ChatEvent.js";
import { Normalizer } from "../events/normalize.js";
import type { Logger } from "../log.js";
import type { ChatEvent } from "../protocol/chat-events.js";
import type { ChatInfo, ChatLaunch, ChatPermissionMode, ChatState } from "../protocol/chat-rpc.js";
import { redact } from "../redact.js";
import type { UserContent } from "./Attachments.js";
import { InputQueue } from "./InputQueue.js";

/** What a chat needs of the SDK's Query: its messages, and ending its claude.exe. */
export type ChatQuery = AsyncIterable<SDKMessage> & { close(): void };
/** The SDK's `query` in streaming input mode; a test passes a fake. */
export type QueryFn = (params: { prompt: AsyncIterable<SDKUserMessage>; options: Options }) => ChatQuery;
/** UiHost's `chat.launchEnv` for a login and folder. */
export type LaunchEnvFn = (login: string, cwd: string) => Promise<ChatLaunch>;

export interface ChatSessionOptions {
  readonly chatId: string;
  readonly login: string;
  readonly cwd: string;
  readonly title: string;
  readonly model?: string | undefined;
  readonly permissionMode?: ChatPermissionMode | undefined;
  /** The launch `chat.create` fetched, used by the first query; a restarted query asks again. */
  readonly launch: ChatLaunch;
  readonly queryFn: QueryFn;
  readonly launchEnv: LaunchEnvFn;
  readonly canUseTool: CanUseTool;
  /** Handed each of the chat's events as it is appended. */
  readonly onEvent: (event: ChatEvent) => void;
  readonly log: Logger;
}

interface Run {
  readonly input: InputQueue<SDKUserMessage>;
  readonly query: ChatQuery;
}

const settingSources: readonly SettingSource[] = ["user", "project", "local"];

/** The process environment with the launch's variables on top; null removes one. */
function launchEnvironment(launch: ChatLaunch): Record<string, string | undefined> {
  const removed = new Set(Object.keys(launch.env).filter((name) => launch.env[name] === null));
  const set = Object.entries(launch.env).filter((entry): entry is [string, string] => entry[1] !== null);
  return Object.fromEntries([...Object.entries(process.env).filter(([name]) => !removed.has(name)), ...set]);
}

/**
 * One chat: a long-lived SDK query fed by an input queue, started by the first message. A query that ends or throws
 * while the chat is open is replaced on the next message by one that resumes the Claude session. What the queries say
 * is kept as the chat's events.
 */
export class ChatSession {
  readonly #options: ChatSessionOptions;
  readonly #normalizer = new Normalizer();
  readonly events: ChatEventLog;
  #launch: ChatLaunch | undefined;
  #run: Promise<Run> | undefined;
  #sdkSessionId: string | null = null;
  #turns = 0;
  #asking = 0;
  #closed = false;

  constructor(options: ChatSessionOptions) {
    this.#options = options;
    this.events = new ChatEventLog(options.chatId, options.onEvent);
    this.#launch = options.launch;
  }

  get info(): ChatInfo {
    const { chatId, login, cwd, title, model, permissionMode } = this.#options;
    return {
      chatId,
      login,
      cwd,
      title,
      state: this.#state,
      sdkSessionId: this.#sdkSessionId,
      model: model ?? null,
      permissionMode: permissionMode ?? null,
    };
  }

  get #state(): ChatState {
    if (this.#asking > 0) return "waiting";
    return this.#turns > 0 ? "running" : "idle";
  }

  /** Queues a user message on the chat's query, starting the query when none is running. Returns the message's id. */
  async send(content: UserContent): Promise<string> {
    if (this.#closed) throw new Error("The chat is closed.");
    this.#run ??= this.#start();
    const run = await this.#run;
    const messageId = randomUUID();
    run.input.push({
      type: "user",
      message: { role: "user", content },
      parent_tool_use_id: null,
      uuid: messageId,
    });
    this.#normalizer.sent(messageId);
    this.#turns++;
    return messageId;
  }

  /** Ends the chat's query and its claude.exe; the chat takes no more messages. */
  close(): void {
    if (this.#closed) return;
    this.#closed = true;
    this.#launch = undefined;
    void this.#run?.then(
      (run) => {
        this.#end(run);
      },
      () => undefined,
    );
  }

  #end(run: Run): void {
    run.input.close();
    run.query.close();
  }

  #start(): Promise<Run> {
    const starting = this.#open();
    starting.then(
      (run) => {
        if (this.#closed) this.#end(run);
        else void this.#pump(starting, run);
      },
      () => {
        if (this.#run === starting) this.#run = undefined;
      },
    );
    return starting;
  }

  async #open(): Promise<Run> {
    const { login, cwd, model, permissionMode, queryFn, launchEnv } = this.#options;
    const launch = this.#launch ?? (await launchEnv(login, cwd));
    this.#launch = undefined;
    const sources = launch.settingSources.filter((s): s is SettingSource => (settingSources as readonly string[]).includes(s));
    const options: Options = {
      cwd: launch.cwd || cwd,
      env: launchEnvironment(launch),
      pathToClaudeCodeExecutable: launch.claudeExe,
      settingSources: sources.length > 0 ? sources : [...settingSources],
      includePartialMessages: true,
      canUseTool: this.#canUseTool,
    };
    if (model !== undefined) options.model = model;
    if (permissionMode !== undefined) {
      options.permissionMode = permissionMode;
      if (permissionMode === "bypassPermissions") options.allowDangerouslySkipPermissions = true;
    }
    if (this.#sdkSessionId !== null) options.resume = this.#sdkSessionId;
    const input = new InputQueue<SDKUserMessage>();
    return { input, query: queryFn({ prompt: input, options }) };
  }

  readonly #canUseTool: CanUseTool = async (toolName, input, options) => {
    this.#asking++;
    try {
      return await this.#options.canUseTool(toolName, input, options);
    } finally {
      this.#asking--;
    }
  };

  #ended(message: string): void {
    for (const body of this.#normalizer.ended(message)) this.events.append(body);
  }

  async #pump(starting: Promise<Run>, run: Run): Promise<void> {
    const { chatId, log } = this.#options;
    try {
      for await (const message of run.query) {
        if ("session_id" in message && typeof message.session_id === "string" && message.session_id !== "") {
          this.#sdkSessionId = message.session_id;
        }
        for (const body of this.#normalizer.normalize(message)) this.events.append(body);
        if (message.type === "result" && this.#turns > 0) this.#turns--;
      }
      if (!this.#closed) log.warn("A chat's query ended; its next message starts one that resumes it", { chatId });
      this.#ended("The chat's Claude session ended before it answered.");
    } catch (err) {
      if (!this.#closed) log.warn("A chat's query failed; its next message starts one that resumes it", { chatId, error: err });
      this.#ended(redact(err instanceof Error ? err.message : String(err)));
    } finally {
      this.#end(run);
      if (this.#run === starting) {
        this.#run = undefined;
        this.#turns = 0;
        this.#asking = 0;
      }
    }
  }
}
