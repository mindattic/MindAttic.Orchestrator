import type { ChatHistory, ChatTranscriptEvent } from "../../../shared/chat-contract";
import { buildTranscript, emptyTranscript, type Transcript } from "./transcript";

/** How many transcript records one `chat.history` page asks for (M.ORCH-T4694). */
export const HISTORY_PAGE_SIZE = 200;

/** How close to the top of the list, in pixels, the person scrolls before the page before is fetched. */
export const LOAD_OLDER_SLACK_PX = 400;

/** Where the events this page holds begin: older ones are below `beforeSeq`, and `hasMore` says whether any are left. */
export interface HistoryCursor {
  readonly beforeSeq: number;
  readonly hasMore: boolean;
}

/**
 * The cursor of the newest page a chat opens with: the page's first seq, which the chat is then subscribed from, so the
 * subscription's replay brings that page again with whatever ChatHost still holds in memory (a block still being written
 * is not in `chat.history` until it ends). Without a transcript yet, from seq 1 with nothing older.
 */
export function openingCursor(newest: ChatHistory): HistoryCursor {
  const first = newest.events[0];
  return first ? { beforeSeq: first.seq, hasMore: newest.hasMore } : { beforeSeq: 1, hasMore: false };
}

/** A page fetched with `beforeSeq: cursor.beforeSeq` put in front of `retained`, and the cursor for the page before it. */
export function prependPage(
  retained: readonly ChatTranscriptEvent[],
  cursor: HistoryCursor,
  page: ChatHistory,
): { events: ChatTranscriptEvent[]; cursor: HistoryCursor } {
  const older = page.events.filter((event) => event.seq < cursor.beforeSeq);
  const first = older[0];
  return {
    events: [...older, ...retained],
    cursor: first ? { beforeSeq: first.seq, hasMore: page.hasMore } : { beforeSeq: cursor.beforeSeq, hasMore: false },
  };
}

/**
 * The transcript folded again from `events` oldest first, keeping the sent messages' text `from` knew: a prepended page
 * changes what every later event folds onto, so it is rebuilt whole rather than folded in front.
 */
export function rebuildTranscript(events: readonly ChatTranscriptEvent[], from: Transcript): Transcript {
  return buildTranscript(events, { ...emptyTranscript, sent: from.sent });
}

/** Whether the list is scrolled close enough to its top to fetch the page before. */
export function nearTop(scrollTop: number, slack: number = LOAD_OLDER_SLACK_PX): boolean {
  return scrollTop <= slack;
}

/** The scrollTop that keeps the rows in view where they were after rows were put above them: the same gap to the bottom. */
export function anchoredScrollTop(gapToBottom: number, scrollHeight: number): number {
  return Math.max(0, scrollHeight - gapToBottom);
}
