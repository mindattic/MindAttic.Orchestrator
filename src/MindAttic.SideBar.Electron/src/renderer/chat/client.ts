import {
  BridgeClient,
  BridgeConnection,
  BridgeEvents,
  ipcTransport,
  type ConnectionState,
} from "@mindattic/electron-bridge";
import {
  chatEventName,
  chatMethods,
  type ChatCommand,
  type ChatCreated,
  type ChatCreateParams,
  type ChatDequeueParams,
  type ChatEvent,
  type ChatFileMatch,
  type ChatHistory,
  type ChatHistoryParams,
  type ChatIdParams,
  type ChatInfo,
  type ChatModel,
  type ChatShellResult,
  type ChatStatusLine,
  type ChatModeSet,
  type ChatOk,
  type ChatPermissionRespondParams,
  type ChatQuestionRespondParams,
  type ChatRenameParams,
  type ChatSearchFilesParams,
  type ChatSendParams,
  type ChatSent,
  type ChatSetModelParams,
  type ChatSetModeParams,
  type ChatSubscribed,
  type ChatTranscriptEvent,
} from "../../shared/chat-contract";

/** Gets a chat's events in seq order, each once: the subscribe result's replay, then the live stream. */
export type ChatEventListener = (event: ChatTranscriptEvent) => void;

export interface ChatSubscription {
  /** The first `chat.subscribe` result; its events have already gone to the listener. */
  readonly subscribed: ChatSubscribed;
  /** Stops the listener and tells ChatHost. */
  unsubscribe(): Promise<void>;
}

interface Watch {
  readonly listener: ChatEventListener;
  /** The last seq the listener got; 0 before any. */
  lastSeq: number;
  /** Live events held while a subscribe call is out (bughunt M.ORCH-T5465): one delivered before the reply's replay moved
   * lastSeq past the whole replay, which was then dropped. */
  pending?: ChatEvent[] | undefined;
}

/**
 * The renderer's typed client of ChatHost (M.ORCH-T4681), over Main's `chat` backend relay. A subscribed chat keeps its
 * last seq: after a reconnect it is subscribed again from the seq after it, and anything at or below it is dropped.
 */
export class ChatClient {
  readonly connection: BridgeConnection;
  readonly #events: BridgeEvents;
  readonly #watches = new Map<string, Watch>();
  readonly #stops: (() => void)[] = [];
  #wasOpen: boolean;

