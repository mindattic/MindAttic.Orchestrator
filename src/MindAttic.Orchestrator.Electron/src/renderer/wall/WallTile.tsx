import { Badge, Card } from "@mindattic/electron-react";
import { memo, useCallback } from "react";
import { openRoute } from "../app/routes";
import { stateText, tileLines, tileRoute, tileSubtitle, type WallEntry, type WallSnapshot } from "./wall";

interface WallTileProps {
  readonly entry: WallEntry;
  readonly snapshot: WallSnapshot | undefined;
  /** On screen: only then is its text drawn (and its tab watched). */
  readonly shown: boolean;
  readonly observe: (element: HTMLElement | null, tabId: string) => void;
}

/** One CLI on the team wall: whose it is and its state over a read-only snapshot of its text; a click opens its tab. */
export const WallTile = memo(function WallTile({ entry, snapshot, shown, observe }: WallTileProps) {
  const open = () => {
    openRoute(tileRoute(entry));
  };
  const tabId = entry.tab.id;
  const ref = useCallback(
    (element: HTMLElement | null) => {
      observe(element, tabId);
    },
    [observe, tabId],
  );
  const lines = shown ? tileLines(snapshot) : [];
  return (
    <div
      ref={ref}
      className={entry.needsYou ? "orch-wall__cell orch-wall__cell--asking" : "orch-wall__cell"}
      data-testid="wall-tile"
      data-tab-id={tabId}
    >
      <Card
        className="orch-wall__tile"
        title={entry.tab.title}
        subtitle={tileSubtitle(entry)}
        actions={<Badge kind={entry.needsYou ? "warn" : "neutral"}>{stateText(entry)}</Badge>}
        role="button"
        tabIndex={0}
        aria-label={`${entry.tab.title}: ${stateText(entry)}. Open its tab`}
        onClick={open}
        onKeyDown={(event) => {
          if (event.key === "Enter" || event.key === " ") {
            event.preventDefault();
            open();
          }
        }}
      >
        <pre className={entry.tab.kind === "chat" ? "orch-wall__text orch-wall__text--chat" : "orch-wall__text"}>
          {lines.length > 0 ? lines.join("\n") : shown ? "Reading…" : ""}
        </pre>
      </Card>
    </div>
  );
});
