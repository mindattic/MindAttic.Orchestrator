import type { MindatticApi, MindatticStream } from "@mindattic/electron-bridge";
import {
  chunkBytes,
  parseHostText,
  TERM_STREAM,
  TermCloseCode,
  type TermClosed,
  type TermHostText,
  type TermParams,
} from "../../shared/termWire";

export type TermState =
  | { readonly kind: "connecting"; readonly attempt: number }
  | { readonly kind: "open" }
  | { readonly kind: "waiting"; readonly code: number; readonly reason: string; readonly retryMs: number }
  | { readonly kind: "exited"; readonly code: number }
  | { readonly kind: "unavailable" };

export interface TermConnectionEvents {
  /** Output bytes, decoded. */
  readonly output: (text: string) => void;
  /** An attach's first message arrived and its replay follows: clear what an earlier attach drew. */
  readonly attached: () => void;
  readonly hostText: (message: TermHostText) => void;
  readonly state: (state: TermState) => void;
}

const RETRY_MS = [500, 1000, 2000, 5000, 10_000];

/** How long to wait before attaching again after the socket closed with `code`, by attempt. */
export function retryDelay(attempt: number): number {
  return RETRY_MS[Math.min(attempt, RETRY_MS.length - 1)] ?? 10_000;
}

/** Whether a socket closed with `code` is worth attaching again: anything but the page's own oversized message. */
export function shouldRetry(closed: TermClosed): boolean {
  return closed.code !== TermCloseCode.tooBig;
}

/**
 * One terminal page's link to its TermHost session through Main: attaches, decodes output, sends input and sizes, and
 * attaches again with backoff whenever the socket drops (UiHost restarting, the session's host coming back), until
 * the CLI exits or the page closes it.
 */
export class TermConnection {
  #sessionId: string;
  #events: TermConnectionEvents;
  #size: { cols: number; rows: number };
  #stream: MindatticStream | undefined;
  #attempt = 0;
  #timer: ReturnType<typeof setTimeout> | undefined;
  #closed = false;
  #opened = false;
  #exitCode: number | undefined;
  #decoder = new TextDecoder();
  #encoder = new TextEncoder();

  constructor(sessionId: string, size: { cols: number; rows: number }, events: TermConnectionEvents) {
    this.#sessionId = sessionId;
    this.#size = size;
    this.#events = events;
    void this.#open();
  }

  get online(): boolean {
    return this.#stream !== undefined;
  }

  /** The size the next attach asks for, and the last one asked. */
  get size(): { readonly cols: number; readonly rows: number } {
    return this.#size;
  }

  /** Sends input; false when there's no session to take it right now. */
  sendInput(data: string): boolean {
    const stream = this.#stream;
    if (!stream) return false;
    for (const chunk of chunkBytes(this.#encoder.encode(data))) stream.send(chunk);
    return true;
  }

  /** Sends the terminal's size; kept for the next attach either way. */
  sendResize(cols: number, rows: number): void {
    this.#size = { cols, rows };
    this.#stream?.send(JSON.stringify({ type: "resize", cols, rows }));
  }

  /** Attaches again now (after an exit too). */
  reconnect(): void {
    if (this.#closed) return;
    this.#exitCode = undefined;
    this.#attempt = 0;
    this.#drop();
    void this.#open();
  }

  close(): void {
    this.#closed = true;
    this.#drop();
  }

  #drop(): void {
    clearTimeout(this.#timer);
    this.#timer = undefined;
    const stream = this.#stream;
    this.#stream = undefined;
    stream?.close();
  }

  async #open(): Promise<void> {
    const api = (globalThis as { readonly mindattic?: MindatticApi }).mindattic;
    if (!api) {
      this.#events.state({ kind: "unavailable" });
      return;
    }
    this.#events.state({ kind: "connecting", attempt: this.#attempt });
    const params: TermParams = { sessionId: this.#sessionId, ...this.#size };
    const stream = await api.openStream(TERM_STREAM, params).catch(() => undefined);
    if (this.#closed) {
      stream?.close();
      return;
    }
    if (!stream) {
      this.#retry({ code: TermCloseCode.backendDown, reason: "The terminal couldn't be opened." });
      return;
    }
    this.#decoder = new TextDecoder();
    this.#stream = stream;
    stream.onMessage((data) => {
      this.#receive(stream, data);
    });
    stream.onClose((code, reason) => {
      this.#closedBy(stream, { code, reason });
    });
  }

  #receive(stream: MindatticStream, data: string | Uint8Array): void {
    if (stream !== this.#stream) return;
    if (!this.#opened) this.#markOpen();
    if (typeof data !== "string") {
      const text = this.#decoder.decode(data, { stream: true });
      if (text) this.#events.output(text);
      return;
    }
    const message = parseHostText(data);
    if (!message) return;
    if (message.type === "exit") this.#exitCode = message.code;
    this.#events.hostText(message);
  }

  #closedBy(stream: MindatticStream, closed: TermClosed): void {
    if (stream !== this.#stream) return;
    this.#stream = undefined;
    if (this.#exitCode !== undefined) {
      this.#opened = false;
      this.#events.state({ kind: "exited", code: this.#exitCode });
    } else this.#retry(closed);
  }

  #markOpen(): void {
    this.#opened = true;
    this.#attempt = 0;
    this.#events.attached();
    this.#events.state({ kind: "open" });
  }

  #retry(closed: TermClosed): void {
    this.#opened = false;
    if (this.#closed) return;
    if (!shouldRetry(closed)) {
      this.#events.state({ kind: "waiting", code: closed.code, reason: closed.reason, retryMs: -1 });
      return;
    }
    const retryMs = retryDelay(this.#attempt++);
    this.#events.state({ kind: "waiting", code: closed.code, reason: closed.reason, retryMs });
    this.#timer = setTimeout(() => {
      this.#timer = undefined;
      void this.#open();
    }, retryMs);
  }
}
