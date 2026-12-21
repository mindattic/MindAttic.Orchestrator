import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import path from "node:path";
import { BridgeError } from "@mindattic/electron-bridge";
import { liteProvider } from "../engines/lite.js";
import type { Logger } from "../log.js";
import type { ChatCommand, ChatEvent, ChatHistory, ChatModel, ChatSubscribed, ChatTranscriptEvent } from "../protocol/chat-events.js";
import type {
  ChatCloseParams,
  ChatCreated,
  ChatCreateParams,
  ChatDequeueParams,
  ChatHistoryParams,
  ChatIdParams,
  ChatInfo,
  ChatLaunch,
  ChatPermissionRespondParams,
  ChatQuestionRespondParams,
  ChatRenameParams,
  ChatReopenParams,
  ChatSearchFilesParams,
  ChatSendParams,
  ChatSent,
  ChatSetModelParams,
  ChatSetModeParams,
  ChatSubscribeParams,
  ChatUnsubscribeParams,
  ChatRewindParams,
} from "../protocol/chat-rpc.js";
import type { ChatIndex, ChatIndexEntry } from "../store/ChatIndex.js";
import type { TranscriptStore } from "../store/TranscriptStore.js";
import { defaultImageMaxBytes, userContent } from "./Attachments.js";
import { ChatSession, type LaunchEnvFn, type QueryFn } from "./ChatSession.js";
import { FileSearch, type FileMatch } from "./FileSearch.js";
import { configDirOf, findSessionFile, importHistory } from "./ImportHistory.js";
import { cliLiteParkMs, LiteGate } from "./LiteGate.js";
import { projectSessionStartCommands, runSessionStartHooks, writeOpenChats } from "./RepoHooks.js";
import { runShell, type ChatShellResult } from "./ShellMode.js";
import { rewindPoint } from "./Rewind.js";
import { contextTokensOf, runStatusLine, statusInput, statusLineSettingFor, type ChatStatusLine } from "./StatusLine.js";
import { keptPermissionMode, nextSeqAfter, titleFromMessage } from "./Resume.js";

export interface SessionManagerOptions {
  readonly queryFn: QueryFn;
  /** Engines for chats of other providers, by provider key (M.ORCH-T4883); a chat whose provider has none runs `queryFn`. */
  readonly engines?: Readonly<Record<string, QueryFn>>;
  readonly launchEnv: LaunchEnvFn;
  readonly log: Logger;
  /** Where image attachments are kept. */
  readonly imagesDir: string;
  /** The largest image attachment taken, in bytes. */
  readonly imageMaxBytes?: number;
  readonly files?: FileSearch;
  /** Where each chat's events are written. */
  readonly transcripts: TranscriptStore;
  /** The chats made, kept across restarts. */
  readonly index: ChatIndex;
  /** Sends a `chat.event` notification to the connected clients. */
  readonly emit: (event: ChatEvent) => void;
}

const defaultSearchLimit = 20;

/** Events a query writes as it starts, not anyone's activity: a restored chat's first query writes them without a word sent. */
const startupKinds = new Set(["session.init", "session.resumed", "session.resumeFailed"]);

/** When the chat last saw activity: its transcript's last event other than a query starting, else when it was made. */
function lastActiveAt(events: readonly ChatTranscriptEvent[] | undefined, createdAt: string): number {
  let last = Number.NaN;
  for (const event of events ?? []) {
    if (startupKinds.has(event.kind)) continue;
    const at = Date.parse(event.at);
    if (!(at <= last)) last = at;
  }
  return Number.isNaN(last) ? Date.parse(createdAt) : last;
}

/** ChatHost's gauges and totals for its flow report: counts only, never chat text. */
export interface ChatFlow {
  readonly chatsOpen: number;
  readonly turnsRunning: number;
  readonly heldMessages: number;
  readonly waitingAsks: number;
  /** Chat events taken since ChatHost started. */
  readonly eventsTotal: number;
  /** Messages sent to Claude since ChatHost started. */
  readonly messagesTotal: number;
}

/**
 * ChatHost's open chats, by id: `chat.create`, `chat.send`, `chat.dequeue`, `chat.interrupt`, `chat.setMode`,
 * `chat.setModel`, `chat.models`, `chat.commands`, `chat.permission.respond`, `chat.question.respond`, `chat.list`, `chat.subscribe`,
 * `chat.unsubscribe`, `chat.history`, `chat.searchFiles`, `chat.rename`, `chat.reopen` and `chat.close`. A chat's events are written to
 * its transcript and sent while a client session is subscribed to it. The chats left open when ChatHost stopped come back with
 * `restore`, and start no claude.exe until a message or a control needs one; their next query resumes their Claude session.
 */
