import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import { colourChoices, type ColourChoice } from "../sidebar/loginCards";

/** UiHost's `tabs` state: every login's tabs in order (Core's TabsModel). */
export type TabsSlice = StateOf<typeof contract, "tabs">;
export type LoginTabsEntry = TabsSlice["logins"][number];
export type TabEntry = LoginTabsEntry["tabs"][number];
export type PresenceSlice = StateOf<typeof contract, "presence">;
export type PresenceMark = PresenceSlice["viewers"][string][number];
/** UiHost's `broadcast` state: what remote viewers see of this machine's CLIs (Core's BroadcastPause). */
export type BroadcastSlice = StateOf<typeof contract, "broadcast">;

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

/** What a CLI tab's Change Color does (PaneColorMenu's tip). */
export const TAB_COLOUR_TIP = "This CLI's own colour: its tab and its Task List rows";

/** A CLI tab's Change Color submenu, as WPF's PaneColorMenu: each swatch, its own checked, then its login's colour again. */
export function tabColourChoices(tab: Pick<TabEntry, "color">): ColourChoice[] {
  return colourChoices(tab.color).map((choice) =>
    choice.colour === null ? { ...choice, label: "Follow its login's colour" } : choice,
  );
}

/** The cmd.tab.setColour call for a choice: the swatch, or no colour to follow the login again. */
export function colourCall(tabId: string, colour: string | null): { tabId: string; colour?: string } {
  return colour ? { tabId, colour } : { tabId };
}

/** The broadcast banner's line: who else has the CLI on screen, or undefined when nobody does. */
export function watchersLine(viewers: readonly PresenceMark[] | undefined): string | undefined {
  if (!viewers || viewers.length === 0) return undefined;
  const names = viewers.map((viewer) => viewer.name || viewer.machine);
  return `Being watched on ${names.join(", ")}`;
}

/** Whether CLI `tabId`'s broadcast is paused, on its own or with every CLI's. */
export function broadcastPaused(broadcast: BroadcastSlice | undefined, tabId: string): boolean {
  if (!broadcast) return false;
  return broadcast.pauseAll || broadcast.paused.includes(tabId.trim().toLowerCase());
}

/** The cmd.broadcast.pause call that pauses (or resumes) CLI `tabId`'s broadcast. */
export function pauseCall(tabId: string, paused: boolean): { readonly sessionId: string; readonly paused: boolean } {
  return { sessionId: tabId, paused };
}
