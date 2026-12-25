import { permissionModes, type ChatPermissionMode } from "../protocol/chat-rpc.js";
import type { ChatTranscriptEvent } from "../protocol/chat-events.js";

/** The longest title taken from a chat's first message. */
export const titleMaxChars = 60;

/** A chat's title from its first message: the first line with text, cut to `max` characters; null when it has none. */
export function titleFromMessage(text: string, max = titleMaxChars): string | null {
  const line = text
    .split(/\r?\n/)
    .map((l) => l.trim())
    .find((l) => l !== "");
  if (line === undefined) return null;
  return line.length <= max ? line : `${line.slice(0, max - 1).trimEnd()}…`;
}

/** The seq a restored chat's next event gets: one past the newest its transcript holds, and past its seq mark. */
export function nextSeqAfter(events: readonly ChatTranscriptEvent[] | undefined, markedSeq = 0): number {
  let last = markedSeq;
  for (const event of events ?? []) last = Math.max(last, event.seq);
  return last + 1;
}

/** A permission mode kept in `chats.json`, when it is one ChatHost takes. */
export function keptPermissionMode(mode: string | null): ChatPermissionMode | undefined {
  return (permissionModes as readonly string[]).includes(mode ?? "") ? (mode as ChatPermissionMode) : undefined;
}