  constructor(connection: BridgeConnection) {
    this.connection = connection;
    this.#wasOpen = connection.status.current.state === "open";
    this.#events = new BridgeEvents(connection.client);
    this.#stops.push(
      this.#events.on<ChatEvent>(chatEventName, (event) => {
        this.#deliver(event);
      }),
    );
    this.#stops.push(
      connection.status.subscribe((status) => {
        this.#onStatus(status.state);
      }),
    );
  }

  /** Starts the connection; resolves once the first attempt settles. */
  start(): Promise<void> {
    return this.connection.start();
  }

  stop(): void {
    for (const stop of this.#stops.splice(0)) stop();
    this.#events.dispose();
    this.#watches.clear();
    this.connection.stop();
  }

  create(params: ChatCreateParams): Promise<ChatCreated> {
    return this.#call(chatMethods.create, params);
  }

  list(): Promise<ChatInfo[]> {
    return this.#call(chatMethods.list, {});
  }

  send(params: ChatSendParams): Promise<ChatSent> {
    return this.#call(chatMethods.send, params);
  }

  /**
   * Sends `chatId`'s events to `listener`: from `fromSeq` on when given (the subscribe result's replay first), else only
   * what follows. A chat has one listener; subscribing it again replaces the last.
   */
  async subscribe(chatId: string, listener: ChatEventListener, fromSeq?: number): Promise<ChatSubscription> {
    const watch: Watch = { listener, lastSeq: fromSeq === undefined ? 0 : fromSeq - 1 };
    this.#watches.set(chatId, watch);
    let subscribed: ChatSubscribed;
    try {
      subscribed = await this.#subscribeFrom(chatId, watch, fromSeq);
    } catch (error) {
      if (this.#watches.get(chatId) === watch) this.#watches.delete(chatId);
      throw error;
    }
    return { subscribed, unsubscribe: () => this.unsubscribe(chatId) };
  }

  async unsubscribe(chatId: string): Promise<void> {
    if (!this.#watches.delete(chatId)) return;
    const params: ChatIdParams = { chatId };
    await this.#call<ChatOk>(chatMethods.unsubscribe, params);
  }

  history(params: ChatHistoryParams): Promise<ChatHistory> {
    return this.#call(chatMethods.history, params);
  }

  respondPermission(params: ChatPermissionRespondParams): Promise<ChatOk> {
    return this.#call(chatMethods.permissionRespond, params);
  }

  respondQuestion(params: ChatQuestionRespondParams): Promise<ChatOk> {
    return this.#call(chatMethods.questionRespond, params);
  }

  interrupt(chatId: string): Promise<ChatOk> {
    return this.#call(chatMethods.interrupt, { chatId });
  }

  setMode(params: ChatSetModeParams): Promise<ChatModeSet> {
    return this.#call(chatMethods.setMode, params);
  }

  setModel(params: ChatSetModelParams): Promise<ChatOk> {
    return this.#call(chatMethods.setModel, params);
  }

  searchFiles(params: ChatSearchFilesParams): Promise<ChatFileMatch[]> {
    return this.#call(chatMethods.searchFiles, params);
  }

  dequeue(params: ChatDequeueParams): Promise<ChatOk> {
    return this.#call(chatMethods.dequeue, params);
  }

  rename(params: ChatRenameParams): Promise<ChatOk> {
    return this.#call(chatMethods.rename, params);
  }

  reopen(chatId: string): Promise<ChatOk> {
    return this.#call(chatMethods.reopen, { chatId });
  }

  close(chatId: string): Promise<ChatOk> {
    return this.#call(chatMethods.close, { chatId });
  }

  /** The chat's status line: its login's statusLine command's output (M.ORCH-T5514). */
  statusLine(chatId: string): Promise<ChatStatusLine> {
    return this.#call(chatMethods.statusLine, { chatId });
  }

  /** Runs a `!` line's command in the chat's folder, with no model turn (M.ORCH-T5515). */
  shell(chatId: string, command: string): Promise<ChatShellResult> {
    return this.#call(chatMethods.shell, { chatId, command });
  }

  /** Double-Esc's rewind (M.ORCH-T5519): the chat goes back to just before the prompt `userMessageId`, whose text was `text`. */
  rewind(chatId: string, userMessageId: string, text: string | null): Promise<void> {
    return this.#call(chatMethods.rewind, { chatId, userMessageId, text });
  }

  models(chatId: string): Promise<ChatModel[]> {
    return this.#call(chatMethods.models, { chatId });
  }

  commands(chatId: string): Promise<ChatCommand[]> {
    return this.#call(chatMethods.commands, { chatId });
  }

  #call<R>(method: string, params: object): Promise<R> {
    return this.connection.call<R>(method, params, { waitForConnection: true });
  }

  async #subscribeFrom(chatId: string, watch: Watch, fromSeq: number | undefined): Promise<ChatSubscribed> {
    watch.pending ??= [];
    let subscribed: ChatSubscribed | undefined;
    try {
      subscribed = await this.#call<ChatSubscribed>(
        chatMethods.subscribe,
        fromSeq === undefined ? { chatId } : { chatId, fromSeq },
      );
      if (this.#watches.get(chatId) === watch) {
        for (const event of subscribed.events) this.#deliverTo(watch, event);
        watch.lastSeq = Math.max(watch.lastSeq, subscribed.nextSeq - 1);
      }
      return subscribed;
    } finally {
      // The replay first, then what arrived live while it was asked for, the ones it already covered dropped.
      const held = watch.pending;
      watch.pending = undefined;
      if (this.#watches.get(chatId) === watch) for (const event of held.sort((a, b) => a.seq - b.seq)) this.#deliverTo(watch, event);
    }
  }

  #deliver(event: ChatEvent): void {
    const watch = this.#watches.get(event.chatId);
    if (!watch) return;
    if (watch.pending) watch.pending.push(event);
    else this.#deliverTo(watch, event);
  }

  #deliverTo(watch: Watch, event: ChatTranscriptEvent): void {
    if (event.seq <= watch.lastSeq) return;
    watch.lastSeq = event.seq;
    watch.listener(event);
  }

  #onStatus(state: ConnectionState): void {
    if (state !== "open") return;
    if (!this.#wasOpen) {
      this.#wasOpen = true;
      return;
    }
    for (const [chatId, watch] of this.#watches)
      void this.#subscribeFrom(chatId, watch, watch.lastSeq + 1).catch(() => undefined);
  }
}

/** The renderer's ChatClient on Main's `chat` backend (M.ORCH-T4680). */
export function createChatClient(): ChatClient {
  return new ChatClient(new BridgeConnection(new BridgeClient({ transport: ipcTransport("chat"), role: "electron" })));
}
