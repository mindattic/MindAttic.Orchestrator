import { useVirtualizer } from "@tanstack/react-virtual";
import { useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { anchoredScrollTop, nearTop } from "./model/paging";
import type { TranscriptItem } from "./model/transcript";

/** How far above the bottom the list may be scrolled and still follow new text. */
export const PIN_SLACK_PX = 48;

export interface MessageListProps {
  readonly items: readonly TranscriptItem[];
  readonly renderItem: (item: TranscriptItem) => ReactNode;
  /** Older rows are left to fetch. */
  readonly hasOlder?: boolean;
  /** Fetches the rows before the first; called when the person scrolls near the top (M.ORCH-T4694). */
  readonly onLoadOlder?: () => void;
}

/**
 * The chat's rows in a virtual list measured as they render: it follows the bottom as rows arrive and text streams in,
 * until the person scrolls up more than PIN_SLACK_PX, and then offers a pill back to the latest. Near the top it asks for
 * older rows, and rows put above keep the ones in view where they were.
 */
export function MessageList({ items, renderItem, hasOlder = false, onLoadOlder }: MessageListProps) {
  const scroller = useRef<HTMLDivElement>(null);
  const pinnedRef = useRef(true);
  /** The scroller's scrollHeight - scrollTop as last seen, and the key of its first row then. */
  const gapRef = useRef(0);
  const firstKeyRef = useRef<string | undefined>(undefined);
  const [pinned, setPinned] = useState(true);
  // eslint-disable-next-line react-hooks/incompatible-library -- the virtualizer's functions are read during render on purpose
  const virtualizer = useVirtualizer({
    count: items.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => 96,
    getItemKey: (index) => items[index]?.key ?? index,
    overscan: 6,
  });
  const totalSize = virtualizer.getTotalSize();

  useLayoutEffect(() => {
    const el = scroller.current;
    if (!el) return;
    const firstKey = items[0]?.key;
    const prepended = firstKeyRef.current !== undefined && firstKey !== firstKeyRef.current;
    firstKeyRef.current = firstKey;
    if (pinnedRef.current) el.scrollTop = el.scrollHeight;
    else if (prepended) el.scrollTop = anchoredScrollTop(gapRef.current, el.scrollHeight);
    gapRef.current = el.scrollHeight - el.scrollTop;
    if (hasOlder && nearTop(el.scrollTop)) onLoadOlder?.();
  }, [items, totalSize, hasOlder, onLoadOlder]);

  const follow = (value: boolean) => {
    pinnedRef.current = value;
    setPinned(value);
  };
  const onScroll = () => {
    const el = scroller.current;
    if (!el) return;
    gapRef.current = el.scrollHeight - el.scrollTop;
    follow(el.scrollHeight - el.scrollTop - el.clientHeight <= PIN_SLACK_PX);
    if (hasOlder && nearTop(el.scrollTop)) onLoadOlder?.();
  };
  const jumpToLatest = () => {
    follow(true);
    const el = scroller.current;
    if (el) el.scrollTop = el.scrollHeight;
  };

  return (
    <div className="orch-chat__list">
      <div className="orch-chat__scroller" ref={scroller} onScroll={onScroll} data-testid="chat-messages">
        <div className="orch-chat__rows" style={{ height: totalSize }}>
          {virtualizer.getVirtualItems().map((row) => {
            const item = items[row.index];
            return item ? (
              <div
                key={row.key}
                ref={virtualizer.measureElement}
                data-index={row.index}
                className="orch-chat__row"
                style={{ transform: `translateY(${String(row.start)}px)` }}
              >
                <div className="orch-chat__column">{renderItem(item)}</div>
              </div>
            ) : null;
          })}
        </div>
      </div>
      {!pinned && (
        <button type="button" className="orch-chat__latest" onClick={jumpToLatest} data-testid="chat-jump-latest">
          Jump to latest
        </button>
      )}
    </div>
  );
}
