import { useSyncExternalStore, useMemo } from "react";
import { everyPoll } from "../shared/poll";

// The slide-in sidebar's own preferences about CLIs (M.ORCH-T5129), kept in this window's localStorage: which CLIs are pinned
// to the top of their person, which are snoozed (no notification, no glow, skipped by the next-waiting hotkey) and until when,
// whether CLIs waiting on you sort first, and whether rows are dense. The pure parts are exported for tests.

export const PINNED_KEY = "orch.pinned";
export const SNOOZED_KEY = "orch.snoozed";
export const WAITING_FIRST_KEY = "orch.waitingFirst";
export const DENSE_KEY = "orch.dense";
export const GROUP_BY_KEY = "orch.groupBy";
export const COLOURS_KEY = "orch.cliColours";
export const WARM_MINUTES_KEY = "orch.warmMinutes";
export const ONLY_LOGIN_KEY = "orch.onlyLogin";
export const STUCK_MINUTES_KEY = "orch.stuckMinutes";
export const DRAG_THRESHOLD_KEY = "orch.dragThreshold";

/** The warm-wait choices, in minutes, and the default (M.ORCH-T5130). */
export const WARM_CHOICES: readonly number[] = [5, 10, 15, 30];
export const DEFAULT_WARM_MINUTES = 10;
/** The stuck choices, in minutes (0: the watch is off), and the default (M.ORCH-T5130). */
export const STUCK_CHOICES: readonly number[] = [0, 10, 15, 30, 60];
export const DEFAULT_STUCK_MINUTES = 15;
/** How far, in px, a press on a tree row must move before it drags the row, its range and default (M.ORCH-T5140). */
export const DRAG_THRESHOLD_MIN = 2;
export const DRAG_THRESHOLD_MAX = 30;
export const DEFAULT_DRAG_THRESHOLD = 8;

/** How long Snooze silences a CLI. */
export const SNOOZE_MS = 30 * 60_000;

/** Snoozed CLIs, by tab id: when each snooze ends (ms since the epoch). */
export type Snoozes = Readonly<Record<string, number>>;

export interface CliPrefs {
  readonly pinned: ReadonlySet<string>;
  readonly snoozed: Snoozes;
  readonly waitingFirst: boolean;
  readonly dense: boolean;
  /** This machine's CLIs grouped by repo rather than by person. */
  readonly byRepo: boolean;
  /** Each CLI's colour tag ("#RRGGBB"), by tab id. */
  readonly colours: Readonly<Record<string, string>>;
  /** The one person whose CLIs the tree shows (lower-case email), or null for everyone. */
  readonly onlyLogin: string | null;
  /** From how many minutes a wait reads warm. */
  readonly warmMinutes: number;
  /** After how many minutes of an unchanged screen a busy CLI is marked stuck; 0 turns the watch off. */
  readonly stuckMinutes: number;
  /** How far, in px, a press on a row must move before it drags the row; anything shorter is a click. */
  readonly dragThreshold: number;
}

/** Everything back to how it starts (M.ORCH-T5130's Reset): nothing pinned, snoozed or coloured, the switches off. */
export const DEFAULT_PREFS: CliPrefs = {
  pinned: new Set(),
  snoozed: {},
  waitingFirst: false,
  dense: false,
  byRepo: false,
  colours: {},
  onlyLogin: null,
  warmMinutes: DEFAULT_WARM_MINUTES,
  stuckMinutes: DEFAULT_STUCK_MINUTES,
  dragThreshold: DEFAULT_DRAG_THRESHOLD,
};

/**
 * <paramref name="prefs"/> without the pins, snoozes and colours of CLIs not in <paramref name="keep"/> (M.ORCH-T5130), so
 * preferences of CLIs long gone don't pile up; undefined when nothing would change.
 */
