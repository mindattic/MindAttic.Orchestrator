import type { MindatticStream } from "@mindattic/electron-bridge";
import { invokeApp, openStream } from "@mindattic/webview2-shell";

type TermFrame =
  | { readonly opened: number }
  | { readonly bytes: string }
  | { readonly text: string }
  | { readonly closed: readonly [number, string] };

function bytesOf(base64: string): Uint8Array {
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let at = 0; at < binary.length; at++) bytes[at] = binary.charCodeAt(at);
  return bytes;
}

function base64Of(bytes: Uint8Array): string {
  let binary = "";
  for (let at = 0; at < bytes.length; at += 0x8000) binary += String.fromCharCode(...bytes.subarray(at, at + 0x8000));
  return btoa(binary);
}

/**
 * The WebView2 page's `window.mindattic.openStream` (M.ORCH-T4585): the host's `term` stream opens UiHost's socket and
 * sends its first frame with the token (MindAttic.Orchestrator.WebShell's TermRelay); output arrives as base64 bytes or
 * text, and input leaves through term_input, term_send and term_close. The stream's acknowledgements are the relay's.
 */
export async function webviewOpenStream(name: string, params?: unknown): Promise<MindatticStream> {
  const messageListeners = new Set<(data: string | Uint8Array) => void>();
  const closeListeners = new Set<(code: number, reason: string) => void>();
  const early: TermFrame[] = [];
  let ended: readonly [number, string] | undefined;
  let ready = false;

  function handle(frame: TermFrame): void {
    if (ended) return;
    if ("closed" in frame) {
      ended = frame.closed;
      for (const listener of [...closeListeners]) listener(ended[0], ended[1]);
      closeListeners.clear();
      messageListeners.clear();
      return;
    }
    if (!("bytes" in frame) && !("text" in frame)) return;
    const data = "bytes" in frame ? bytesOf(frame.bytes) : frame.text;
    for (const listener of [...messageListeners]) listener(data);
  }

  function receive(frame: TermFrame): void {
    if (ready) handle(frame);
    else early.push(frame);
  }

  let opened: ((id: number) => void) | undefined;
  const open = new Promise<number>((resolve) => (opened = resolve));
  const peerChat = name === "peer-chat";
  const stream = openStream<TermFrame>(peerChat ? "peer-chat" : "term", peerChat ? (params as Record<string, unknown> | undefined) : { name, params: params ?? null }, (frame) => {
    if ("opened" in frame) opened?.(frame.opened);
    else receive(frame);
  });
  // A stream that ends without its closed frame (refused, or the host went away) closes it too.
  const over = stream.closed.then(
    () => receive({ closed: [1006, ""] }),
    (error: unknown) => receive({ closed: [1006, error instanceof Error ? error.message : ""] }),
  );
  let id: number;
  try {
    id = await Promise.race([
      open,
      over.then(() => {
        throw new Error("The terminal stream ended before it opened.");
      }),
    ]);
  } catch (error) {
    stream.cancel();
    throw error;
  }
  // The caller adds its listeners once this resolves; what arrived before then follows them.
  setTimeout(() => {
    ready = true;
    for (const frame of early.splice(0)) handle(frame);
  }, 0);
  return {
    name,
    send: (data) => {
      if (ended) return;
      if (typeof data === "string") void invokeApp(peerChat ? "peer_chat_send" : "term_send", { id, text: data }).catch(() => undefined);
      else {
        const bytes = data instanceof Uint8Array ? data : new Uint8Array(data);
        void invokeApp("term_input", { id, bytes: base64Of(bytes) }).catch(() => undefined);
      }
    },
    close: () => {
      if (!ended) void invokeApp(peerChat ? "peer_chat_close" : "term_close", { id }).catch(() => undefined);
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
