import type { MindatticStream } from "@mindattic/electron-bridge";
import { Channel, invoke } from "@tauri-apps/api/core";

type StreamEvent = ArrayBuffer | { readonly text: string } | { readonly closed: readonly [number, string] };

/** The page tells the shell how far it has read after this many bytes (src-tauri/src/term.rs stops reading UiHost past its limit). */
const ACK_BYTES = 256 * 1024;

/**
 * The Tauri page's `window.mindattic.openStream` (M.ORCH-T4170), a stand-in for the Tauri kit's (M.COMP-T502): the
 * shell's term_* commands open UiHost's socket and send its first frame with the token, output arrives as raw bytes
 * on a channel and input leaves as a raw request body.
 */
export async function tauriOpenStream(name: string, params?: unknown): Promise<MindatticStream> {
  const messageListeners = new Set<(data: string | Uint8Array) => void>();
  const closeListeners = new Set<(code: number, reason: string) => void>();
  const early: StreamEvent[] = [];
  let ended: readonly [number, string] | undefined;
  let received = 0;
  let acked = 0;
  let ready = false;

  function handle(event: StreamEvent): void {
    if (ended) return;
    if ("closed" in event) {
      ended = event.closed;
      for (const listener of [...closeListeners]) listener(ended[0], ended[1]);
      closeListeners.clear();
      messageListeners.clear();
      return;
    }
    const data = event instanceof ArrayBuffer ? new Uint8Array(event) : event.text;
    received += data.length;
    if (received - acked >= ACK_BYTES) {
      acked = received;
      void invoke("term_ack", { id, count: received });
    }
    for (const listener of [...messageListeners]) listener(data);
  }

  const channel = new Channel<StreamEvent>();
  channel.onmessage = (event) => {
    if (ready) handle(event);
    else early.push(event);
  };
  const id = await invoke<number>("term_open", { name, params: params ?? null, onEvent: channel });
  // The caller adds its listeners once this resolves; what arrived before then follows them.
  setTimeout(() => {
    ready = true;
    for (const event of early.splice(0)) handle(event);
  }, 0);
  return {
    name,
    send: (data) => {
      if (ended) return;
      if (typeof data === "string") void invoke("term_send", { id, text: data });
      else void invoke("term_input", data, { headers: { "term-id": String(id) } }).catch(() => undefined);
    },
    close: () => {
      if (!ended) void invoke("term_close", { id });
    },
    onMessage: (listener) => {
      messageListeners.add(listener);
      return () => messageListeners.delete(listener);
    },
    onClose: (listener) => {
      if (ended) {
        listener(ended[0], ended[1]);
        return () => false;
      }
      closeListeners.add(listener);
      return () => closeListeners.delete(listener);
    },
  };
}
