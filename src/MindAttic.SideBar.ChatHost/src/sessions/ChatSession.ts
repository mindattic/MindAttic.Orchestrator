import { randomUUID } from "node:crypto";
import type { CanUseTool, Options, Query, SDKMessage, SDKUserMessage, SettingSource } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import { ChatEventLog } from "../events/ChatEvent.js";
import { Normalizer } from "../events/normalize.js";
import type { Logger } from "../log.js";
import type { ChatCommand, ChatEvent, ChatEventBody, ChatModel, ChatPermissionRequest, ChatQuestionRequest } from "../protocol/chat-events.js";
import type { ChatInfo, ChatLaunch, ChatPermissionMode, ChatState } from "../protocol/chat-rpc.js";
import { redact } from "../redact.js";
import type { UserContent } from "./Attachments.js";
import { elevatedSpawn } from "./Elevated.js";
import { HeldMessages, InputQueue } from "./InputQueue.js";
import type { LiteGate } from "./LiteGate.js";
import { Permissions, type PermissionAnswer } from "./Permissions.js";
import { askUserQuestionTool, Questions, type QuestionAnswer } from "./Questions.js";

/** What a chat needs of the SDK's Query: its messages, its controls, and ending its claude.exe. */
export type ChatQuery = AsyncIterable<SDKMessage> &
  Pick<Query, "close" | "interrupt" | "setPermissionMode" | "setModel" | "supportedModels" | "supportedCommands">;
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
  /** The engine it runs (chat.create's provider); null or absent for Claude. */
  readonly provider?: string | null | undefined;
  /** The cap a CliLite chat's turns wait on for free RAM (M.ORCH-T5494); none for a chat that is not capped. */
  readonly liteGate?: LiteGate | undefined;
  /**
   * How long after its last turn ends the chat parks itself (M.ORCH-T5503), in ms: a CliLite chat's claude.exe is ended a few
   * seconds after it goes idle rather than at UiHost's idle-park minutes. Absent or 0 for a chat that does not.
   */
  readonly parkAfterTurnMs?: number | undefined;
  /** The launch `chat.create` fetched, used by the first query; a restarted query asks again, as does a restored chat's first. */
  readonly launch?: ChatLaunch | undefined;
  /** The Claude session a restored chat's first query resumes. */
  readonly sdkSessionId?: string | null | undefined;
  /** The claim's agent id its claude.exe runs as (MINDATTIC_AGENT_ID, M.ORCH-T4861); none for a chat no ticket started. */
  readonly agentId?: string | null | undefined;
  /** Whether its claude.exe runs elevated (M.ORCH-T4886), started through a UAC prompt by {@link elevatedSpawn}. */
  readonly elevated?: boolean | undefined;
  /** The seq a restored chat's next event gets; the ones before are in its transcript. */
  readonly firstSeq?: number | undefined;
  readonly queryFn: QueryFn;
  readonly launchEnv: LaunchEnvFn;
  /** Handed each of the chat's events as it is appended. */
  readonly onEvent: (event: ChatEvent) => void;
  /** Called each time a message goes to Claude. */
  readonly onDelivered?: (() => void) | undefined;
  readonly log: Logger;
}

interface Run {
  readonly input: InputQueue<SDKUserMessage>;
  readonly query: ChatQuery;
  /** Whether it was started allowing `bypassPermissions`, which a query cannot be switched to otherwise. */
  readonly allowsBypass: boolean;
  /** Ended to be replaced, not because Claude Code stopped. */
  retired: boolean;
  /** The Claude session it was started to resume; null for a fresh one. */
  readonly resumes: string | null;
  /** Whether Claude Code has said the session started. */
  started: boolean;
  /** The messages put on it before it started, sent again to a fresh query when it cannot resume. */
  readonly unstarted: SDKUserMessage[];
}

