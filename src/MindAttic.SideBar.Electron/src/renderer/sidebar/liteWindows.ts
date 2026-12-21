/**
 * Open CliLite shows each new CliLite's window at once, as Open Claude shows its CLI's (M.ORCH-T5510). cmd.cli.new answers
 * only whether it started, so the picker notes what it asked for here, and the chats slice's next new Lite chat on that login
 * in that repo is the one to open.
 */

/** One CliLite asked for and not yet seen in the chats slice. */
export interface PendingLite {
  readonly login: string;
  /** The repo as the picker named it (a roster name or a folder path). */
  readonly repo: string;
  readonly askedAt: number;
}

/** How long a pending CliLite waits for its chat to appear before it is dropped. */
export const PENDING_LITE_MS = 60_000;

/** The chat fields the matching reads. */
export interface LiteChatRow {
  readonly chatId: string;
  readonly login: string;
  readonly cwd: string;
  readonly provider?: string | null;
}

/**
 * Pairs new chats with pending asks: each pending ask takes the first chat not in `known`, on its login (case-insensitive), on
 * provider Lite, whose folder is the repo (its last segment matches the repo's last segment). Answers the chat ids to open and
 * the asks still waiting (those not matched and younger than PENDING_LITE_MS at `now`).
 */
export function matchNewLiteChats(
  pending: readonly PendingLite[],
  chats: readonly LiteChatRow[],
  known: ReadonlySet<string>,
  now: number,
): { readonly open: string[]; readonly waiting: PendingLite[] } {
  const used = new Set<string>();
  const open: string[] = [];
  const waiting: PendingLite[] = [];
  for (const ask of pending) {
    const chat = chats.find(
      (c) =>
        !known.has(c.chatId) &&
        !used.has(c.chatId) &&
        (c.provider ?? "").toLowerCase() === "lite" &&
        c.login.toLowerCase() === ask.login.toLowerCase() &&
        lastSegment(c.cwd) === lastSegment(ask.repo),
    );
    if (chat) {
      used.add(chat.chatId);
      open.push(chat.chatId);
    } else if (now - ask.askedAt < PENDING_LITE_MS) waiting.push(ask);
  }
  return { open, waiting };
}

function lastSegment(folder: string): string {
  return (folder.replace(/[\\/]+$/, "").split(/[\\/]/).pop() ?? "").toLowerCase();
}
