import type { ConnectionState } from "@mindattic/electron-bridge";
import type { ChatQueuedMessage } from "../../../shared/chat-contract";
import type { TranscriptItem } from "../model/transcript";

/** The key fields the composer reads, as a KeyboardEvent carries them. */
export interface ComposerKey {
  readonly key: string;
  readonly shiftKey: boolean;
  readonly ctrlKey: boolean;
  readonly altKey: boolean;
  readonly metaKey: boolean;
  /** An IME is composing: its Enter picks a candidate and must not send. */
  readonly isComposing: boolean;
}

export interface ComposerKeyState {
  readonly draft: string;
  /** A turn is running. */
  readonly running: boolean;
  /** Why the composer can't send, or null when it can. */
  readonly disabledReason: string | null;
  /** The text Up brings back into an empty composer, or null when there is none. */
  readonly lastMessage: string | null;
  /** The @ file or slash command popup is open with this many rows (M.ORCH-T3675); 0 or absent when it is closed. */
  readonly popupRows?: number;
  /** Text is selected in the box (Ctrl+C then copies it). */
  readonly selection?: boolean;
  /** Attachment chips waiting to go with the next message (M.ORCH-T3674); a message of attachments alone may be sent. */
  readonly attachments?: number;
  /** Milliseconds since the last Esc that did nothing else, or absent: a second Esc soon after rewinds (M.ORCH-T5519). */
  readonly escapeAgoMs?: number;
}

/** How soon a second Esc must follow the first to rewind, as in Claude Code. */
export const doubleEscapeMs = 800;

/**
 * What a key does in the composer: `send` the draft, `interrupt` the running turn, `recall` the last message,
 * `cycleMode` (Shift+Tab steps the permission mode as in Claude Code, M.ORCH-T3676), `block` (swallow the key, e.g.
 * Enter on an empty draft) or `default` (let the textarea have it, Shift+Enter's newline included). While a popup is
 * open (M.ORCH-T3675) Up and Down move its highlight (`popupUp`, `popupDown`), Enter and Tab pick the row (`popupPick`)
 * and Esc closes only the popup (`popupClose`), never interrupting the turn.
 */
export type ComposerKeyAction =
  | "send"
  | "interrupt"
  | "recall"
  | "cycleMode"
  /** Alt+V: the clipboard's image as an attachment chip, as Claude Code's Alt+V (M.ORCH-T5511). */
  | "pasteImage"
  /** Ctrl+C with nothing selected in a non-empty box: clears it, as Claude Code's Ctrl+C (M.ORCH-T5510). */
  | "clearDraft"
  /** Esc twice on an empty box: pick an earlier prompt to go back to (M.ORCH-T5519). */
  | "rewind"
  /** Ctrl+R: search earlier prompts (M.ORCH-T5518). */
  | "searchHistory"
  | "popupUp"
  | "popupDown"
  | "popupPick"
  | "popupClose"
  | "block"
  | "default";

export function composerKeyAction(key: ComposerKey, state: ComposerKeyState): ComposerKeyAction {
  if (key.isComposing) return "default";
  if (state.popupRows !== undefined && state.popupRows > 0) {
    const popup = popupKeyAction(key);
    if (popup) return popup;
  }
  switch (key.key) {
    case "Enter":
      if (key.shiftKey || key.altKey || key.ctrlKey || key.metaKey) return "default";
      return canSend(state.draft, state.disabledReason, state.attachments) ? "send" : "block";
    case "Escape":
      if (state.running) return "interrupt";
      return state.draft === "" && state.escapeAgoMs !== undefined && state.escapeAgoMs <= doubleEscapeMs ? "rewind" : "default";
    case "ArrowUp":
      return state.draft === "" && state.lastMessage ? "recall" : "default";
    case "r":
    case "R":
      return key.ctrlKey && !key.altKey && !key.shiftKey && !key.metaKey && state.disabledReason === null
        ? "searchHistory"
        : "default";
    case "c":
    case "C":
      return key.ctrlKey && !key.altKey && !key.shiftKey && !key.metaKey && !state.selection && state.draft !== ""
        ? "clearDraft"
        : "default";
    case "v":
    case "V":
      return key.altKey && !key.ctrlKey && !key.shiftKey && !key.metaKey && state.disabledReason === null
        ? "pasteImage"
        : "default";
    case "Tab":
      return key.shiftKey && !key.altKey && !key.ctrlKey && !key.metaKey && state.disabledReason === null
        ? "cycleMode"
        : "default";
    default:
      return "default";
  }
}

