import { memo, useEffect, useState } from "react";
import { StreamingMarkdown } from "../markdown/StreamingMarkdown";
import type { ThinkingBlock as Block } from "../model/transcript";
import { isThinkingExpanded, setThinkingExpanded, thinkingLabel } from "./thinking";

/**
 * Claude's reasoning (M.ORCH-T3667) as in Claude Code desktop: a collapsed row reading "Thinking... Ns" with a shimmer
 * while it streams and "Thought for Ns" once it ended, which opens to the reasoning as markdown. The open state is kept
 * per block for the session. Only this row ticks each second, and only while it streams.
 */
export const ThinkingBlock = memo(function ThinkingBlock({
  chatId,
  block,
}: {
  readonly chatId: string;
  readonly block: Block;
}) {
  const [open, setOpen] = useState(() => isThinkingExpanded(chatId, block.id));
  const now = useNow(!block.done);
  const toggle = () => {
    setThinkingExpanded(chatId, block.id, !open);
    setOpen(!open);
  };
  return (
    <div className="orch-chat__thinking" data-testid="thinking-block">
      <button type="button" className="orch-chat__thinking-row" aria-expanded={open} onClick={toggle}>
        <span className="orch-chat__thinking-chevron" aria-hidden>
          {open ? "▾" : "▸"}
        </span>
        <span className={block.done ? undefined : "orch-chat__thinking-live"}>{thinkingLabel(block, now)}</span>
      </button>
      {open && block.text && (
        <div className="orch-chat__thinking-text">
          <StreamingMarkdown text={block.text} />
        </div>
      )}
    </div>
  );
});

/** The time, again each second while `live`; a block only goes from live to done, so mounting gives its start. */
function useNow(live: boolean): number {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    if (!live) return;
    const timer = setInterval(() => {
      setNow(Date.now());
    }, 1000);
    return () => {
      clearInterval(timer);
    };
  }, [live]);
  return now;
}
