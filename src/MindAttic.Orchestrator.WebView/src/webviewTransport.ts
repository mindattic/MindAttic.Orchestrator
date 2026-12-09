import { BridgeError, type Transport, type TransportFactory } from "@mindattic/electron-bridge";
import { invokeApp, openStream } from "@mindattic/webview2-shell";

type RelayFrame =
  | { readonly opened: number }
  | { readonly text: string }
  | { readonly closed: readonly [number, string] };

/**
 * The WebView2 page's transport (M.ORCH-T4585): frames come on the host's `bridge` stream and go out through its
 * bridge_send and bridge_close verbs (MindAttic.Orchestrator.WebShell), whose relay holds UiHost's socket and adds the
 * token to hello. The stream's acknowledgements are the relay's. Pass it to createBridge with no token.
 */
export function webviewTransport(): TransportFactory {
  return async () => {
    const messageListeners = new Set<(text: string) => void>();
    const closeListeners = new Set<(code: number, reason: string) => void>();
    const early: RelayFrame[] = [];
    let id: number | undefined;
    let ready = false;
    let closed = false;

    function end(code: number, reason: string): void {
      if (closed) return;
      closed = true;
      for (const listener of [...closeListeners]) listener(code, reason);
      closeListeners.clear();
      messageListeners.clear();
    }

    function handle(frame: RelayFrame): void {
      if (closed) return;
      if ("text" in frame) {
        for (const listener of [...messageListeners]) listener(frame.text);
        return;
      }
      if ("closed" in frame) end(frame.closed[0], frame.closed[1]);
    }

    function receive(frame: RelayFrame): void {
      if (ready) handle(frame);
      else early.push(frame);
    }

    let opened: ((id: number) => void) | undefined;
    const open = new Promise<number>((resolve) => (opened = resolve));
    const stream = openStream<RelayFrame>("bridge", undefined, (frame) => {
      if ("opened" in frame) opened?.(frame.opened);
      else receive(frame);
    });
    // A stream that ends without its closed frame (refused, or the host went away) closes the connection too.
    const ended = stream.closed.then(
      () => receive({ closed: [1006, ""] }),
      (error: unknown) => receive({ closed: [1006, error instanceof Error ? error.message : ""] }),
    );
    try {
      id = await Promise.race([
        open,
        ended.then(() => {
          throw new Error("The relay ended before it opened.");
        }),
      ]);
    } catch (error) {
      stream.cancel();
      throw new BridgeError("connectionClosed", "The connection could not be opened.", { cause: error });
    }
    const transport: Transport = {
      send: (text) => {
        if (!closed) void invokeApp("bridge_send", { id, text }).catch(() => undefined);
      },
      onMessage: (listener) => {
        messageListeners.add(listener);
        return () => messageListeners.delete(listener);
      },
      onClose: (listener) => {
        closeListeners.add(listener);
        return () => closeListeners.delete(listener);
      },
      close: (code, reason) => {
        if (!closed) void invokeApp("bridge_close", { id, code, reason }).catch(() => undefined);
      },
    };
    // The caller adds its listeners once this resolves; what arrived before then follows them.
    setTimeout(() => {
      ready = true;
      for (const frame of early.splice(0)) handle(frame);
    }, 0);
    return transport;
  };
}