export function prunedPrefs(prefs: CliPrefs, keep: (tabId: string) => boolean): Partial<CliPrefs> | undefined {
  const pinned = new Set([...prefs.pinned].filter(keep));
  const snoozed = Object.fromEntries(Object.entries(prefs.snoozed).filter(([id]) => keep(id)));
  const colours = Object.fromEntries(Object.entries(prefs.colours).filter(([id]) => keep(id)));
  const same =
    pinned.size === prefs.pinned.size &&
    Object.keys(snoozed).length === Object.keys(prefs.snoozed).length &&
    Object.keys(colours).length === Object.keys(prefs.colours).length;
  return same ? undefined : { pinned, snoozed, colours };
}

/** <paramref name="colours"/> with <paramref name="tabId"/>'s tag set to <paramref name="colour"/>, or taken off for null. */
export function withColour(
  colours: Readonly<Record<string, string>>,
  tabId: string,
  colour: string | null,
): Record<string, string> {
  const kept = Object.entries(colours).filter(([id]) => id !== tabId);
  if (colour !== null && /^#[0-9a-f]{6}$/i.test(colour)) kept.push([tabId, colour.toUpperCase()]);
  return Object.fromEntries(kept);
}

/** <paramref name="pinned"/> with <paramref name="tabId"/> pinned if it wasn't, unpinned if it was. */
export function togglePinned(pinned: ReadonlySet<string>, tabId: string): Set<string> {
  const next = new Set(pinned);
  if (next.has(tabId)) next.delete(tabId);
  else next.add(tabId);
  return next;
}

/** Whether <paramref name="tabId"/> is snoozed at <paramref name="now"/>. */
export const isSnoozed = (snoozed: Snoozes, tabId: string, now: number): boolean => (snoozed[tabId] ?? 0) > now;

/** <paramref name="snoozed"/> without the snoozes that have ended, and with <paramref name="tabId"/> snoozed until
 * <paramref name="until"/> (or woken, for none). */
export function withSnooze(snoozed: Snoozes, now: number, tabId?: string, until?: number): Snoozes {
  const kept = Object.entries(snoozed).filter(([id, end]) => end > now && id !== tabId);
  if (tabId !== undefined && until !== undefined && until > now) kept.push([tabId, until]);
  return Object.fromEntries(kept);
}

/**
 * A person's CLIs in the order the tree lists them: pinned first, then (with waiting first on) those waiting on you, then the
 * rest; within each, the order they came in.
 */
export function orderClis<T extends { readonly tabId: string; readonly status: string | null }>(
  clis: readonly T[],
  pinned: ReadonlySet<string>,
  waitingFirst: boolean,
): T[] {
  const rank = (cli: T) => (pinned.has(cli.tabId) ? 0 : waitingFirst && cli.status === "asking" ? 1 : 2);
  return clis
    .map((cli, index) => ({ cli, index }))
    .sort((a, b) => rank(a.cli) - rank(b.cli) || a.index - b.index)
    .map((entry) => entry.cli);
}

/** A stored person (lower-case email); blank or missing is null, everyone. */
function onlyLoginOf(raw: string | null): string | null {
  const email = raw?.trim().toLowerCase() ?? "";
  return email === "" ? null : email;
}

/** A stored number that must be one of <paramref name="choices"/>; anything else is <paramref name="fallback"/>. */
function choiceOf(raw: string | null, choices: readonly number[], fallback: number): number {
  const value = raw === null ? Number.NaN : Number(raw);
  return choices.includes(value) ? value : fallback;
}

/** A stored whole number held to <paramref name="min"/>..<paramref name="max"/>; anything not a number is <paramref name="fallback"/>. */
function rangeOf(raw: string | null, min: number, max: number, fallback: number): number {
  const value = raw === null || raw.trim() === "" ? Number.NaN : Number(raw);
  return Number.isFinite(value) ? Math.min(max, Math.max(min, Math.round(value))) : fallback;
}

/** Stored colour tags: only "#RRGGBB" strings are kept. */
function coloursOf(raw: unknown): Record<string, string> {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw)) return {};
  return Object.fromEntries(
    Object.entries(raw as Record<string, unknown>).filter(
      (entry): entry is [string, string] => typeof entry[1] === "string" && /^#[0-9a-f]{6}$/i.test(entry[1]),
    ),
  );
}

