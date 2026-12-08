import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import { DISCOVER_TIP, REFRESH_TIP } from "../dialogs/openProject";

export type LoginsSlice = StateOf<typeof contract, "logins">;
export type LoginCardEntry = LoginsSlice["logins"][number];
export type UsageWindow = LoginCardEntry["fiveHour"];
export type UsageBand = UsageWindow["band"];
export type LoginChart = StateOf<typeof contract, "charts">["charts"][number];
export type OrgsSlice = StateOf<typeof contract, "orgs">;

/** A bar's tone, as WPF's BandBrush: low (under a third) is good, mid is plain, high (two-thirds up) warns. */
export function bandTone(band: UsageBand): "good" | "accent" | "warn" {
  return band === "high" ? "warn" : band === "mid" ? "accent" : "good";
}

/** A bar's fill, 0 to 100: Core's never-negative used percent, held at the bar's end past it. */
export const barValue = (window: UsageWindow): number => Math.min(100, Math.max(0, window.bar));

/** "2d 3hr 14m", "3hr 14m", "14m": the time left to `resetAt`, as WPF's Countdown, rounded down to the minute; undefined with no reset. */
export function countdown(resetAt: string | null, nowMs: number): string | undefined {
  if (resetAt === null) return undefined;
  const at = Date.parse(resetAt);
  if (Number.isNaN(at)) return undefined;
  const minutes = Math.max(0, Math.floor((at - nowMs) / 60_000));
  const days = Math.floor(minutes / 1440);
  const hours = Math.floor(minutes / 60) % 24;
  const parts: string[] = [];
  if (days > 0) parts.push(`${String(days)}d`);
  if (days > 0 || hours > 0) parts.push(`${String(hours)}hr`);
  parts.push(`${String(minutes % 60)}m`);
  return parts.join(" ");
}

/** A bar's tip: "5-hour: 42% used, resets in 3hr 14m; cutoff 98%". The cutoff is the login's own setting, shown, never changed here. */
export function usageTip(what: string, window: UsageWindow, cutoff: number | undefined, nowMs: number): string {
  const used = window.used === null ? "no reading yet" : `${String(Math.round(window.used))}% used`;
  const left = countdown(window.resetAt, nowMs);
  const reset = left === undefined ? "" : `, resets in ${left}`;
  const limit = cutoff === undefined ? "" : `; cutoff ${String(cutoff)}%`;
  return `${what}: ${used}${reset}${limit}`;
}

const sameEmail = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

/** The login's card in the logins slice. */
export const cardOf = (slice: LoginsSlice | undefined, email: string): LoginCardEntry | undefined =>
  slice?.logins.find((card) => sameEmail(card.email, email));

/** The login's charts (with its own cutoffs) in the charts slice. */
export const chartOf = (charts: readonly LoginChart[] | undefined, email: string): LoginChart | undefined =>
  charts?.find((chart) => sameEmail(chart.email, email));

/** Open Project's tip (OpenProjectMenuItem); a locked login can't open one. */
export const OPEN_PROJECT_TIP = "Open a CLI for a project from the tree, or the General Prompt";

/** Why Change Color and the org switch wait: UiHost answers cmd.login.setColour and cmd.orgs.switch with 2000 until Core runs them. */
export const WPF_ONLY_TIP = "Runs in the WPF dashboard for now: Core doesn't run it yet (M.ORCH-T4044)";

/** One login menu entry: its id, label, whether it runs here and why not. */
export interface LoginMenuEntry {
  readonly id: string;
  readonly label: string;
  readonly enabled: boolean;
  readonly toolTip?: string;
}

/**
 * WPF's login menu (ShowLoginMenu): Open Project, Refresh projects, Discover projects, User Settings and Change Color (Run
 * Launcher was retired in WPF, M.ORCH-T3429). Open Project opens its dialog and User Settings the modal (this login's name and
 * own cutoffs); the rest stay disabled until their Core command exists. Signed out, a login
 * keeps only what WPF keeps for it there, none of these, so each is disabled with why.
 */
export function loginMenuEntries(card: Pick<LoginCardEntry, "signedIn" | "locked"> | undefined): LoginMenuEntry[] {
  const signedIn = card?.signedIn ?? false;
  const locked = card?.locked ?? false;
  const signedOut = "Signed out: sign this login in first";
  return [
    {
      id: "login.openProject",
      label: "Open Project…",
      enabled: signedIn && !locked,
      toolTip: !signedIn ? signedOut : locked ? "Locked: it can't open a CLI until it's unlocked again" : OPEN_PROJECT_TIP,
    },
    { id: "login.refreshProjects", label: "Refresh projects", enabled: false, toolTip: REFRESH_TIP },
    { id: "login.discoverProjects", label: "Discover projects…", enabled: false, toolTip: DISCOVER_TIP },
    {
      id: "login.userSettings",
      label: "User Settings…",
      enabled: signedIn,
      toolTip: signedIn ? "This login's name and its own 5-hour and weekly cutoffs" : signedOut,
    },
    { id: "login.changeColor", label: "Change Color", enabled: false, toolTip: WPF_ONLY_TIP },
  ];
}
