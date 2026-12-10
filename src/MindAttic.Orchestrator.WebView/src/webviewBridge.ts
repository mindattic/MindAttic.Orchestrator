import type { MindatticBridgeApi } from "@mindattic/electron-bridge";
import { invokeApp, openStream } from "@mindattic/webview2-shell";

type RelayFrame =
  | { readonly opened: number }
  | { readonly text: string }
  | { readonly closed: readonly [number, string] };

const bridges = new Map<string, MindatticBridgeApi>();

/**
 * The WebView2 page's `window.mindattic.bridgeFor` (M.ORCH-T4719): the relay API ipcTransport expects, over the host's
 * stream of that name and its `<name>_send` and `<name>_close` verbs (MindAttic.Orchestrator.WebShell's `chat` stream
 * reaches ChatHost, whose token stays with the host). A stream that ends without its closed frame closes with 1006.
 */
export function webviewBridgeFor(name: string): MindatticBridgeApi {
  const known = bridges.get(name);
  if (known) return known;
  const messageListeners = new Set<(id: number, text: string) => void>();
  const closeListeners = new Set<(id: number, code: number, reason: string) => void>();

  async function open(): Promise<number> {
    let id: number | undefined;
    let closed = false;
    function end(code: number, reason: string): void {
      if (closed || id === undefined) return;
      closed = true;
      for (const listener of [...closeListeners]) listener(id, code, reason);
    }
    let opened: ((id: number) => void) | undefined;
    const ready = new Promise<number>((resolve) => (opened = resolve));
    const stream = openStream<RelayFrame>(name, undefined, (frame) => {
      if ("opened" in frame) opened?.((id = frame.opened));
      else if ("closed" in frame) end(frame.closed[0], frame.closed[1]);
      else if (!closed && id !== undefined) for (const listener of [...messageListeners]) listener(id, frame.text);
    });
    const over = stream.closed.then(
      () => end(1006, ""),
      (error: unknown) => end(1006, error instanceof Error ? error.message : ""),
    );
    try {
      return await Promise.race([
        ready,
        over.then(() => {
          throw new Error(`The ${name} relay ended before it opened.`);
        }),
      ]);
    } catch (error) {
      stream.cancel();
      throw error;
    }
  }

  const bridge: MindatticBridgeApi = {
    backend: name,
    open,
    send: (id, text) => void invokeApp(`${name}_send`, { id, text }).catch(() => undefined),
    close: (id, code, reason) => void invokeApp(`${name}_close`, { id, code, reason }).catch(() => undefined),
    onMessage: (listener) => {
      messageListeners.add(listener);
      return () => messageListeners.delete(listener);
    },
    onClose: (listener) => {
      closeListeners.add(listener);
      return () => closeListeners.delete(listener);
    },
  };
  bridges.set(name, bridge);
  return bridge;
}
