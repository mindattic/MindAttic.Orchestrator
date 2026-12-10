import { BridgeClient, BridgeConnection, isBridgeError, type TransportFactory } from "@mindattic/electron-bridge";
import type { MindatticApi } from "@mindattic/electron-bridge";
import { PEER_CHAT_STREAM, RPC_FORBIDDEN } from "../../shared/peerChatWire";
import { ChatClient } from "./client";

/** A chat on another machine, opened through UiHost's /peer-chat relay (M.ORCH-T4785). */
export interface PeerChat {
  readonly machine: string;
  readonly chatId: string;
  readonly title: string;
}

const peers = new Map<string, PeerChat>();
const clients = new Map<string, ChatClient>();
const readOnly = new Set<string>();
const listeners = new Set<() => void>();

/** The peer chat page `tabId` is, set when its sidebar row is opened. */
export function peerChatOf(tabId: string): PeerChat | undefined {
  return peers.get(tabId);
}

/** Registers `peer` as page `tabId`; its chat id then reaches `chatClient` as a peer's. */
export function openPeerChat(tabId: string, peer: PeerChat): void {
  peers.set(tabId, peer);
}

/** The text-frame transport over Main's peer-chat stream; the launch token stays in Main. */
export function peerChatTransport(peer: PeerChat): TransportFactory {
  return async () => {
    const api = (globalThis as { readonly mindattic?: MindatticApi }).mindattic;
    if (!api) throw new Error("The peer chat needs the desktop shell.");
    const stream = await api.openStream(PEER_CHAT_STREAM, { machine: peer.machine, chatId: peer.chatId });
    return {
      send: (text) => {
        stream.send(text);
      },
      onMessage: (listener) =>
        stream.onMessage((data) => {
          if (typeof data === "string") listener(data);
        }),
      onClose: (listener) => stream.onClose(listener),
      close: () => {
        stream.close();
      },
    };
  };
}

/** The ChatClient of peer chat `chatId` when the page opened it as one, started on first use; else undefined. */
export function peerChatClient(chatId: string): ChatClient | undefined {
  const existing = clients.get(chatId);
  if (existing) return existing;
  const peer = [...peers.values()].find((entry) => entry.chatId === chatId);
  if (!peer) return undefined;
  const client = new ChatClient(
    new BridgeConnection(new BridgeClient({ transport: peerChatTransport(peer), role: "electron" })),
  );
  clients.set(chatId, client);
  void client.start();
  return client;
}

/** Whether `chatId` is a peer chat. */
export function isPeerChat(chatId: string): boolean {
  return [...peers.values()].some((entry) => entry.chatId === chatId);
}

/** Notes a failed call: the peer's Gateway refusing it (Forbidden 1006) makes the chat read-only here. */
export function noteForbidden(chatId: string, error: unknown): void {
  if (!isPeerChat(chatId) || !isBridgeError(error) || error.rpcCode !== RPC_FORBIDDEN) return;
  if (readOnly.has(chatId)) return;
  readOnly.add(chatId);
  for (const listener of [...listeners]) listener();
}

export function isReadOnly(chatId: string): boolean {
  return readOnly.has(chatId);
}

export function subscribeReadOnly(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
