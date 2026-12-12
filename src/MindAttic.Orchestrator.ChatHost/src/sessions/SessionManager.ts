import { randomUUID } from "node:crypto";
import path from "node:path";
import { BridgeError } from "@mindattic/electron-bridge";
import type { Logger } from "../log.js";
import type { ChatCommand, ChatEvent, ChatHistory, ChatModel, ChatSubscribed } from "../protocol/chat-events.js";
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
} from "../protocol/chat-rpc.js";
import type { ChatIndex, ChatIndexEntry } from "../store/ChatIndex.js";
import type { TranscriptStore } from "../store/TranscriptStore.js";
import { defaultImageMaxBytes, userContent } from "./Attachments.js";
import { ChatSession, type LaunchEnvFn, type QueryFn } from "./ChatSession.js";
import { FileSearch, type FileMatch } from "./FileSearch.js";
import { importHistory } from "./ImportHistory.js";
import { keptPermissionMode, nextSeqAfter, titleFromMessage } from "./Resume.js";

export interface SessionManagerOptions {
  readonly queryFn: QueryFn;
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
  readonly #subscribers = new Map<string, Set<string>>();
  /** The chats made without a title, which take one from their first message. */
  readonly #untitled = new Set<string>();
  readonly #files: FileSearch;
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
    };
    index.add(entry);
    if (params.title === undefined) this.#untitled.add(chatId);
    // A resumed session's earlier turns go first, so the page shows the conversation it continues (M.ORCH-T4856).
    const history = params.resume === undefined ? [] : await importHistory(launch.env, params.resume);
    history.forEach((event, index) => {
      this.#options.transcripts.append({ chatId, seq: index + 1, at: event.at, ...event.body });
    });
    this.#open(entry, launch, history.length + 1);
    log.info("Chat created", { chatId, login: params.login, cwd, billing: launch.billing, resumes: params.resume !== undefined, history: history.length });
    return { chatId };
  }

  /** Brings back every chat left open when ChatHost last stopped, each continuing its transcript's seqs. */
  async restore(): Promise<void> {
    const open = this.#options.index.list().filter((entry) => entry.closedAt === null && !this.#chats.has(entry.chatId));
    await Promise.all(open.map((entry) => this.#restore(entry)));
    if (open.length > 0) this.#options.log.info("Chats restored", { count: open.length });
  }

  /** Brings a closed chat back; its next message resumes its Claude session. A chat already open is left as it is. */
  async reopen(params: ChatReopenParams): Promise<void> {
    if (this.#chats.has(params.chatId)) return;
    const entry = this.#options.index.get(params.chatId);
    if (entry === undefined) throw new BridgeError("notFound", `No chat ${params.chatId} is known.`);
    await this.#restore(entry);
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

  async #restore(entry: ChatIndexEntry): Promise<void> {
    const firstSeq = nextSeqAfter(await this.#options.transcripts.read(entry.chatId));
    if (!this.#chats.has(entry.chatId)) this.#open(entry, undefined, firstSeq);
  }

  #open(entry: Omit<ChatIndexEntry, "createdAt" | "updatedAt" | "closedAt">, launch: ChatLaunch | undefined, firstSeq: number): void {
    const { queryFn, launchEnv, log, emit, transcripts, index } = this.#options;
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
        sdkSessionId: entry.sdkSessionId,
        agentId: entry.agentId,
        firstSeq,
        launch,
        queryFn,
        launchEnv,
        onEvent: (event) => {
          this.#eventsTotal++;
          transcripts.append(event);
          if (event.kind === "session.init") {
            index.update(chatId, { sdkSessionId: event.sdkSessionId, model: event.model, permissionMode: event.permissionMode });
          } else if (event.kind === "mode.changed") {
            index.update(chatId, { permissionMode: event.permissionMode });
          } else if (event.kind === "model.changed") {
            index.update(chatId, { model: event.model });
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
    return { messageId: await chat.send({ content, text: params.text, attachmentCount: attachments.length }) };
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
    void this.#options.transcripts.close(params.chatId);
    this.#options.index.update(params.chatId, { closedAt: new Date().toISOString() });
    this.#options.log.info("Chat closed", { chatId: params.chatId });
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
  }

  #chat(chatId: string): ChatSession {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) throw new BridgeError("notFound", `No chat ${chatId} is open.`);
    return chat;
  }
}
