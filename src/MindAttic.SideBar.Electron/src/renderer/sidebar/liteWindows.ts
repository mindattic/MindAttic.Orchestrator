/**
 * Every CliLite gets its window as it starts, as every Claude CLI gets its terminal window (M.ORCH-T5510): Open CliLite's,
 * one started by `orchestrator org start`, /research, /amy or any other caller of cmd.cli.new. SideBar watches the chats
 * slice and opens the window of each Lite chat on this machine it hasn't seen before. The chats there when it first reads
 * the slice are known already, and a chat stays known for the session, so a ChatHost restart that brings chats back opens
 * nothing.
 */

/** The chat fields the check reads. */
export interface LiteChatRow {
  readonly chatId: string;
  readonly provider?: string | null;
  /** The mesh machine it runs on; null on this one. */
  readonly node?: string | null;
}

/** The ids of Lite chats on this machine not in `known`, in the slice's order. */
export function newLiteChats(chats: readonly LiteChatRow[], known: ReadonlySet<string>): string[] {
  return chats
    .filter((c) => !known.has(c.chatId) && (c.provider ?? "").toLowerCase() === "lite" && (c.node ?? null) === null)
    .map((c) => c.chatId);
}
