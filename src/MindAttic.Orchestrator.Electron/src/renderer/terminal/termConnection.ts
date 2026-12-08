import {
  chunkBytes,
  isTermClosed,
  parseHostText,
  TERM_PORT_CHANNEL,
  TermCloseCode,
  type TermClosed,
  type TermHostText,
  type TermOpenRequest,
} from "../../shared/termWire";

interface OrchestratorTermApi {
  open(request: TermOpenRequest): Promise<boolean>;
}

declare global {
  interface Window {
    /** The preload's terminal opener (M.ORCH-T3729); absent outside Electron. */
    readonly orchestratorTerm?: OrchestratorTermApi;
  }
}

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
  #port: MessagePort | undefined;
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
    return this.#port !== undefined;
  }

  /** Sends input; false when there's no session to take it right now. */
  sendInput(data: string): boolean {
    const port = this.#port;
    if (!port) return false;
    for (const chunk of chunkBytes(this.#encoder.encode(data))) port.postMessage(chunk);
    return true;
  }

  /** Sends the terminal's size; kept for the next attach either way. */
  sendResize(cols: number, rows: number): void {
    this.#size = { cols, rows };
    this.#port?.postMessage(JSON.stringify({ type: "resize", cols, rows }));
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
    const port = this.#port;
    this.#port = undefined;
    if (port) {
      port.onmessage = null;
      port.close();
    }
  }

  async #open(): Promise<void> {
    const api = window.orchestratorTerm;
    if (!api) {
      this.#events.state({ kind: "unavailable" });
      return;
    }
    this.#events.state({ kind: "connecting", attempt: this.#attempt });
    const requestId = crypto.randomUUID();
    const port = await new Promise<MessagePort | undefined>((resolve) => {
      const onMessage = (event: MessageEvent) => {
        const data = event.data as { channel?: unknown; requestId?: unknown } | null;
        if (data?.channel !== TERM_PORT_CHANNEL || data.requestId !== requestId) return;
        window.removeEventListener("message", onMessage);
        resolve(event.ports[0]);
      };
      window.addEventListener("message", onMessage);
      api.open({ requestId, sessionId: this.#sessionId, ...this.#size }).catch(() => {
        window.removeEventListener("message", onMessage);
        resolve(undefined);
      });
    });
    if (this.#closed) {
      port?.close();
      return;
    }
    if (!port) {
      this.#retry({ type: "closed", code: TermCloseCode.backendDown, reason: "The terminal couldn't be opened." });
      return;
    }
    this.#decoder = new TextDecoder();
    this.#port = port;
    port.onmessage = (event: MessageEvent<unknown>) => {
      this.#receive(port, event.data);
    };
    port.start();
  }

  #receive(port: MessagePort, data: unknown): void {
    if (port !== this.#port) return;
    if (data instanceof Uint8Array) {
      if (!this.#opened) this.#markOpen();
      const text = this.#decoder.decode(data, { stream: true });
      if (text) this.#events.output(text);
    } else if (typeof data === "string") {
      if (!this.#opened) this.#markOpen();
      const message = parseHostText(data);
      if (!message) return;
      if (message.type === "exit") this.#exitCode = message.code;
      this.#events.hostText(message);
    } else if (isTermClosed(data)) {
      this.#port = undefined;
      port.onmessage = null;
      port.close();
      if (this.#exitCode !== undefined) {
        this.#opened = false;
        this.#events.state({ kind: "exited", code: this.#exitCode });
      } else this.#retry(data);
    }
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