/** A message for `chat.send`: what goes to Claude, and what the person sees of it while it is held. */
export interface ChatMessage {
  readonly content: UserContent;
  readonly text: string;
  readonly attachmentCount: number;
  /** The images sent with it, shown on its turn (M.ORCH-T4901). */
  readonly images?: readonly { readonly mediaType: string; readonly dataBase64: string }[];
}

const settingSources: readonly SettingSource[] = ["user", "project", "local"];

/** The variable naming the chat a claude.exe runs for, so the Orchestrator's hooks can tell it from a pane's CLI. */
export const chatIdVariable = "MINDATTIC_CHAT_ID";
/** The variable saying what kind of session a claude.exe is; a chat's is `chat`. */
export const sessionKindVariable = "MINDATTIC_SESSION_KIND";
/** The variable naming the agent a claude.exe runs as: a dispatched ticket's claim (M.ORCH-T4861). */
export const agentIdVariable = "MINDATTIC_AGENT_ID";

/** The process environment with the launch's variables on top (null removes one), marked as chat `chatId`'s. */
function launchEnvironment(launch: ChatLaunch, chatId: string, agentId: string | null | undefined): Record<string, string | undefined> {
  const removed = new Set(Object.keys(launch.env).filter((name) => launch.env[name] === null));
  const set = Object.entries(launch.env).filter((entry): entry is [string, string] => entry[1] !== null);
  return Object.fromEntries([
    ...Object.entries(process.env).filter(([name]) => !removed.has(name)),
    ...set,
    [chatIdVariable, chatId],
    [sessionKindVariable, "chat"],
    ...(agentId ? ([[agentIdVariable, agentId]] satisfies [string, string][]) : []),
  ]);
}

/**
 * One chat: a long-lived SDK query fed by an input queue, started by the first message. A query that ends or throws
 * while the chat is open is replaced on the next message by one that resumes the Claude session. A message sent while a
 * turn runs is held, in sight and cancellable, and goes to Claude when the turns before it end. What the queries say is
 * kept as the chat's events.
 */
export class ChatSession {
  readonly #options: ChatSessionOptions;
  readonly #normalizer = new Normalizer();
  /** The model's context window, from the SDK's last result (M.ORCH-T5517); null until one came. */
  #contextWindow: number | null = null;
  /** After a rewind, the entry the next query resumes the session up to, as a fork (M.ORCH-T5519); null otherwise. */
  #resumeAt: string | null = null;
  readonly events: ChatEventLog;
  readonly #held = new HeldMessages<SDKUserMessage>();
  readonly #permissions: Permissions;
  readonly #questions: Questions;
  #title: string;
  #model: string | undefined;
  #permissionMode: ChatPermissionMode | undefined;
  #launch: ChatLaunch | undefined;
  #run: Promise<Run> | undefined;
  #sdkSessionId: string | null = null;
  /** Each message's text by id until its turn starts, so turn.start carries it (M.ORCH-T4856). */
  readonly #texts = new Map<string, string>();
  readonly #images = new Map<string, NonNullable<ChatMessage["images"]>>();
  #turns = 0;
  /** The gate slot the chat's turns run in, from its first turn until none runs: taken, or being waited for. */
  #slot: Promise<void> | undefined;
  #slotHeld = false;
  /** Gives up the wait for a slot; set only while waiting. */
  #slotWait: AbortController | undefined;
  #closed = false;
  /** When a message last went to Claude or a turn last ended: how long the chat has sat idle (M.ORCH-T4871). */
  #activeAt = Date.now();
  /** The timer that parks the chat once its turns end (M.ORCH-T5503); set only while one is pending. */
  #afterTurnPark: NodeJS.Timeout | undefined;

  constructor(options: ChatSessionOptions) {
    this.#options = options;
    this.events = new ChatEventLog(options.chatId, options.onEvent, options.firstSeq);
    this.#permissions = new Permissions((body) => this.events.append(body));
    this.#questions = new Questions((body) => this.events.append(body));
    this.#launch = options.launch;
    this.#sdkSessionId = options.sdkSessionId ?? null;
    this.#title = options.title;
    this.#model = options.model;
    this.#permissionMode = options.permissionMode;
  }

