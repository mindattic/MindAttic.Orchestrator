import type { ChatEvent, ChatEventBody } from "../protocol/chat-events.js";

/**
 * A chat's events in order, each given the next seq as it is appended and handed to `publish`. It holds the events from
 * `firstSeq` on; the ones before are in the chat's transcript.
 */
export class ChatEventLog {
  readonly #chatId: string;
  readonly #publish: (event: ChatEvent) => void;
  readonly #events: ChatEvent[] = [];
  readonly firstSeq: number;

  constructor(chatId: string, publish: (event: ChatEvent) => void, firstSeq = 1) {
    this.#chatId = chatId;
    this.#publish = publish;
    this.firstSeq = firstSeq;
  }

  /** The seq the next event gets. */
  get nextSeq(): number {
    return this.firstSeq + this.#events.length;
  }

  append(body: ChatEventBody): ChatEvent {
    const event: ChatEvent = { chatId: this.#chatId, seq: this.nextSeq, at: new Date().toISOString(), ...body };
    this.#events.push(event);
    this.#publish(event);
    return event;
  }

  /** The events whose seq is `fromSeq` or later. */
  from(fromSeq: number): ChatEvent[] {
    return this.#events.slice(Math.max(0, fromSeq - this.firstSeq));
  }
}
