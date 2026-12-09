/**
 * A query's streaming input: what is pushed is handed to the one consumer in order, which waits while it is empty.
 * Closing ends the iteration once what was pushed before has been read.
 */
export class InputQueue<T> implements AsyncIterable<T> {
  readonly #items: T[] = [];
  #wake: (() => void) | undefined;
  #closed = false;

  get closed(): boolean {
    return this.#closed;
  }

  push(item: T): void {
    if (this.#closed) throw new Error("The input queue is closed.");
    this.#items.push(item);
    this.#wake?.();
  }

  close(): void {
    this.#closed = true;
    this.#wake?.();
  }

  async *[Symbol.asyncIterator](): AsyncGenerator<T, void> {
    for (;;) {
      const item = this.#items.shift();
      if (item !== undefined) {
        yield item;
        continue;
      }
      if (this.#closed) return;
      await new Promise<void>((resolve) => {
        this.#wake = resolve;
      });
      this.#wake = undefined;
    }
  }
}

/** A message `chat.send` holds while a turn runs, with what the person sees of it and what goes to Claude. */
export interface HeldMessage<T> {
  readonly messageId: string;
  readonly text: string;
  readonly attachmentCount: number;
  readonly content: T;
}

/** A chat's held messages, oldest first: taken one at a time as turns end, or dropped by id before then. */
export class HeldMessages<T> {
  readonly #items: HeldMessage<T>[] = [];

  get size(): number {
    return this.#items.length;
  }

  /** What the person sees of each, oldest first. */
  get pending(): { messageId: string; text: string; attachmentCount: number }[] {
    return this.#items.map(({ messageId, text, attachmentCount }) => ({ messageId, text, attachmentCount }));
  }

  add(message: HeldMessage<T>): void {
    this.#items.push(message);
  }

  /** Takes the oldest out, or undefined when none is held. */
  take(): HeldMessage<T> | undefined {
    return this.#items.shift();
  }

  /** Drops the message; false when it is not held (never was, or already went to Claude). */
  remove(messageId: string): boolean {
    const index = this.#items.findIndex((item) => item.messageId === messageId);
    if (index < 0) return false;
    this.#items.splice(index, 1);
    return true;
  }
}
