import { randomUUID } from "node:crypto";
import path from "node:path";
import type { CanUseTool } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import type { Logger } from "../log.js";
import type { ChatCloseParams, ChatCreated, ChatCreateParams, ChatInfo, ChatSendParams, ChatSent } from "../protocol/chat-rpc.js";
import { ChatSession, type LaunchEnvFn, type QueryFn } from "./ChatSession.js";

export interface SessionManagerOptions {
  readonly queryFn: QueryFn;
  readonly launchEnv: LaunchEnvFn;
  readonly log: Logger;
  /** Answers a tool's permission request; without one every request is denied. */
  readonly canUseTool?: CanUseTool;
}

const denyAll: CanUseTool = () =>
  Promise.resolve({ behavior: "deny", message: "This chat cannot ask for permission yet, so the tool was not run." });

/** ChatHost's open chats, by id: `chat.create`, `chat.send`, `chat.list` and `chat.close`. */
export class SessionManager {
  readonly #options: SessionManagerOptions;
  readonly #chats = new Map<string, ChatSession>();

  constructor(options: SessionManagerOptions) {
    this.#options = options;
  }

  async create(params: ChatCreateParams): Promise<ChatCreated> {
    const { queryFn, launchEnv, log, canUseTool } = this.#options;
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

  close(params: ChatCloseParams): void {
    this.#chat(params.chatId).close();
    this.#chats.delete(params.chatId);
    this.#options.log.info("Chat closed", { chatId: params.chatId });
  }

  /** Ends every chat's query, as ChatHost stops. */
  closeAll(): void {
    for (const chat of this.#chats.values()) chat.close();
    this.#chats.clear();
  }

  #chat(chatId: string): ChatSession {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) throw new BridgeError("notFound", `No chat ${chatId} is open.`);
    return chat;
  }
}