/** Stored preferences, as read from <paramref name="read"/>; anything missing or broken is its default. */
export function prefsOf(read: (key: string) => string | null): CliPrefs {
  const json = (key: string): unknown => {
    try {
      return JSON.parse(read(key) ?? "null") as unknown;
    } catch {
      return null;
    }
  };
  const pinnedRaw = json(PINNED_KEY);
  const snoozedRaw = json(SNOOZED_KEY);
  const snoozed: Record<string, number> = {};
  if (typeof snoozedRaw === "object" && snoozedRaw !== null && !Array.isArray(snoozedRaw))
    for (const [id, end] of Object.entries(snoozedRaw as Record<string, unknown>))
      if (typeof end === "number") snoozed[id] = end;
  return {
    pinned: new Set(Array.isArray(pinnedRaw) ? pinnedRaw.filter((id): id is string => typeof id === "string") : []),
    snoozed,
    waitingFirst: read(WAITING_FIRST_KEY) === "on",
    dense: read(DENSE_KEY) === "on",
    byRepo: read(GROUP_BY_KEY) === "repo",
    colours: coloursOf(json(COLOURS_KEY)),
    onlyLogin: onlyLoginOf(read(ONLY_LOGIN_KEY)),
    warmMinutes: choiceOf(read(WARM_MINUTES_KEY), WARM_CHOICES, DEFAULT_WARM_MINUTES),
    stuckMinutes: choiceOf(read(STUCK_MINUTES_KEY), STUCK_CHOICES, DEFAULT_STUCK_MINUTES),
    dragThreshold: rangeOf(read(DRAG_THRESHOLD_KEY), DRAG_THRESHOLD_MIN, DRAG_THRESHOLD_MAX, DEFAULT_DRAG_THRESHOLD),
  };
}

const storage = (): Storage | undefined => {
  try {
    return globalThis.localStorage;
  } catch {
    return undefined;
  }
};

let current: CliPrefs = prefsOf((key) => storage()?.getItem(key) ?? null);
const listeners = new Set<() => void>();

/** The preferences now. */
export const cliPrefs = (): CliPrefs => current;

/** Stores <paramref name="change"/> and tells every listener. */
export function setCliPrefs(change: Partial<CliPrefs>): void {
  current = { ...current, ...change };
  const store = storage();
  try {
    if (change.pinned) store?.setItem(PINNED_KEY, JSON.stringify([...change.pinned]));
    if (change.snoozed) store?.setItem(SNOOZED_KEY, JSON.stringify(change.snoozed));
    if (change.waitingFirst !== undefined) store?.setItem(WAITING_FIRST_KEY, change.waitingFirst ? "on" : "off");
    if (change.dense !== undefined) store?.setItem(DENSE_KEY, change.dense ? "on" : "off");
    if (change.colours) store?.setItem(COLOURS_KEY, JSON.stringify(change.colours));
    if (change.onlyLogin !== undefined) {
      if (change.onlyLogin === null) store?.removeItem(ONLY_LOGIN_KEY);
      else store?.setItem(ONLY_LOGIN_KEY, change.onlyLogin);
    }
    if (change.warmMinutes !== undefined) store?.setItem(WARM_MINUTES_KEY, String(change.warmMinutes));
    if (change.stuckMinutes !== undefined) store?.setItem(STUCK_MINUTES_KEY, String(change.stuckMinutes));
    if (change.dragThreshold !== undefined) store?.setItem(DRAG_THRESHOLD_KEY, String(change.dragThreshold));
    if (change.byRepo !== undefined) store?.setItem(GROUP_BY_KEY, change.byRepo ? "repo" : "person");
  } catch {
    // A full or blocked store keeps the change for this session only.
  }
  for (const listener of listeners) listener();
}

