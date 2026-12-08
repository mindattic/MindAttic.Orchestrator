/**
 * The terminal stream between the renderer and UiHost's /term socket (protocol.md section 6), relayed by the kit's
 * createApp({ streams }) (M.ORCH-T4042). Main owns the socket, so the launch token never reaches the renderer: the
 * renderer opens the TERM_STREAM stream with TermParams, Main sends termFirstFrame, and the stream carries the
 * socket's own messages (binary as Uint8Array, text as string) until it closes.
 */

/** The stream's name in createApp({ streams }). */
export const TERM_STREAM = "term";
/** UiHost's terminal socket path. */
export const TERM_PATH = "/term";
/** The largest message either way; a larger one from the page closes the socket with 1009. */
export const TERM_MAX_MESSAGE_BYTES = 64 * 1024;

/** Close codes: UiHost's refusals and Main's own. */
export const TermCloseCode = {
  normal: 1000,
  tooBig: 1009,
  backendDown: 1013,
  badHello: 4400,
  badToken: 4401,
  notFound: 4404,
  helloTimeout: 4408,
} as const;

export interface TermParams {
  readonly sessionId: string;
  readonly cols: number;
  readonly rows: number;
}

/** How a session's stream closed. */
export interface TermClosed {
  readonly code: number;
  readonly reason: string;
}

/** A text message from the host. */
export type TermHostText =
  | { readonly type: "resize"; readonly cols: number; readonly rows: number; readonly owned?: boolean }
  | { readonly type: "exit"; readonly code: number };

const MAX_SESSION_ID = 200;

/** The params when `value` is well-formed, else undefined. */
export function readTermParams(value: unknown): TermParams | undefined {
  if (typeof value !== "object" || value === null) return undefined;
  const { sessionId, cols, rows } = value as Record<string, unknown>;
  if (typeof sessionId !== "string" || sessionId.length === 0 || sessionId.length > MAX_SESSION_ID) return undefined;
  if (!isSize(cols) || !isSize(rows)) return undefined;
  return { sessionId, cols, rows };
}

/** /term's first frame: the launch token with the session and its size; throws (refusing the stream) on bad params. */
export function termFirstFrame(token: string, params: unknown): string {
  const request = readTermParams(params);
  if (!request) throw new Error("A terminal stream needs a sessionId, cols and rows.");
  return JSON.stringify({ token, ...request });
}

function isSize(value: unknown): value is number {
  return typeof value === "number" && Number.isInteger(value) && value > 0 && value <= 4096;
}

/** A host text message, or undefined for one this page doesn't act on. */
export function parseHostText(text: string): TermHostText | undefined {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return undefined;
  }
  if (typeof value !== "object" || value === null) return undefined;
  const message = value as Record<string, unknown>;
  if (message.type === "resize" && isSize(message.cols) && isSize(message.rows)) {
    return typeof message.owned === "boolean"
      ? { type: "resize", cols: message.cols, rows: message.rows, owned: message.owned }
      : { type: "resize", cols: message.cols, rows: message.rows };
  }
  if (message.type === "exit" && typeof message.code === "number") return { type: "exit", code: message.code };
  return undefined;
}

/** `bytes` as messages of at most `max` bytes, in order. */
export function chunkBytes(bytes: Uint8Array, max = TERM_MAX_MESSAGE_BYTES): Uint8Array[] {
  if (bytes.byteLength <= max) return bytes.byteLength === 0 ? [] : [bytes];
  const chunks: Uint8Array[] = [];
  for (let start = 0; start < bytes.byteLength; start += max) chunks.push(bytes.subarray(start, start + max));
  return chunks;
}
