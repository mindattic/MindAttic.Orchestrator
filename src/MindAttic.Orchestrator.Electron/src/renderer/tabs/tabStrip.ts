import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `tabs` state: every login's tabs in order (Core's TabsModel). */
export type TabsSlice = StateOf<typeof contract, "tabs">;
export type LoginTabsEntry = TabsSlice["logins"][number];
export type TabEntry = LoginTabsEntry["tabs"][number];
export type PresenceSlice = StateOf<typeof contract, "presence">;
export type PresenceMark = PresenceSlice["viewers"][string][number];

/**
 * A waiting tab's blink, on TabBlinker's rules: each blink dims the label for TabBlinker.Flash (140 ms), blinks are at least
 * TabBlinker.MinSpacing (320 ms) apart, and each tab starts at its own phase (TabBlinker.PhaseOf) so two never blink in unison.
 */
export const blinkTiming = { flashMs: 140, minSpacingMs: 320, periodMs: 1000 } as const;

/** TabBlinker.PhaseOf: a stable 0..1 from the tab's key (32-bit FNV-1a, mod 1000). */
export function blinkPhase(key: string): number {
  let hash = 2166136261;
  for (let i = 0; i < key.length; i++) hash = Math.imul(hash ^ key.charCodeAt(i), 16777619) >>> 0;
  return (hash % 1000) / 1000;
}

/** A tab blinks while its CLI waits on you. */
export const blinks = (tab: TabEntry): boolean => tab.status === "asking";

/** The login whose strip holds tab `tabId`. */
export function loginOfTab(slice: TabsSlice | undefined, tabId: string): LoginTabsEntry | undefined {
  return slice?.logins.find((entry) => entry.tabs.some((tab) => tab.id === tabId));
}

/** Login `email`'s strip (case ignored). */
export function loginTabs(slice: TabsSlice | undefined, email: string): LoginTabsEntry | undefined {
  const wanted = email.toLowerCase();
  return slice?.logins.find((entry) => entry.login.toLowerCase() === wanted);
}

/** The cmd.tab.rename call for a name typed in the Rename dialog, or undefined when it keeps the name. */
export function renameCall(tab: TabEntry, typed: string | null): { tabId: string; title: string } | undefined {
  if (typed === null) return undefined;
  const title = typed.trim();
  return title === tab.title ? undefined : { tabId: tab.id, title };
}

/** The broadcast banner's line: who else has the CLI on screen, or undefined when nobody does. */
export function watchersLine(viewers: readonly PresenceMark[] | undefined): string | undefined {
  if (!viewers || viewers.length === 0) return undefined;
  const names = viewers.map((viewer) => viewer.name || viewer.machine);
  return `Being watched on ${names.join(", ")}`;
}