/** Calls <paramref name="listener"/> whenever the preferences change; the returned function stops it. */
export function onCliPrefs(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** The preferences, re-rendering when they change. */
export const useCliPrefs = (): CliPrefs => useSyncExternalStore(onCliPrefs, cliPrefs);

/**
 * <paramref name="args"/> with the pinned CLIs' tab ids added (M.ORCH-T5144), for the window calls that leave pinned windows
 * where they are; the engine keeps no pins of its own.
 */
export const withPins = <T extends object>(
  args: T,
  pinned: ReadonlySet<string> = current.pinned,
): T & { pinned: string[] } => ({ ...args, pinned: [...pinned] });

/** Pins or unpins a CLI. */
export const togglePin = (tabId: string): void => {
  setCliPrefs({ pinned: togglePinned(current.pinned, tabId) });
};

/** How long a snooze lasts (M.ORCH-T5130): a stretch, or until 8:00 tomorrow. */
export type SnoozeLength = "15m" | "30m" | "1h" | "tomorrow";

/** The snooze lengths the menu offers, in order, with their words. */
export const SNOOZE_LENGTHS: readonly (readonly [SnoozeLength, string])[] = [
  ["15m", "15 minutes"],
  ["30m", "30 minutes"],
  ["1h", "1 hour"],
  ["tomorrow", "Until tomorrow (8:00)"],
];

/** When a snooze of <paramref name="length"/> started at <paramref name="now"/> ends: local 8:00 the next day for tomorrow. */
export function snoozeUntil(length: SnoozeLength, now: number): number {
  if (length === "15m") return now + 15 * 60_000;
  if (length === "1h") return now + 60 * 60_000;
  if (length === "30m") return now + SNOOZE_MS;
  const morning = new Date(now);
  morning.setDate(morning.getDate() + 1);
  morning.setHours(8, 0, 0, 0);
  return morning.getTime();
}

/** Snoozes a CLI for <paramref name="length"/> (30 minutes when none), or wakes it. */
export const snooze = (tabId: string, on: boolean, now = Date.now(), length: SnoozeLength = "30m"): void => {
  setCliPrefs({ snoozed: withSnooze(current.snoozed, now, tabId, on ? snoozeUntil(length, now) : undefined) });
};

// A snooze ends on its own: one shared poll looks again for every row (review fix, M.ORCH-T5129).
const snoozeListeners = new Set<() => void>();
let stopTicking: (() => void) | undefined;
const subscribeSnoozes = (listener: () => void): (() => void) => {
  const stop = onCliPrefs(listener);
  snoozeListeners.add(listener);
  stopTicking ??= everyPoll(() => {
    for (const each of snoozeListeners) each();
  });
  return () => {
    stop();
    snoozeListeners.delete(listener);
    if (snoozeListeners.size === 0) {
      stopTicking?.();
      stopTicking = undefined;
    }
  };
};

/** The CLIs snoozed now, as one stable string for useSyncExternalStore. */
const activeSnoozes = (): string =>
  Object.entries(current.snoozed)
    .filter(([, until]) => until > Date.now())
    .map(([id]) => id)
    .sort()
    .join("\n");

/** The CLIs snoozed now (review fix: the waiting counts leave them out, as the notifications and the hotkey do). */
export function useSnoozedIds(): ReadonlySet<string> {
  const key = useSyncExternalStore(subscribeSnoozes, activeSnoozes);
  return useMemo(() => new Set(key === "" ? [] : key.split("\n")), [key]);
}

/** Whether <paramref name="tabId"/> is snoozed now, re-rendering when that changes. */
export const useIsSnoozed = (tabId: string): boolean =>
  useSyncExternalStore(subscribeSnoozes, () => isSnoozed(current.snoozed, tabId, Date.now()));

/** Shows only <paramref name="email"/>'s CLIs in the tree, or everyone's again with null. */
export const showOnly = (email: string | null): void => {
  setCliPrefs({ onlyLogin: email === null ? null : email.trim().toLowerCase() });
};

/** Sets or takes off a CLI's colour tag. */
export const setCliColour = (tabId: string, colour: string | null): void => {
  setCliPrefs({ colours: withColour(current.colours, tabId, colour) });
};