export class SessionManager {
  readonly #options: SessionManagerOptions;
  readonly #chats = new Map<string, ChatSession>();
  #parkMinutes = 0;
  #parkTimer: NodeJS.Timeout | undefined;
  #archiveHours = 0;
  #archiveTimer: NodeJS.Timeout | undefined;
  /** Each open chat's last activity, in ms since the epoch: what archiving measures idle from. */
  readonly #activeAt = new Map<string, number>();
  readonly #subscribers = new Map<string, Set<string>>();
  /** The chats made without a title, which take one from their first message. */
  readonly #untitled = new Set<string>();
  readonly #files: FileSearch;
  /** How many CliLite turns may run at once, from free RAM (M.ORCH-T5494). */
  readonly #liteGate = new LiteGate();
  #eventsTotal = 0;
  #messagesTotal = 0;

  constructor(options: SessionManagerOptions) {
    this.#options = options;
    this.#files = options.files ?? new FileSearch();
  }

  async create(params: ChatCreateParams): Promise<ChatCreated> {
    const { launchEnv, log, index } = this.#options;
    const launch = await launchEnv(params.login, params.cwd);
    const chatId = randomUUID();
    const cwd = launch.cwd || params.cwd;
    const title = params.title ?? (path.basename(cwd) || cwd);
    const entry = {
      chatId,
      login: params.login,
      cwd,
      title,
      sdkSessionId: params.resume ?? null,
      model: params.model ?? null,
      permissionMode: params.permissionMode ?? null,
      agentId: params.agentId ?? null,
      provider: params.provider !== undefined && params.provider !== "Claude" ? params.provider : null,
      elevated: params.elevated === true,
    };
    if (entry.elevated && entry.provider !== null) throw new BridgeError("refused", "Only a Claude chat runs elevated.");
    if (entry.provider !== null && this.#options.engines?.[entry.provider] === undefined)
      throw new BridgeError("refused", `ChatHost has no ${entry.provider} engine.`);
    index.add(entry);
    if (params.title === undefined) this.#untitled.add(chatId);
    // A resumed session's earlier turns go first, so the page shows the conversation it continues (M.ORCH-T4856).
    const history = params.resume === undefined || entry.provider !== null ? [] : await importHistory(launch.env, params.resume);
    history.forEach((event, index) => {
      this.#options.transcripts.append({ chatId, seq: index + 1, at: event.at, ...event.body });
    });
    this.#open(entry, launch, history.length + 1);
    this.#activeAt.set(chatId, Date.now());
    log.info("Chat created", { chatId, provider: entry.provider ?? "Claude", login: params.login, cwd, billing: launch.billing, resumes: params.resume !== undefined, history: history.length });
    this.#publishOpenChats();
    // M.ORCH-T5513: a CliLite's repo services start as it opens, not at its first message (Prose's and IdiotProof's Hubs).
    if (entry.provider === liteProvider) void this.#runRepoHooks(chatId, cwd, launch.env);
    return { chatId };
  }

  /**
   * Brings back every chat left open when ChatHost last stopped, each continuing its transcript's seqs. One idle past
   * ArchiveIdleChatHours (when already known) is archived instead (M.ORCH-T5106).
   */
  async restore(): Promise<void> {
    const open = this.#options.index.list().filter((entry) => entry.closedAt === null && !this.#chats.has(entry.chatId));
    const restored = await Promise.all(open.map((entry) => this.#restore(entry, true)));
    const count = restored.filter(Boolean).length;
    if (count > 0) this.#options.log.info("Chats restored", { count });
  }

  /** Brings a closed chat back; its next message resumes its Claude session. A chat already open is left as it is. */
  async reopen(params: ChatReopenParams): Promise<void> {
    if (this.#chats.has(params.chatId)) return;
    const entry = this.#options.index.get(params.chatId);
    if (entry === undefined) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    await this.#restore(entry, false);
    // Reopening is activity: the chat gets a whole ArchiveIdleChatHours before it is archived again.
    this.#activeAt.set(params.chatId, Date.now());
    this.#options.index.update(params.chatId, { closedAt: null });
    this.#options.log.info("Chat reopened", { chatId: params.chatId });
  }

  /** Renames a chat, open or closed. */
  rename(params: ChatRenameParams): void {
    const { chatId, title } = params;
    const chat = this.#chats.get(chatId);
    if (chat === undefined && this.#options.index.get(chatId) === undefined) throw new BridgeError("notFound", `No chat ${chatId} is known.`);
    this.#untitled.delete(chatId);
    chat?.rename(title);
    this.#options.index.update(chatId, { title });
  }

  /** Opens a known chat from its transcript; with `archiveIdle`, archives it instead when idle past ArchiveIdleChatHours. */
  async #restore(entry: ChatIndexEntry, archiveIdle: boolean): Promise<boolean> {
    const events = await this.#options.transcripts.read(entry.chatId);
    const activeAt = lastActiveAt(events, entry.createdAt);
    if (archiveIdle && this.#idlePastArchive(activeAt)) {
      this.#options.index.update(entry.chatId, { closedAt: new Date().toISOString() });
      this.#options.log.info("Archived an idle chat instead of restoring it", { chatId: entry.chatId, hours: this.#archiveHours });
      return false;
    }
    if (this.#chats.has(entry.chatId)) return false;
    this.#open(entry, undefined, nextSeqAfter(events));
    this.#publishOpenChats();
    this.#activeAt.set(entry.chatId, activeAt);
    return true;
  }

  #idlePastArchive(activeAt: number, now = Date.now()): boolean {
    return this.#archiveHours > 0 && now - activeAt > this.#archiveHours * 3_600_000;
  }

  #open(entry: Omit<ChatIndexEntry, "createdAt" | "updatedAt" | "closedAt">, launch: ChatLaunch | undefined, firstSeq: number): void {
    const { launchEnv, log, emit, transcripts, index } = this.#options;
    const queryFn = (entry.provider ? this.#options.engines?.[entry.provider] : undefined) ?? this.#options.queryFn;
    const { chatId } = entry;
    this.#chats.set(
      chatId,
      new ChatSession({
        chatId,
        login: entry.login,
        cwd: entry.cwd,
        title: entry.title,
        model: entry.model ?? undefined,
        permissionMode: keptPermissionMode(entry.permissionMode),
        provider: entry.provider,
        liteGate: entry.provider === liteProvider ? this.#liteGate : undefined,
        // M.ORCH-T5503: a CliLite chat ends its claude.exe a few seconds after each turn; its next message resumes it.
        parkAfterTurnMs: entry.provider === liteProvider ? cliLiteParkMs() : undefined,
        sdkSessionId: entry.sdkSessionId,
        agentId: entry.agentId,
        elevated: entry.elevated === true,
        firstSeq,
        launch,
        queryFn,
        launchEnv,
        onEvent: (event) => {
          this.#eventsTotal++;
          transcripts.append(event);
          if (!startupKinds.has(event.kind)) this.#activeAt.set(chatId, Date.now());
          if (event.kind === "session.init") {
            index.update(chatId, { sdkSessionId: event.sdkSessionId, model: event.model, permissionMode: event.permissionMode });
          } else if (event.kind === "mode.changed") {
            index.update(chatId, { permissionMode: event.permissionMode });
          } else if (event.kind === "model.changed") {
            index.update(chatId, { model: event.model });
          } else if (event.kind === "transcript.rewound") {
            index.update(chatId, { sdkSessionId: event.sdkSessionId });
          } else if (event.kind === "session.resumeFailed") {
            index.update(chatId, { sdkSessionId: null });
          } else if (event.kind === "turn.end") {
            index.update(chatId, {});
          }
          if (this.#subscribers.has(chatId)) emit(event);
        },
        onDelivered: () => {
          this.#messagesTotal++;
        },
        log,
      }),
    );
  }

  async send(params: ChatSendParams): Promise<ChatSent> {
    const chat = this.#chat(params.chatId);
    const { imagesDir, imageMaxBytes = defaultImageMaxBytes } = this.#options;
    const attachments = params.attachments ?? [];
    const content = await userContent(params.text, attachments, { cwd: chat.info.cwd, imagesDir, imageMaxBytes });
    if (this.#untitled.has(params.chatId)) {
      const title = titleFromMessage(params.text);
      if (title !== null) this.rename({ chatId: params.chatId, title });
    }
    // Every image sent rides on its turn, so every window shows what was sent (M.ORCH-T4901); userContent above already refused
    // one over imageMaxBytes.
    const images = attachments.flatMap((a) => (a.kind === "image" ? [{ mediaType: a.mediaType, dataBase64: a.dataBase64 }] : []));
    return { messageId: await chat.send({ content, text: params.text, attachmentCount: attachments.length, images }) };
  }

  dequeue(params: ChatDequeueParams): void {
    if (!this.#chat(params.chatId).dequeue(params.messageId)) {
      throw new BridgeError("notFound", `No message ${params.messageId} is held in chat ${params.chatId}.`);
    }
  }

  interrupt(params: ChatIdParams): Promise<void> {
    return this.#chat(params.chatId).interrupt();
  }

  async setMode(params: ChatSetModeParams): Promise<{ permissionMode: string }> {
    return { permissionMode: await this.#chat(params.chatId).setMode(params.mode) };
  }

  setModel(params: ChatSetModelParams): Promise<void> {
    return this.#chat(params.chatId).setModel(params.model);
  }

  models(params: ChatIdParams): Promise<ChatModel[]> {
    return this.#chat(params.chatId).models();
  }

  /**
   * The chat's status line (M.ORCH-T5514): its login's statusLine command run as Claude Code runs it, with the chat's status
   * JSON on stdin. Null text with no command, or when the command fails or prints nothing.
   */
  async statusLine(params: ChatIdParams): Promise<ChatStatusLine> {
    const entry = this.#options.index.get(params.chatId);
    if (entry === undefined) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    const launch = await this.#options.launchEnv(entry.login, entry.cwd);
    const configDir = configDirOf(launch.env);
    const setting = statusLineSettingFor(configDir, entry.cwd);
    if (!setting) return { text: null, refreshSeconds: null };
    const transcriptPath = entry.sdkSessionId ? ((await findSessionFile(configDir, entry.sdkSessionId)) ?? null) : null;
    const input = statusInput({
      sessionId: entry.sdkSessionId,
      transcriptPath,
      cwd: entry.cwd,
      model: entry.model,
      permissionMode: entry.permissionMode,
      costUsd: 0,
      durationMs: 0,
      contextTokens: contextTokensOf(transcriptPath),
      contextWindow: this.#chats.get(params.chatId)?.contextWindow ?? null,
    });
    const text = await runStatusLine(setting.command, input, entry.cwd, envFrom(launch.env));
    return { text, refreshSeconds: setting.refreshInterval ?? null };
  }

  /** Runs a `!` line's command in the chat's folder on its login's env, with no model turn (M.ORCH-T5515). */
  async shell(params: { readonly chatId: string; readonly command: string }): Promise<ChatShellResult> {
    const entry = this.#options.index.get(params.chatId);
    if (entry === undefined) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    const launch = await this.#options.launchEnv(entry.login, entry.cwd);
    const result = await runShell(params.command, entry.cwd, envFrom(launch.env));
    this.#options.log.info("Chat shell command ran", { chatId: params.chatId, code: result.code, timedOut: result.timedOut });
    return result;
  }

  /**
   * Double-Esc's rewind (M.ORCH-T5519): finds the entry before the prompt `userMessageId` in the chat's session, and the
   * chat's next message resumes the session up to that entry as a fork (a fresh session when the prompt was the first).
   * The old session stays on disk, as Claude Code's rewind leaves it.
   */
  async rewind(params: ChatRewindParams): Promise<void> {
    const chat = this.#chat(params.chatId);
    const entry = this.#options.index.get(params.chatId);
    if (entry === undefined) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    if (chat.busy) throw new BridgeError("busy", "The chat is answering; rewind once it has finished.");
    const sessionId = chat.sdkSessionId ?? entry.sdkSessionId;
    if (sessionId === null) throw new BridgeError("notFound", "The chat has no conversation to rewind yet.");
    const launch = await this.#options.launchEnv(entry.login, entry.cwd);
    const file = await findSessionFile(configDirOf(launch.env), sessionId);
    if (file === undefined) throw new BridgeError("notFound", `The chat's session ${sessionId} wasn't found on disk.`);
    const point = rewindPoint(readFileSync(file, "utf8").split(/\r?\n/), params.userMessageId, params.text ?? null);
    if (point === undefined) throw new BridgeError("notFound", "That prompt isn't in the chat's session.");
    await chat.rewound(params.userMessageId, point.keepThrough);
    this.#options.log.info("Chat rewound", { chatId: params.chatId, session: sessionId, keepThrough: point.keepThrough });
  }

  commands(params: ChatIdParams): Promise<ChatCommand[]> {
    return this.#chat(params.chatId).commands();
  }

  respond(params: ChatPermissionRespondParams): void {
    const { chatId, requestId, decision, message, updatedInput } = params;
    if (!this.#chat(chatId).respond(requestId, { decision, message, updatedInput })) {
      throw new BridgeError("notFound", `No permission request ${requestId} is waiting in chat ${chatId}.`);
    }
  }

  answer(params: ChatQuestionRespondParams): void {
    const { chatId, requestId, answers, other } = params;
    if (!this.#chat(chatId).answer(requestId, { answers, other })) {
      throw new BridgeError("notFound", `No question request ${requestId} is waiting in chat ${chatId}.`);
    }
  }

  /** The files under the chat's cwd that match `query`, best first. */
  searchFiles(params: ChatSearchFilesParams): Promise<FileMatch[]> {
    return this.#files.search(this.#chat(params.chatId).info.cwd, params.query, params.limit ?? defaultSearchLimit);
  }

  /** The counts ChatHost reports to UiHost as its flow. */
  /**
   * Parks every chat idle past `minutes` (M.ORCH-T4871), each time `checkMs` passes: UiHost's ParkIdleCliMinutes, which each
   * `flow.report` answer carries; zero or less stops parking. Parking ends a chat's claude.exe only; its next message resumes it.
   */
  parkIdleAfter(minutes: number, checkMs = 60_000): void {
    if (minutes === this.#parkMinutes) return;
    this.#parkMinutes = minutes;
    clearInterval(this.#parkTimer);
    this.#parkTimer = undefined;
    if (!(minutes > 0)) return;
    this.#parkTimer = setInterval(() => {
      void this.#parkIdle();
    }, checkMs);
    this.#parkTimer.unref();
  }

  async #parkIdle(): Promise<void> {
    const idleMs = this.#parkMinutes * 60_000;
    for (const [chatId, chat] of this.#chats) {
      try {
        if (await chat.park(idleMs)) this.#options.log.info("Parked an idle chat; its next message resumes it", { chatId, minutes: this.#parkMinutes });
      } catch (err) {
        this.#options.log.warn("A chat could not be parked", { chatId, error: err });
      }
    }
  }

  /**
   * Archives every chat idle past `hours` (M.ORCH-T5106), at once and each time `checkMs` passes: UiHost's ArchiveIdleChatHours,
   * which each `flow.report` answer carries; zero or less stops archiving. Archiving closes a chat as `chat.close` does (its
   * transcript kept, `chat.reopen` bringing it back); a chat with a turn running or a message held is left open.
   */
  archiveIdleAfter(hours: number, checkMs = 60_000): void {
    if (hours === this.#archiveHours) return;
    this.#archiveHours = hours;
    clearInterval(this.#archiveTimer);
    this.#archiveTimer = undefined;
    if (!(hours > 0)) return;
    this.#archiveIdle();
    this.#archiveTimer = setInterval(() => {
      this.#archiveIdle();
    }, checkMs);
    this.#archiveTimer.unref();
  }

  #archiveIdle(now = Date.now()): void {
    for (const [chatId, chat] of this.#chats) {
      if (chat.running || chat.heldCount > 0) continue;
      if (!this.#idlePastArchive(this.#activeAt.get(chatId) ?? now, now)) continue;
      try {
        this.close({ chatId });
        this.#options.log.info("Archived an idle chat; chat.reopen brings it back", { chatId, hours: this.#archiveHours });
      } catch (err) {
        this.#options.log.warn("An idle chat could not be archived", { chatId, error: err });
      }
    }
  }

  flow(): ChatFlow {
    let turnsRunning = 0;
    let heldMessages = 0;
    let waitingAsks = 0;
    for (const chat of this.#chats.values()) {
      if (chat.running) turnsRunning++;
      heldMessages += chat.heldCount;
      waitingAsks += chat.permissions.length + chat.questions.length;
    }
    return {
      chatsOpen: this.#chats.size,
      turnsRunning,
      heldMessages,
      waitingAsks,
      eventsTotal: this.#eventsTotal,
      messagesTotal: this.#messagesTotal,
    };
  }

  list(): ChatInfo[] {
    return [...this.#chats.values()].map((chat) => chat.info);
  }

  /**
   * Subscribes the client session `sessionId` to a chat. Answers the events it already has from `fromSeq`: the ones
   * older than those held in memory from its transcript, then the rest from memory, taken in the same tick the
   * subscription starts so live events follow with no gap or duplicate, and the permission and question requests still waiting.
   */
  async subscribe(params: ChatSubscribeParams, sessionId: string): Promise<ChatSubscribed> {
    const { fromSeq } = params;
    const { firstSeq } = this.#chat(params.chatId).events;
    const older =
      fromSeq !== undefined && fromSeq < firstSeq
        ? ((await this.#options.transcripts.read(params.chatId)) ?? []).filter((event) => event.seq >= fromSeq && event.seq < firstSeq)
        : [];
    const chat = this.#chat(params.chatId);
    const { events } = chat;
    const subscribers = this.#subscribers.get(params.chatId) ?? new Set<string>();
    subscribers.add(sessionId);
    this.#subscribers.set(params.chatId, subscribers);
    return {
      events: fromSeq === undefined ? [] : [...older, ...events.from(fromSeq)],
      nextSeq: events.nextSeq,
      permissions: chat.permissions,
      questions: chat.questions,
    };
  }

  /** A page of a chat's transcript, open or closed. A block still being written is not in it until it ends. */
  async history(params: ChatHistoryParams): Promise<ChatHistory> {
    const known = this.#chats.has(params.chatId) || this.#options.index.get(params.chatId) !== undefined;
    if (!known) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    const page = await this.#options.transcripts.history(params.chatId, params.beforeSeq, params.limit);
    return page ?? { events: [], hasMore: false };
  }

  unsubscribe(params: ChatUnsubscribeParams, sessionId: string): void {
    const subscribers = this.#subscribers.get(params.chatId);
    if (subscribers?.delete(sessionId) === true && subscribers.size === 0) this.#subscribers.delete(params.chatId);
  }

  close(params: ChatCloseParams): void {
    this.#chat(params.chatId).close();
    this.#chats.delete(params.chatId);
    this.#subscribers.delete(params.chatId);
    this.#untitled.delete(params.chatId);
    this.#activeAt.delete(params.chatId);
    void this.#options.transcripts.close(params.chatId);
    this.#options.index.update(params.chatId, { closedAt: new Date().toISOString() });
    this.#options.log.info("Chat closed", { chatId: params.chatId });
    this.#publishOpenChats();
  }

  /** Writes the open chats for repo services to read (M.ORCH-T5513): a Hub keeps running while a parked CliLite uses its repo. */
  #publishOpenChats(): void {
    const open = this.#options.index
      .list()
      .filter((entry) => this.#chats.has(entry.chatId))
      .map((entry) => ({ chatId: entry.chatId, cwd: entry.cwd, provider: entry.provider ?? null, login: entry.login }));
    try {
      writeOpenChats(open);
    } catch (error) {
      this.#options.log.warn("Open chats not written", { error: error instanceof Error ? error.message : String(error) });
    }
  }

  /** Runs the repo's project SessionStart hooks for a CliLite that just opened (M.ORCH-T5513), logging what each did. */
  async #runRepoHooks(chatId: string, cwd: string, launchEnv: Readonly<Record<string, string | null>>): Promise<void> {
    const commands = projectSessionStartCommands(cwd);
    if (commands.length === 0) return;
    // The login's launch env over ChatHost's own, a null removing a variable, as the chat's claude.exe gets it.
    const env = envFrom(launchEnv);
    const codes = await runSessionStartHooks(commands, cwd, chatId, env);
    this.#options.log.info("Repo SessionStart hooks ran for a CliLite", { chatId, cwd, hooks: commands.length, exitCodes: codes });
  }

  /** Ends every chat's query, as ChatHost stops, and resolves once their transcripts and the index are written. */
  async closeAll(): Promise<void> {
    const { transcripts, index } = this.#options;
    for (const chat of this.#chats.values()) chat.close();
    const ids = [...this.#chats.keys()];
    this.#chats.clear();
    this.#subscribers.clear();
    await Promise.all(ids.map((chatId) => transcripts.close(chatId)));
    await index.flush();
    this.#publishOpenChats();
  }

  #chat(chatId: string): ChatSession {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) throw new BridgeError("notFound", `No chat ${chatId} is open.`);
    return chat;
  }
}

/** The login's launch env over ChatHost's own, a null removing a variable, as the chat's claude.exe gets it. */
function envFrom(launchEnv: Readonly<Record<string, string | null>>): NodeJS.ProcessEnv {
  const removed = new Set(Object.entries(launchEnv).filter(([, value]) => value === null).map(([key]) => key));
  return Object.fromEntries(
    Object.entries({ ...process.env, ...launchEnv }).filter(
      (pair): pair is [string, string] => !removed.has(pair[0]) && typeof pair[1] === "string",
    ),
  );
}
