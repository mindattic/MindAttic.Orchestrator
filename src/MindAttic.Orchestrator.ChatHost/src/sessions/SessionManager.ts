import { randomUUID } from "node:crypto";
import path from "node:path";
import type { CanUseTool } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import type { Logger } from "../log.js";
import type { ChatEvent, ChatSubscribed } from "../protocol/chat-events.js";
import type {
  ChatCloseParams,
  ChatCreated,
  ChatCreateParams,
  ChatInfo,
  ChatSearchFilesParams,
  ChatSendParams,
  ChatSent,
  ChatSubscribeParams,
  ChatUnsubscribeParams,
} from "../protocol/chat-rpc.js";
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
  /** Sends a `chat.event` notification to the connected clients. */
  readonly emit: (event: ChatEvent) => void;
  /** Answers a tool's permission request; without one every request is denied. */
  readonly canUseTool?: CanUseTool;
}

const defaultSearchLimit = 20;

const denyAll: CanUseTool = () =>
  Promise.resolve({ behavior: "deny", message: "This chat cannot ask for permission yet, so the tool was not run." });

/**
 * ChatHost's open chats, by id: `chat.create`, `chat.send`, `chat.list`, `chat.subscribe`, `chat.unsubscribe`,
 * `chat.searchFiles` and `chat.close`. A chat's events are sent while a client session is subscribed to it.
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
    const { queryFn, launchEnv, log, emit, canUseTool } = this.#options;
    const launch = await launchEnv(params.login, params.cwd);
    const chatId = randomUUID();
    const cwd = launch.cwd || params.cwd;
    this.#chats.set(
      chatId,
      new ChatSession({
        chatId,
        login: params.login,
        cwd,
        title: params.title ?? (path.basename(cwd) || cwd),
        model: params.model,
        permissionMode: params.permissionMode,
        launch,
        queryFn,
        launchEnv,
        canUseTool: canUseTool ?? denyAll,
        onEvent: (event) => {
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
    const content = await userContent(params.text, params.attachments ?? [], { cwd: chat.info.cwd, imagesDir, imageMaxBytes });
    return { messageId: await chat.send(content) };
  }

  /** The files under the chat's cwd that match `query`, best first. */
  searchFiles(params: ChatSearchFilesParams): Promise<FileMatch[]> {
    return this.#files.search(this.#chat(params.chatId).info.cwd, params.query, params.limit ?? defaultSearchLimit);
  }

  list(): ChatInfo[] {
    return [...this.#chats.values()].map((chat) => chat.info);
  }

  /** Subscribes the client session `sessionId` to a chat. Answers the events it already has from `fromSeq`. */
  subscribe(params: ChatSubscribeParams, sessionId: string): ChatSubscribed {
    const { events } = this.#chat(params.chatId);
    const subscribers = this.#subscribers.get(params.chatId) ?? new Set<string>();
    subscribers.add(sessionId);
    this.#subscribers.set(params.chatId, subscribers);
    return { events: params.fromSeq === undefined ? [] : events.from(params.fromSeq), nextSeq: events.nextSeq };
  }

  unsubscribe(params: ChatUnsubscribeParams, sessionId: string): void {
    const subscribers = this.#subscribers.get(params.chatId);
    if (subscribers?.delete(sessionId) === true && subscribers.size === 0) this.#subscribers.delete(params.chatId);
  }

  close(params: ChatCloseParams): void {
    this.#chat(params.chatId).close();
    this.#chats.delete(params.chatId);
    this.#subscribers.delete(params.chatId);
    this.#options.log.info("Chat closed", { chatId: params.chatId });
  }

  /** Ends every chat's query, as ChatHost stops. */
  closeAll(): void {
    for (const chat of this.#chats.values()) chat.close();
    this.#chats.clear();
    this.#subscribers.clear();
  }

  #chat(chatId: string): ChatSession {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) throw new BridgeError("notFound", `No chat ${chatId} is open.`);
    return chat;
  }
}
