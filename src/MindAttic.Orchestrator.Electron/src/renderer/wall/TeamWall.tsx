import { EmptyState } from "@mindattic/electron-react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { host } from "../host";
import { WallTile } from "./WallTile";
import { sameList, snapshotsById, wallEntries, watchList, WATCH_SETTLE_MS } from "./wall";
import "./wall.css";

/** The tiles near the screen as well as on it, so text is there before a tile scrolls in. */
const NEAR_SCREEN = "200px";

/**
 * Which tiles are on screen, by tab id, from one IntersectionObserver over every tile. A tile's ref may come before the
 * observer exists (refs run before effects), so the elements are kept and observed once it does.
 */
function useShownTiles(): [ReadonlySet<string>, (element: HTMLElement | null, tabId: string) => void] {
  const [shown, setShown] = useState<ReadonlySet<string>>(() => new Set());
  const elements = useRef(new Map<string, HTMLElement>());
  const observer = useRef<IntersectionObserver | undefined>(undefined);

  useEffect(() => {
    const watching = new IntersectionObserver(
      (changes) => {
        setShown((previous) => {
          const next = new Set(previous);
          for (const change of changes) {
            const tabId = (change.target as HTMLElement).dataset.tabId;
            if (!tabId) continue;
            if (change.isIntersecting) next.add(tabId);
            else next.delete(tabId);
          }
          return next;
        });
      },
      { rootMargin: NEAR_SCREEN },
    );
    for (const element of elements.current.values()) watching.observe(element);
    observer.current = watching;
    return () => {
      watching.disconnect();
      observer.current = undefined;
    };
  }, []);

  const observe = useCallback((element: HTMLElement | null, tabId: string) => {
    const old = elements.current.get(tabId);
    if (old && old !== element) {
      observer.current?.unobserve(old);
      elements.current.delete(tabId);
      setShown((previous) => {
        if (!previous.has(tabId)) return previous;
        const next = new Set(previous);
        next.delete(tabId);
        return next;
      });
    }
    if (element && old !== element) {
      elements.current.set(tabId, element);
      observer.current?.observe(element);
    }
  }, []);

  return [shown, observe];
}

/** Whether the window is hidden or minimized: then no tile is watched. */
function useDocumentHidden(): boolean {
  const [hidden, setHidden] = useState(() => document.hidden);
  useEffect(() => {
    const onChange = () => {
      setHidden(document.hidden);
    };
    document.addEventListener("visibilitychange", onChange);
    return () => {
      document.removeEventListener("visibilitychange", onChange);
    };
  }, []);
  return hidden;
}

/**
 * panel/wall: the team wall (WPF's TeamWallWindow). Every CLI of every login and mesh node in the tabs slice, terminal and
 * chat, as a tile saying whose it is and whether it needs the person, those that do first. Only the tiles on screen are
 * named to cmd.wall.watch, so only their text is read (Core's WallModel, at most its reads-per-second setting); the rest draw
 * no text. Hidden or closed, the wall watches nothing. A click on a tile opens its tab.
 */
export function TeamWall() {
  const tabs = host.useHostState("tabs");
  const wall = host.useHostState("wall");
  // The call alone: the hook's result is a new object at every reply.
  const { call: watch } = host.useHostCall("cmd.wall.watch");
  const snapshots = useMemo(() => snapshotsById(wall), [wall]);
  const entries = useMemo(() => wallEntries(tabs, snapshots), [tabs, snapshots]);
  const [shown, observe] = useShownTiles();
  const hidden = useDocumentHidden();
  const watched = useRef<readonly string[]>([]);
  const wanted = useMemo(() => watchList(entries, shown, hidden), [entries, shown, hidden]);

  useEffect(() => {
    if (sameList(wanted, watched.current)) return;
    const timer = window.setTimeout(() => {
      watched.current = wanted;
      void watch({ tabIds: wanted }).catch(() => undefined);
    }, WATCH_SETTLE_MS);
    return () => {
      window.clearTimeout(timer);
    };
  }, [wanted, watch]);

  useEffect(
    () => () => {
      if (watched.current.length > 0) void watch({ tabIds: [] }).catch(() => undefined);
      watched.current = [];
    },
    [watch],
  );

  if (!tabs) return <EmptyState title="Team Wall" description="Connecting to the backend..." />;
  if (entries.length === 0) return <EmptyState title="Team Wall" description="No CLI is open on any machine." />;
  const asking = entries.filter((entry) => entry.needsYou).length;
  return (
    <div className="orch-wall" data-testid="team-wall">
      <p className="orch-wall__summary" role="status">
        {asking > 0 ? `${asking.toLocaleString()} need${asking === 1 ? "s" : ""} you · ` : ""}
        {`${entries.length.toLocaleString()} CLI${entries.length === 1 ? "" : "s"}`}
      </p>
      <div className="orch-wall__grid">
        {entries.map((entry) => (
          <WallTile
            key={entry.tab.id}
            entry={entry}
            snapshot={snapshots.get(entry.tab.id)}
            shown={shown.has(entry.tab.id)}
            observe={observe}
          />
        ))}
      </div>
    </div>
  );
}
