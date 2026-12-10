import type { ThinkingBlock } from "../model/transcript";

/** "3s", "1m 05s": how long a block has thought. */
export function formatElapsed(ms: number): string {
  const seconds = Math.max(0, Math.round(ms / 1000));
  if (seconds < 60) return `${String(seconds)}s`;
  return `${String(Math.floor(seconds / 60))}m ${String(seconds % 60).padStart(2, "0")}s`;
}

/** The collapsed row's label: "Thinking... 4s" while it streams (`now` ticks), "Thought for 12s" once it ended. */
export function thinkingLabel(block: ThinkingBlock, now: number): string {
  if (!block.done) return `Thinking... ${formatElapsed(now - block.startedAt)}`;
  return block.endedAt === null ? "Thought" : `Thought for ${formatElapsed(block.endedAt - block.startedAt)}`;
}

/** Which thinking blocks the person opened, by chat and block, for the session: a row scrolled away and back keeps it. */
const expanded = new Set<string>();

function expansionKey(chatId: string, blockId: string): string {
  return `${chatId}\n${blockId}`;
}

/** Collapsed until the person opens it. */
export function isThinkingExpanded(chatId: string, blockId: string): boolean {
  return expanded.has(expansionKey(chatId, blockId));
}

export function setThinkingExpanded(chatId: string, blockId: string, open: boolean): void {
  const key = expansionKey(chatId, blockId);
  if (open) expanded.add(key);
  else expanded.delete(key);
}
