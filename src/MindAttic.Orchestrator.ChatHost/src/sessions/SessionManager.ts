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
  ChatPermissionRespondParams,
  ChatSearchFilesParams,
  ChatSendParams,
  ChatSent,
  ChatSetModelParams,
  ChatSetModeParams,
  ChatSubscribeParams,
  ChatUnsubscribeParams,
} from "../protocol/chat-rpc.js";
import type { ChatIndex } from "../store/ChatIndex.js";
import type { TranscriptStore } from "../store/TranscriptStore.js";
import { defaultImageMaxBytes, userContent } from "./Attachments.js";
import { ChatSession, type LaunchEnvFn, type QueryFn } from "./ChatSession.js";
import { FileSearch, type FileMatch } from "./FileSearch.js";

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

/**
 * ChatHost's open chats, by id: `chat.create`, `chat.send`, `chat.dequeue`, `chat.interrupt`, `chat.setMode`,
 * `chat.setModel`, `chat.models`, `chat.commands`, `chat.permission.respond`, `chat.list`, `chat.subscribe`,
 * `chat.unsubscribe`, `chat.history`, `chat.searchFiles` and `chat.close`. A chat's events are written to its transcript and sent while a
 * client session is subscribed to it.
 */
export class SessionManager {
  readonly #options: SessionManagerOptions;
  readonly #chats = new Map<string, ChatSession>();
  readonly #subscribers = new Map<string, Set<string>>();
  readonly #files: FileSearch;

  constructor(options: SessionManagerOptions) {
    this.#options = options;
    this.#files = options.files ?? new FileSearch();
  }

  async create(params: ChatCreateParams): Promise<ChatCreated> {
    const { queryFn, launchEnv, log, emit, transcripts, index } = this.#options;
    const launch = await launchEnv(params.login, params.cwd);
    const chatId = randomUUID();
    const cwd = launch.cwd || params.cwd;
    const title = params.title ?? (path.basename(cwd) || cwd);
    index.add({
      chatId,
      login: params.login,
      cwd,
      title,
      sdkSessionId: null,
      model: params.model ?? null,
      permissionMode: params.permissionMode ?? null,
    });
    this.#chats.set(
      chatId,
      new ChatSession({
        chatId,
        login: params.login,
        cwd,
        title,
        model: params.model,
        permissionMode: params.permissionMode,
        launch,
        queryFn,
        launchEnv,
        onEvent: (event) => {
          transcripts.append(event);
          if (event.kind === "session.init") {
            index.update(chatId, { sdkSessionId: event.sdkSessionId, model: event.model, permissionMode: event.permissionMode });
          } else if (event.kind === "mode.changed") {
            index.update(chatId, { permissionMode: event.permissionMode });
          } else if (event.kind === "model.changed") {
            index.update(chatId, { model: event.model });
          } else if (event.kind === "turn.end") {
            index.update(chatId, {});
          }
          if (this.#subscribers.has(chatId)) emit(event);
        },
        log,
      }),
    );
    log.info("Chat created", { chatId, login: params.login, cwd, billing: launch.billing });
    return { chatId };
  }

  async send(params: ChatSendParams): Promise<ChatSent> {
    const chat = this.#chat(params.chatId);
    const { imagesDir, imageMaxBytes = defaultImageMaxBytes } = this.#options;
    const attachments = params.attachments ?? [];
    const content = await userContent(params.text, attachments, { cwd: chat.info.cwd, imagesDir, imageMaxBytes });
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

  /** The files under the chat's cwd that match `query`, best first. */
  searchFiles(params: ChatSearchFilesParams): Promise<FileMatch[]> {
    return this.#files.search(this.#chat(params.chatId).info.cwd, params.query, params.limit ?? defaultSearchLimit);
  }

  list(): ChatInfo[] {
    return [...this.#chats.values()].map((chat) => chat.info);
  }

  /**
   * Subscribes the client session `sessionId` to a chat. Answers the events it already has from `fromSeq`: the ones
   * older than those held in memory from its transcript, then the rest from memory, taken in the same tick the
   * subscription starts so live events follow with no gap or duplicate, and the permission requests still waiting.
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
