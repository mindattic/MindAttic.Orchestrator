import { useSyncExternalStore } from "react";
import { everyPoll } from "../shared/poll";

// How long each CLI has been waiting on you (M.ORCH-T5129). The engine sends only the status, so this window notes when it
// first saw each CLI asking; a CLI that stops asking is forgotten, and starts again from zero the next time. The clock ticks
// at each poll so "asking 3m" moves on. The pure parts are exported for tests.

/** When each waiting CLI started waiting, by tab id (ms since the epoch). */
export type WaitStarts = ReadonlyMap<string, number>;

/** A wait this long or longer reads warm on its row. */
export const WARM_WAIT_MS = 10 * 60_000;

/** <paramref name="before"/> brought up to <paramref name="clis"/>: a CLI still asking keeps its start, a newly asking one
 * starts at <paramref name="now"/>, and any other is dropped. */
export function waitStartsOf(
  before: WaitStarts,
  clis: readonly { readonly tabId: string; readonly status: string | null }[],
  now: number,
): Map<string, number> {
  const next = new Map<string, number>();
  for (const cli of clis) if (cli.status === "asking") next.set(cli.tabId, before.get(cli.tabId) ?? now);
  return next;
}

/** A wait as its row says it: "just now" under a minute, "12m", "1h 5m". */
export function waitLabel(ms: number): string {
  const minutes = Math.floor(Math.max(0, ms) / 60_000);
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${String(minutes)}m`;
  const rest = minutes % 60;
  return rest === 0 ? `${String(Math.floor(minutes / 60))}h` : `${String(Math.floor(minutes / 60))}h ${String(rest)}m`;
}

/** The waiting CLIs' tab ids, the longest wait first. */
export const longestWaitingFirst = (starts: WaitStarts): string[] =>
  [...starts.entries()].sort((a, b) => a[1] - b[1] || a[0].localeCompare(b[0])).map(([tabId]) => tabId);

/**
 * The CLI the next-waiting hotkey brings forward: the longest wait after <paramref name="last"/> (the one it brought last) in
 * longest-first order, starting again at the top; undefined when nothing waits. <paramref name="skip"/> leaves out snoozed ones.
 */
export function nextWaiting(
  starts: WaitStarts,
  last: string | undefined,
  skip: (tabId: string) => boolean = () => false,
): string | undefined {
  const order = longestWaitingFirst(starts).filter((tabId) => !skip(tabId));
  if (order.length === 0) return undefined;
  const at = last === undefined ? -1 : order.indexOf(last);
  return order[(at + 1) % order.length];
}

let starts: WaitStarts = new Map();
// The time the waits shown are measured to: moved on at each tick and each change, so a render reads one steady value.
let clockNow = Date.now();
const listeners = new Set<() => void>();
const tell = () => {
  clockNow = Date.now();
  for (const listener of listeners) listener();
};
let stopTicking: (() => void) | undefined;

/** Notes the statuses now; the tree calls it whenever the sidebar slice changes. */
export function noteStatuses(
  clis: readonly { readonly tabId: string; readonly status: string | null }[],
  now = Date.now(),
): void {
  const next = waitStartsOf(starts, clis, now);
  const same = next.size === starts.size && [...next].every(([id, at]) => starts.get(id) === at);
  starts = next;
  if (!same) tell();
}

/** When each waiting CLI started waiting. */
export const waitStarts = (): WaitStarts => starts;

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  stopTicking ??= everyPoll(tell);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) {
      stopTicking?.();
      stopTicking = undefined;
    }
  };
}

/** How long <paramref name="tabId"/> has waited (ms), or undefined when it isn't waiting; moves on at each poll. */
export function useWaitedMs(tabId: string): number | undefined {
  return useSyncExternalStore(subscribe, () => {
    const start = starts.get(tabId);
    return start === undefined ? undefined : Math.max(0, clockNow - start);
  });
}

/** The time (ms) an "idle 3m" is measured to; moves on at each poll. */
export const usePollClock = (): number => useSyncExternalStore(subscribe, () => clockNow);
