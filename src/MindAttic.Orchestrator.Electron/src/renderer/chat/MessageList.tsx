import { useVirtualizer } from "@tanstack/react-virtual";
import { useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { TranscriptItem } from "./model/transcript";

/** How far above the bottom the list may be scrolled and still follow new text. */
export const PIN_SLACK_PX = 48;

export interface MessageListProps {
  readonly items: readonly TranscriptItem[];
  readonly renderItem: (item: TranscriptItem) => ReactNode;
}

/**
 * The chat's rows in a virtual list measured as they render: it follows the bottom as rows arrive and text streams in,
 * until the person scrolls up more than PIN_SLACK_PX, and then offers a pill back to the latest.
 */
export function MessageList({ items, renderItem }: MessageListProps) {
  const scroller = useRef<HTMLDivElement>(null);
  const pinnedRef = useRef(true);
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
    if (el && pinnedRef.current) el.scrollTop = el.scrollHeight;
  }, [items, totalSize]);

  const follow = (value: boolean) => {
    pinnedRef.current = value;
    setPinned(value);
  };
  const onScroll = () => {
    const el = scroller.current;
    if (el) follow(el.scrollHeight - el.scrollTop - el.clientHeight <= PIN_SLACK_PX);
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