  get info(): ChatInfo {
    const { chatId, login, cwd } = this.#options;
    return {
      chatId,
      login,
      cwd,
      title: this.#title,
      state: this.#state,
      sdkSessionId: this.#sdkSessionId,
      model: this.#model ?? null,
      permissionMode: this.#permissionMode ?? null,
      provider: this.#options.provider ?? null,
    };
  }

  /** Whether a turn is running now. */
  get running(): boolean {
    return this.#turns > 0;
  }

  /** The messages held until the running turn ends. */
  get heldCount(): number {
    return this.#held.size;
  }

  get #state(): ChatState {
    if (this.#permissions.pending.length > 0 || this.#questions.pending.length > 0) return "waiting";
    return this.#turns > 0 ? "running" : "idle";
  }

  /**
   * Sends a user message to the chat's query, starting the query when none is running, or holds it while a turn runs
   * or other messages are held. Returns the message's id.
   */
  async send(message: ChatMessage): Promise<string> {
    if (this.#closed) throw new Error("The chat is closed.");
    const messageId = randomUUID();
    this.#texts.set(messageId, message.text);
    if (message.images !== undefined && message.images.length > 0) this.#images.set(messageId, message.images);
    const user: SDKUserMessage = {
      type: "user",
      message: { role: "user", content: message.content },
      parent_tool_use_id: null,
      uuid: messageId,
    };
    if (this.#turns > 0 || this.#held.size > 0) {
      this.#held.add({ messageId, text: message.text, attachmentCount: message.attachmentCount, content: user });
      this.#queueChanged();
      return messageId;
    }
    const delivering = this.#deliver(user);
    if (this.#slotWait !== undefined) {
      delivering.catch((err: unknown) => {
        this.#undelivered(err);
      });
      return messageId;
    }
    await delivering;
    return messageId;
  }

  /** Gives the chat a new title. */
  rename(title: string): void {
    if (title === this.#title) return;
    this.#title = title;
    this.events.append({ kind: "title.changed", title });
  }

  /** Drops a held message before it goes to Claude; false when it is not held. */
  dequeue(messageId: string): boolean {
    if (!this.#held.remove(messageId)) return false;
    this.#queueChanged();
    return true;
  }

  /** The permission requests waiting for an answer, oldest first. */
  get permissions(): ChatPermissionRequest[] {
    return this.#permissions.pending;
  }

  /** Answers a permission request; false when it is not waiting. */
  respond(requestId: string, answer: PermissionAnswer): boolean {
    return this.#permissions.respond(requestId, answer);
  }

  /** The AskUserQuestion requests waiting for an answer, oldest first. */
  get questions(): ChatQuestionRequest[] {
    return this.#questions.pending;
  }

  /** Answers an AskUserQuestion request; false when it is not waiting. */
  answer(requestId: string, answer: QuestionAnswer): boolean {
    return this.#questions.respond(requestId, answer);
  }

  /** Claude Code's `canUseTool`: AskUserQuestion goes to the person as questions, every other tool as a permission request. */
  readonly #canUseTool: CanUseTool = (toolName, input, options) =>
    toolName === askUserQuestionTool ? this.#questions.ask(input, options) : this.#permissions.ask(toolName, input, options);

  #denyAll(message: string): void {
    this.#permissions.denyAll(message);
    this.#questions.denyAll(message);
  }

  /**
   * Stops the running turn, denying the permission and question requests it waits on; it ends with its result as usual, and the next
   * held message follows.
   */
  async interrupt(): Promise<void> {
    this.#denyAll("The person interrupted the chat, so the tool was not run.");
    this.#slotWait?.abort();
    const current = await this.#current();
    await current?.run.query.interrupt();
  }

  /**
   * Switches the permission mode, for the running query and the ones after it, and answers the mode now in effect. A
   * query started without allowing `bypassPermissions` cannot take it, so switching to it ends that query while no turn
   * runs and the next message starts one that resumes the session with it allowed.
   */
  async setMode(mode: ChatPermissionMode): Promise<string> {
    const current = await this.#current();
    let now: string = mode;
    if (current !== undefined && mode === "bypassPermissions" && !current.run.allowsBypass) {
      if (this.#turns > 0) {
        throw new BridgeError("refused", "The chat can switch to bypassPermissions once its turn ends or is interrupted.");
      }
      current.run.retired = true;
      this.#end(current.run);
      if (this.#run === current.starting) this.#run = undefined;
    } else if (current !== undefined) {
      now = (await current.run.query.setPermissionMode(mode))?.mode ?? mode;
    }
    this.#permissionMode = now as ChatPermissionMode;
    this.events.append({ kind: "mode.changed", permissionMode: now });
    return now;
  }

  /** Switches the model the chat's next responses use. */
  async setModel(model: string): Promise<void> {
    const current = await this.#current();
    await current?.run.query.setModel(model);
    this.#model = model;
    this.events.append({ kind: "model.changed", model });
  }

  /** The models the chat can switch to; starts the chat's query when none is running. */
  async models(): Promise<ChatModel[]> {
    const models = await (await this.#ensure()).query.supportedModels();
    return models.map(({ value, displayName, description }) => ({ value, displayName, description }));
  }

  /** The slash commands the chat takes; starts the chat's query when none is running. */
  async commands(): Promise<ChatCommand[]> {
    const commands = await (await this.#ensure()).query.supportedCommands();
    return commands.map(({ name, description, argumentHint }) => ({ name, description, argumentHint }));
  }

  /**
   * Parks the chat (M.ORCH-T4871, WPF's idle parking): when its claude.exe has sat with no turn, no held message and no
   * question for `idleMs`, its query ends, as a switch to bypassPermissions ends it, and its next message starts one that
   * resumes the session. The chat stays open with its page and history. True when it parked one.
   */
  async park(idleMs: number, now = Date.now()): Promise<boolean> {
    if (this.#closed || this.#turns > 0 || this.heldCount > 0 || now - this.#activeAt < idleMs) return false;
    if (this.permissions.length > 0 || this.questions.length > 0) return false;
    const current = await this.#current();
    if (current === undefined || this.#turns > 0) return false;
    current.run.retired = true;
    this.#end(current.run);
    if (this.#run === current.starting) this.#run = undefined;
    return true;
  }

  /**
   * Starts the after-turn park timer (M.ORCH-T5503) when the chat has `parkAfterTurnMs` and no turn is left running: when it
   * fires, {@link park} with that idle time ends the claude.exe unless a message, ask or turn came in meanwhile.
   */
  #scheduleAfterTurnPark(): void {
    this.#cancelAfterTurnPark();
    const ms = this.#options.parkAfterTurnMs ?? 0;
    if (!(ms > 0) || this.#closed || this.#turns > 0) return;
    const { chatId, log } = this.#options;
    this.#afterTurnPark = setTimeout(() => {
      this.#afterTurnPark = undefined;
      // Idle 0 here: the timer itself is the idle wait, and a message sent meanwhile cancels it (Date.now() can read a
      // millisecond short of `ms`).
      this.park(0).then(
        (parked) => {
          if (parked) log.info("Parked a CliLite chat after its turn; its next message resumes it", { chatId, ms });
        },
        (err: unknown) => {
          log.warn("A CliLite chat could not be parked after its turn", { chatId, error: err });
        },
      );
    }, ms);
    this.#afterTurnPark.unref();
  }

  /** Stops a pending after-turn park: a message went to Claude, or the chat closed. */
  #cancelAfterTurnPark(): void {
    clearTimeout(this.#afterTurnPark);
    this.#afterTurnPark = undefined;
  }

  /** Ends the chat's query and its claude.exe; the chat takes no more messages. */
  close(): void {
    if (this.#closed) return;
    this.#closed = true;
    this.#cancelAfterTurnPark();
    this.#launch = undefined;
    this.#denyAll("The chat was closed, so the tool was not run.");
    this.#slotWait?.abort();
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

  #ensure(): Promise<Run> {
    if (this.#closed) return Promise.reject(new Error("The chat is closed."));
    this.#run ??= this.#start();
    return this.#run;
  }

  /** The running query, if one is running or starting and starts. */
  async #current(): Promise<{ starting: Promise<Run>; run: Run } | undefined> {
    const starting = this.#run;
    if (starting === undefined) return undefined;
    try {
      return { starting, run: await starting };
    } catch {
      return undefined;
    }
  }

  /** The SDK session the chat resumes, null before its first turn. */
  get sdkSessionId(): string | null {
    return this.#sdkSessionId;
  }

  /** Whether a turn runs or a message waits: a rewind waits for neither. */
  get busy(): boolean {
    return this.#turns > 0 || this.#held.size > 0;
  }

  /**
   * Goes back to just before the prompt `userMessageId` (M.ORCH-T5519): the claude.exe on the session ends, and the next
   * message resumes the session up to `keepThrough` as a fork (Claude Code's own resumeSessionAt + forkSession, on the chat's
   * login), or starts a fresh session when `keepThrough` is null (the prompt was the first).
   */
  async rewound(userMessageId: string, keepThrough: string | null): Promise<void> {
    if (this.#closed) throw new Error("The chat is closed.");
    if (this.busy) throw new Error("The chat is answering; rewind once it has finished.");
    const current = await this.#current();
    if (current !== undefined) {
      current.run.retired = true;
      this.#end(current.run);
      if (this.#run === current.starting) this.#run = undefined;
    }
    if (keepThrough === null) this.#sdkSessionId = null;
    this.#resumeAt = keepThrough;
    this.events.append({ kind: "transcript.rewound", userMessageId, sdkSessionId: this.#sdkSessionId });
  }

  /** The model's context window as the SDK last reported it, for the status line (M.ORCH-T5517); null when not known yet. */
  get contextWindow(): number | null {
    return this.#contextWindow;
  }

  #noteContextWindow(message: { readonly modelUsage?: Readonly<Record<string, { readonly contextWindow?: number }>> }): void {
    const windows = Object.values(message.modelUsage ?? {})
      .map((usage) => usage.contextWindow)
      .filter((size): size is number => typeof size === "number" && size > 0);
    if (windows.length > 0) this.#contextWindow = Math.max(...windows);
  }

  /** Puts a message on the query; a turn counts as running from the moment it is sent. */
  async #deliver(message: SDKUserMessage): Promise<void> {
    this.#turns++;
    this.#activeAt = Date.now();
    this.#cancelAfterTurnPark();
    const slot = this.#takeSlot();
    try {
      await slot;
      const run = await this.#ensure();
      run.input.push(message);
      if (run.resumes !== null && !run.started) run.unstarted.push(message);
      if (message.uuid !== undefined) this.#normalizer.sent(message.uuid, isSlashCommand(message));
      this.#options.onDelivered?.();
    } catch (err) {
      if (this.#turns > 0) this.#turns--;
      if (this.#turns === 0) this.#releaseSlot();
      throw err;
    }
  }

  /**
   * The slot in the gate the chat's turns run in (M.ORCH-T5494): the one it holds or waits for, else a new one, taken
   * now or waited for, the chat saying it waits for memory. None for a chat no gate caps.
   */
  #takeSlot(): Promise<void> | undefined {
    const gate = this.#options.liteGate;
    if (gate === undefined || this.#slot !== undefined) return this.#slot;
    if (gate.tryAcquire()) {
      this.#slotHeld = true;
      this.#slot = Promise.resolve();
      return this.#slot;
    }
    const wait = new AbortController();
    this.#slotWait = wait;
    const { freeMb, allowed } = gate.room;
    this.events.append({ kind: "memory.waiting", freeMb, allowed });
    this.#slot = gate.acquire(wait.signal).then(() => {
      if (wait.signal.aborted || this.#slotWait !== wait) {
        gate.release();
        throw new Error("The wait for memory was given up.");
      }
      this.#slotWait = undefined;
      this.#slotHeld = true;
    });
    return this.#slot;
  }

  /** Gives back the chat's gate slot, or gives up waiting for one, once no turn runs. */
  #releaseSlot(): void {
    const wait = this.#slotWait;
    const held = this.#slotHeld;
    this.#slot = undefined;
    this.#slotWait = undefined;
    this.#slotHeld = false;
    if (held) this.#options.liteGate?.release();
    else wait?.abort();
  }

  /** Sends the oldest held message once no turn runs. One that cannot be sent ends as an `error` and the next follows. */
  #drain(): void {
    if (this.#closed || this.#turns > 0) return;
    const next = this.#held.take();
    if (next === undefined) return;
    this.#queueChanged();
    this.#deliver(next.content).catch((err: unknown) => {
      this.#undelivered(err);
    });
  }

  #undelivered(err: unknown): void {
    this.#options.log.warn("A held chat message could not be sent", { chatId: this.#options.chatId, error: err });
    if (!this.#closed) this.events.append({ kind: "error", message: redact(err instanceof Error ? err.message : String(err)), retryable: true });
    this.#drain();
  }

  #queueChanged(): void {
    this.events.append({ kind: "queue.changed", pending: this.#held.pending });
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
    const { chatId, login, cwd, queryFn, launchEnv } = this.#options;
    const model = this.#model;
    const permissionMode = this.#permissionMode;
    const launch = this.#launch ?? (await launchEnv(login, cwd));
    this.#launch = undefined;
    const sources = launch.settingSources.filter((s): s is SettingSource => (settingSources as readonly string[]).includes(s));
    const options: Options = {
      cwd: launch.cwd || cwd,
      env: launchEnvironment(launch, chatId, this.#options.agentId),
      pathToClaudeCodeExecutable: launch.claudeExe,
      settingSources: sources.length > 0 ? sources : [...settingSources],
      includePartialMessages: true,
      canUseTool: this.#canUseTool,
    };
    if (this.#options.elevated === true) options.spawnClaudeCodeProcess = elevatedSpawn;
    if (model !== undefined) options.model = model;
    if (permissionMode !== undefined) {
      options.permissionMode = permissionMode;
      if (permissionMode === "bypassPermissions") options.allowDangerouslySkipPermissions = true;
    }
    const resumes = this.#sdkSessionId;
    if (resumes !== null) options.resume = resumes;
    if (resumes !== null && this.#resumeAt !== null) {
      options.resumeSessionAt = this.#resumeAt;
      options.forkSession = true;
    }
    this.#resumeAt = null;
    const input = new InputQueue<SDKUserMessage>();
    return {
      input,
      query: queryFn({ prompt: input, options }),
      allowsBypass: options.allowDangerouslySkipPermissions === true,
      retired: false,
      resumes,
      started: false,
      unstarted: [],
    };
  }

  #ended(message: string): void {
    for (const body of this.#normalizer.ended(message)) this.events.append(this.#withText(body));
  }

  /** `body`, a turn.start given the text of the message it answers. */
  #withText(body: ChatEventBody): ChatEventBody {
    if (body.kind !== "turn.start" || body.userMessageId === null) return body;
    const userText = this.#texts.get(body.userMessageId);
    if (userText === undefined) return body;
    const userImages = this.#images.get(body.userMessageId);
    this.#images.delete(body.userMessageId);
    if (userImages !== undefined) {
      this.#texts.delete(body.userMessageId);
      return { ...body, userText, userImages };
    }
    this.#texts.delete(body.userMessageId);
    return { ...body, userText };
  }

  /**
   * A query started to resume a session ended before Claude Code said it started: the session is dropped, the chat says
   * so with `session.resumeFailed`, and the messages put on it go to a fresh query.
   */
  #resumeFailed(run: Run, reason: string): void {
    const { chatId, log } = this.#options;
    log.warn("A chat's Claude session could not be resumed; it starts fresh", { chatId, sdkSessionId: run.resumes, reason });
    if (this.#sdkSessionId === run.resumes) this.#sdkSessionId = null;
    this.#normalizer.ended(reason);
    this.events.append({ kind: "session.resumeFailed", reason });
  }

  #cannotResume(run: Run): boolean {
    return run.resumes !== null && !run.started && !this.#closed && !run.retired;
  }

  async #pump(starting: Promise<Run>, run: Run): Promise<void> {
    const { chatId, log } = this.#options;
    let failed = false;
    try {
      for await (const message of run.query) {
        // A retired run (parked, rewound, or ended for a mode switch while no turn ran) is winding down: what it still says
        // is not the chat's any more, and a message sent meanwhile belongs to the next run (M.ORCH-T5520).
        if (run.retired) break;
        if (message.type === "system" && message.subtype === "init" && !run.started) {
          run.started = true;
          run.unstarted.length = 0;
          if (run.resumes !== null) this.events.append({ kind: "session.resumed", sdkSessionId: message.session_id });
        }
        if ("session_id" in message && typeof message.session_id === "string" && message.session_id !== "") {
          this.#sdkSessionId = message.session_id;
        }
        for (const body of this.#normalizer.normalize(message)) this.events.append(this.#withText(body));
        if (message.type === "result") this.#noteContextWindow(message);
        if (message.type === "result" && this.#turns > 0) {
          this.#turns--;
          this.#activeAt = Date.now();
          if (this.#turns === 0) this.#releaseSlot();
          this.#drain();
          this.#scheduleAfterTurnPark();
        }
      }
      if (!run.retired && this.#cannotResume(run)) {
        failed = true;
        this.#resumeFailed(run, "The Claude session ended before it started.");
      } else if (!run.retired) {
        if (!this.#closed) log.warn("A chat's query ended; its next message starts one that resumes it", { chatId });
        this.#ended("The chat's Claude session ended before it answered.");
      }
    } catch (err) {
      const reason = redact(err instanceof Error ? err.message : String(err));
      if (!run.retired && this.#cannotResume(run)) {
        failed = true;
        this.#resumeFailed(run, reason);
      } else if (!run.retired) {
        if (!this.#closed) log.warn("A chat's query failed; its next message starts one that resumes it", { chatId, error: err });
        this.#ended(reason);
      }
    } finally {
      this.#end(run);
      if (this.#run === starting) {
        this.#denyAll("The chat's Claude session ended, so the tool was not run.");
        this.#run = undefined;
        if (this.#slotWait === undefined) {
          this.#turns = 0;
          this.#releaseSlot();
        }
        if (failed) this.#resend(run.unstarted);
        this.#drain();
      }
    }
  }

  /** Puts the messages a query that could not resume took on a fresh one, in order, before any held message. */
  #resend(messages: readonly SDKUserMessage[]): void {
    for (const message of messages) {
      this.#deliver(message).catch((err: unknown) => {
        this.#options.log.warn("A chat message could not be sent to a fresh session", { chatId: this.#options.chatId, error: err });
        this.events.append({ kind: "error", message: redact(err instanceof Error ? err.message : String(err)), retryable: true });
      });
    }
  }
}

/** Whether a user message is a slash command: its text starts with "/" (M.ORCH-T5510). */
export function isSlashCommand(message: SDKUserMessage): boolean {
  const content = message.message.content;
  let text: string | undefined;
  if (typeof content === "string") text = content;
  else {
    for (const block of content) {
      if (block.type === "text") {
        text = block.text;
        break;
      }
    }
  }
  return typeof text === "string" && text.trimStart().startsWith("/");
}
