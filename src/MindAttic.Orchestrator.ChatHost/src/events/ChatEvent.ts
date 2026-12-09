import type { ChatEvent, ChatEventBody } from "../protocol/chat-events.js";

/** A chat's events in order, each given the next seq as it is appended and handed to `publish`. */
export class ChatEventLog {
  readonly #chatId: string;
  readonly #publish: (event: ChatEvent) => void;
  readonly #events: ChatEvent[] = [];

  constructor(chatId: string, publish: (event: ChatEvent) => void) {
    this.#chatId = chatId;
    this.#publish = publish;
  }

  /** The seq the next event gets. */
  get nextSeq(): number {
    return this.#events.length + 1;
  }

  append(body: ChatEventBody): ChatEvent {
    const event: ChatEvent = { chatId: this.#chatId, seq: this.nextSeq, at: new Date().toISOString(), ...body };
    this.#events.push(event);
    this.#publish(event);
    return event;
  }

  /** The events whose seq is `fromSeq` or later. */
  from(fromSeq: number): ChatEvent[] {
    return this.#events.slice(Math.max(0, fromSeq - 1));
  }
}
