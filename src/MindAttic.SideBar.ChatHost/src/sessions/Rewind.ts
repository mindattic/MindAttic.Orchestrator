// Double-Esc rewind (M.ORCH-T5519), as Claude Code's: the conversation goes back to just before an earlier prompt. The
// session is forked up to the entry before that prompt (the SDK's forkSession upToMessageId), the chat continues on the
// fork, and the prompt's text goes back in the box.

/** Where a rewind cuts: the entry the fork keeps last, or null to start a fresh session (the prompt was the first). */
export interface RewindPoint {
  readonly keepThrough: string | null;
}

/**
 * Finds where to cut a transcript (JSONL `lines`) to rewind to just before the prompt `messageId`, whose text was
 * `text`: the prompt's entry is the main-thread user entry whose uuid or promptId is `messageId`, else the last one whose
 * text is `text`; the cut keeps its parent. Undefined when the prompt isn't in the transcript.
 */
export function rewindPoint(lines: readonly string[], messageId: string, text: string | null): RewindPoint | undefined {
  interface Entry {
    readonly uuid?: unknown;
    readonly parentUuid?: unknown;
    readonly promptId?: unknown;
    readonly text: string | null;
  }
  const users: Entry[] = [];
  for (const line of lines) {
    if (!line.trim()) continue;
    let entry: unknown;
    try {
      entry = JSON.parse(line);
    } catch {
      continue;
    }
    if (typeof entry !== "object" || entry === null) continue;
    const e = entry as { type?: unknown; isSidechain?: unknown; uuid?: unknown; parentUuid?: unknown; promptId?: unknown; message?: { content?: unknown } };
    if (e.type !== "user" || e.isSidechain === true) continue;
    users.push({ uuid: e.uuid, parentUuid: e.parentUuid, promptId: e.promptId, text: promptText(e.message?.content) });
  }
  const found =
    users.find((u) => u.uuid === messageId) ??
    users.find((u) => u.promptId === messageId && u.text !== null) ??
    (text === null ? undefined : [...users].reverse().find((u) => u.text !== null && u.text.trim() === text.trim()));
  if (found === undefined) return undefined;
  return { keepThrough: typeof found.parentUuid === "string" && found.parentUuid !== "" ? found.parentUuid : null };
}

/** A user entry's prompt text: its string content, or its text blocks joined; null for a tool result or no text. */
export function promptText(content: unknown): string | null {
  if (typeof content === "string") return content;
  if (!Array.isArray(content)) return null;
  const texts: string[] = [];
  for (const block of content as unknown[]) {
    if (typeof block !== "object" || block === null) continue;
    const b = block as { type?: unknown; text?: unknown };
    if (b.type === "tool_result") return null;
    if (b.type === "text" && typeof b.text === "string") texts.push(b.text);
  }
  return texts.length > 0 ? texts.join("\n") : null;
}
