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
  ChatSendParams,
  ChatSent,
  ChatSubscribeParams,
  ChatUnsubscribeParams,
} from "../protocol/chat-rpc.js";
import { ChatSession, type LaunchEnvFn, type QueryFn } from "./ChatSession.js";

export interface SessionManagerOptions {
  readonly queryFn: QueryFn;
  readonly launchEnv: LaunchEnvFn;
  readonly log: Logger;
  /** Sends a `chat.event` notification to the connected clients. */
  readonly emit: (event: ChatEvent) => void;
  /** Answers a tool's permission request; without one every request is denied. */
  readonly canUseTool?: CanUseTool;
}

const denyAll: CanUseTool = () =>
  Promise.resolve({ behavior: "deny", message: "This chat cannot ask for permission yet, so the tool was not run." });

/**
 * ChatHost's open chats, by id: `chat.create`, `chat.send`, `chat.list`, `chat.subscribe`, `chat.unsubscribe` and
 * `chat.close`. A chat's events are sent while a client session is subscribed to it.
 */
export class SessionManager {
  readonly #options: SessionManagerOptions;
  readonly #chats = new Map<string, ChatSession>();
  readonly #subscribers = new Map<string, Set<string>>();

  constructor(options: SessionManagerOptions) {
    this.#options = options;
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
    if (params.attachments !== undefined && params.attachments.length > 0) {
      throw new BridgeError("refused", "A chat doesn't take attachments yet (M.ORCH-T3658).");
    }
    return { messageId: await this.#chat(params.chatId).send(params.text) };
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
