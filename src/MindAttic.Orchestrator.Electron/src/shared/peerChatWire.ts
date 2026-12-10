/**
 * The peer-chat stream between the renderer and UiHost's /peer-chat socket (M.ORCH-T4784), relayed by the kit's
 * createApp({ streams }) like the terminal's (M.ORCH-T4785). Main owns the socket, so the launch token never reaches the
 * renderer: the renderer opens PEER_CHAT_STREAM with PeerChatParams, Main sends peerChatFirstFrame, and the stream then
 * carries the chat's JSON-RPC frames as text, untouched, both ways.
 */

/** The stream's name in createApp({ streams }). */
export const PEER_CHAT_STREAM = "peer-chat";
/** UiHost's peer-chat socket path. */
export const PEER_CHAT_PATH = "/peer-chat";
/** The close code of a chat the mesh can't reach. */
export const PEER_CHAT_NOT_REACHED = 4404;
/** The wire error code a peer's Gateway answers with when it doesn't grant this caller the method. */
export const RPC_FORBIDDEN = 1006;

export interface PeerChatParams {
  readonly machine: string;
  readonly chatId: string;
}

const MAX_NAME = 128;

/** The params when `value` is well-formed, else undefined. */
export function readPeerChatParams(value: unknown): PeerChatParams | undefined {
  if (typeof value !== "object" || value === null) return undefined;
  const { machine, chatId } = value as Record<string, unknown>;
  if (typeof machine !== "string" || machine.length === 0 || machine.length > MAX_NAME) return undefined;
  if (typeof chatId !== "string" || chatId.length === 0 || chatId.length > MAX_NAME) return undefined;
  return { machine, chatId };
}

/** /peer-chat's first frame: the launch token with the machine and chat; throws (refusing the stream) on bad params. */
export function peerChatFirstFrame(token: string, params: unknown): string {
  const request = readPeerChatParams(params);
  if (!request) throw new Error("A peer chat stream needs a machine and a chatId.");
  return JSON.stringify({ token, ...request });
}
