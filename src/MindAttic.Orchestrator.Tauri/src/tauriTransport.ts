import { BridgeError, type MindatticBridgeApi, type Transport, type TransportFactory } from "@mindattic/electron-bridge";
import { Channel, invoke } from "@tauri-apps/api/core";

type RelayEvent = { readonly text: string } | { readonly closed: readonly [number, string] };

/** The page tells the shell how far it has read after this many frames (src-tauri/src/relay.rs stops reading UiHost past its limit). */
const ACK_EVERY = 64;

/**
 * The Tauri page's transport (M.ORCH-T4168): frames go through the shell's bridge_* commands to its relay, which holds
 * UiHost's socket and adds the token to hello. Pass it to createBridge with no token.
 */
export function tauriTransport(): TransportFactory {
  return async () => {
    const messageListeners = new Set<(text: string) => void>();
    const closeListeners = new Set<(code: number, reason: string) => void>();
    const early: RelayEvent[] = [];
    let id: number | undefined;
    let closed = false;
    let received = 0;

    function handle(event: RelayEvent): void {
      if (closed) return;
      if ("text" in event) {
        received++;
        if (received % ACK_EVERY === 0) void invoke("bridge_ack", { id, count: received });
        for (const listener of [...messageListeners]) listener(event.text);
        return;
      }
      closed = true;
      for (const listener of [...closeListeners]) listener(event.closed[0], event.closed[1]);
      closeListeners.clear();
      messageListeners.clear();
    }

    const channel = new Channel<RelayEvent>();
    channel.onmessage = (event) => {
      if (id === undefined) early.push(event);
      else handle(event);
    };
    try {
      id = await invoke<number>("bridge_open", { onEvent: channel });
    } catch (error) {
      throw new BridgeError("connectionClosed", "The connection could not be opened.", { cause: error });
    }
    const transport: Transport = {
      send: (text) => {
        if (!closed) void invoke("bridge_send", { id, text });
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
        if (!closed) void invoke("bridge_close", { id, code, reason });
      },
    };
    setTimeout(() => {
      for (const event of early.splice(0)) handle(event);
    }, 0);
    return transport;
  };
}

const bridges = new Map<string, MindatticBridgeApi>();

/**
 * The Tauri page's `window.mindattic.bridgeFor` (M.ORCH-T4721): the relay API ipcTransport expects, over the shell's
 * `<name>_open`, `_send`, `_close` and `_ack` commands (src-tauri/src/relay.rs's `chat_*` reach ChatHost, whose token
 * stays in the shell).
 */
export function tauriBridgeFor(name: string): MindatticBridgeApi {
  const known = bridges.get(name);
  if (known) return known;
  const messageListeners = new Set<(id: number, text: string) => void>();
  const closeListeners = new Set<(id: number, code: number, reason: string) => void>();

  async function open(): Promise<number> {
    const early: RelayEvent[] = [];
    let id: number | undefined;
    let closed = false;
    let received = 0;

    function handle(relayId: number, event: RelayEvent): void {
      if (closed) return;
      if ("text" in event) {
        received++;
        if (received % ACK_EVERY === 0) void invoke(`${name}_ack`, { id: relayId, count: received }).catch(() => undefined);
        for (const listener of [...messageListeners]) listener(relayId, event.text);
        return;
      }
      closed = true;
      for (const listener of [...closeListeners]) listener(relayId, event.closed[0], event.closed[1]);
    }

    const channel = new Channel<RelayEvent>();
    channel.onmessage = (event) => {
      if (id === undefined) early.push(event);
      else handle(id, event);
    };
    const opened = await invoke<number>(`${name}_open`, { onEvent: channel });
    setTimeout(() => {
      id = opened;
      for (const event of early.splice(0)) handle(opened, event);
    }, 0);
    return opened;
  }

  const bridge: MindatticBridgeApi = {
    backend: name,
    open,
    send: (id, text) => void invoke(`${name}_send`, { id, text }).catch(() => undefined),
    close: (id, code, reason) => void invoke(`${name}_close`, { id, code, reason }).catch(() => undefined),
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