function popupKeyAction(key: ComposerKey): ComposerKeyAction | null {
  const modified = key.shiftKey || key.altKey || key.ctrlKey || key.metaKey;
  switch (key.key) {
    case "ArrowUp":
      return modified ? null : "popupUp";
    case "ArrowDown":
      return modified ? null : "popupDown";
    case "Enter":
    case "Tab":
      return modified ? null : "popupPick";
    case "Escape":
      return "popupClose";
    default:
      return null;
  }
}

/** A draft with text or attachments goes while ChatHost is connected; one sent during a turn is queued by ChatHost. */
export function canSend(draft: string, disabledReason: string | null, attachments = 0): boolean {
  return disabledReason === null && (draft.trim() !== "" || attachments > 0);
}

/** Why the composer is disabled while ChatHost's connection is not open, or null when it is. */
export function composerDisabledReason(state: ConnectionState): string | null {
  switch (state) {
    case "open":
      return null;
    case "idle":
    case "connecting":
      return "Connecting to ChatHost...";
    case "reconnecting":
      return "ChatHost disconnected; reconnecting...";
    case "down":
      return "ChatHost is not running";
  }
}

/** The person's last message: the newest queued one, else the newest sent card with text. */
export function lastMessage(items: readonly TranscriptItem[], queue: readonly ChatQueuedMessage[]): string | null {
  const queued = queue.at(-1);
  if (queued) return queued.text;
  for (let i = items.length - 1; i >= 0; i--) {
    const item = items[i];
    if (item?.kind === "user" && item.text) return item.text;
  }
  return null;
}

/** A queued chip's text: the message's first line, cut at `max` characters, with its attachments counted. */
export function queueChipLabel(message: ChatQueuedMessage, max = 60): string {
  const firstLine = message.text.trim().split(/\r?\n/, 1)[0] ?? "";
  const more = message.text.trim().includes("\n");
  const text = firstLine.length > max ? `${firstLine.slice(0, max - 3)}...` : more ? `${firstLine} ...` : firstLine;
  const attachments =
    message.attachmentCount > 0
      ? ` (+${String(message.attachmentCount)} attachment${message.attachmentCount === 1 ? "" : "s"})`
      : "";
  return text + attachments;
}

/** Each chat's unsent draft for the session: switching pages and back keeps it. */
const drafts = new Map<string, string>();

export function getDraft(chatId: string): string {
  return drafts.get(chatId) ?? "";
}

export function setDraft(chatId: string, text: string): void {
  if (text === "") drafts.delete(chatId);
  else drafts.set(chatId, text);
}

/**
 * Ctrl+R's search through earlier prompts (M.ORCH-T5518), as Claude Code's: the `skip`-th newest prompt in `history`
 * (oldest first) containing `query`, case-insensitive, the same prompt never twice; undefined when there is no such one.
 */
export function historyMatch(history: readonly string[], query: string, skip = 0): string | undefined {
  const needle = query.toLowerCase();
  const seen = new Set<string>();
  let left = skip;
  for (let i = history.length - 1; i >= 0; i--) {
    const prompt = history[i] ?? "";
    if (!prompt.trim() || seen.has(prompt)) continue;
    seen.add(prompt);
    if (!prompt.toLowerCase().includes(needle)) continue;
    if (left === 0) return prompt;
    left--;
  }
  return undefined;
}
