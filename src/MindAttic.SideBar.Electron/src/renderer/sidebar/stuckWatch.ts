import { useSyncExternalStore } from "react";
import { cliPrefs } from "./cliPrefs";

// The stuck warning (M.ORCH-T5129): a busy CLI whose screen hasn't changed for STUCK_MS is likely hung. The page reads each busy
// CLI's last lines at each poll (cmd.cli.peek, a one-shot that never joins its viewers) and notes when they last changed.
// A CLI that stops being busy is forgotten. The pure parts are exported for tests.

/** A busy CLI whose screen hasn't changed for this long is marked stuck. */
export const STUCK_MS = 15 * 60_000;

/** What was last seen of a busy CLI: its screen and when that last changed. */
export interface Seen {
  readonly screen: string;
  readonly changedAt: number;
}

/**
 * <paramref name="before"/> brought up to <paramref name="screens"/> (each busy CLI's screen just read, by tab id) at
 * <paramref name="now"/>: a changed or new screen starts again from now, an unchanged one keeps when it last changed, and a CLI
 * no longer read (not busy any more, or unreadable) is dropped.
 */
export function seenOf(
  before: ReadonlyMap<string, Seen>,
  screens: ReadonlyMap<string, string>,
  now: number,
): Map<string, Seen> {
  const next = new Map<string, Seen>();
  for (const [tabId, screen] of screens) {
    const was = before.get(tabId);
    next.set(tabId, was?.screen === screen ? was : { screen, changedAt: now });
  }
  return next;
}

/** The tab ids among <paramref name="seen"/> that look stuck at <paramref name="now"/>. */
export const stuckOf = (seen: ReadonlyMap<string, Seen>, now: number, stuckMs = STUCK_MS): Set<string> =>
  new Set([...seen].filter(([, each]) => now - each.changedAt >= stuckMs).map(([tabId]) => tabId));

let seen: ReadonlyMap<string, Seen> = new Map();
let stuck: ReadonlySet<string> = new Set();
const listeners = new Set<() => void>();

/** Notes the busy CLIs' screens just read. */
export function noteScreens(screens: ReadonlyMap<string, string>, now = Date.now()): void {
  seen = seenOf(seen, screens, now);
  // How long is a setting (M.ORCH-T5130); 0 turns the watch off, so nothing is stuck.
  const minutes = cliPrefs().stuckMinutes;
  const next = minutes > 0 ? stuckOf(seen, now, minutes * 60_000) : new Set<string>();
  const same = next.size === stuck.size && [...next].every((id) => stuck.has(id));
  stuck = next;
  if (!same) for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** Whether <paramref name="tabId"/> looks stuck, re-rendering when that changes. */
export const useIsStuck = (tabId: string): boolean => useSyncExternalStore(subscribe, () => stuck.has(tabId));
