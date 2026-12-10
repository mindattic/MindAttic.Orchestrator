import { nodeRamUsed, type HostStatsSlice } from "../live/live";
import { chartOf, countdown, type LoginChart, type LoginsSlice, type UsageWindow } from "../sidebar/loginCards";

export type GuardLevel = NonNullable<HostStatsSlice["memory"]>["level"];

/** One machine in the strip: its RAM and CPU used shares (null when unread) and its memory guard level (null when unknown). */
export interface StripNode {
  readonly machine: string;
  readonly ramUsed: number | null;
  readonly cpu: number | null;
  readonly guard: GuardLevel | null;
}

/** One login in the strip: its 5-hour and weekly windows and its own cutoffs, undefined with no charts entry. */
export interface StripLogin {
  readonly email: string;
  readonly name: string;
  readonly color: string | null;
  readonly fiveHour: UsageWindow;
  readonly weekly: UsageWindow;
  /** False when the login has no 5-hour window (its chart says so), as the login card hides that bar. */
  readonly showFiveHour: boolean;
  readonly fiveHourCutoff: number | undefined;
  readonly weeklyCutoff: number | undefined;
}

/**
 * The strip's machines: every mesh node in hostStats with its admission level as its guard level; outside a mesh, this
 * machine alone from the slice's own RAM and memory guard (the slice has no CPU reading for it, so CPU is null).
 */
export function stripNodes(stats: HostStatsSlice | undefined): StripNode[] {
  if (!stats) return [];
  if (stats.nodes.length > 0) {
    return stats.nodes.map((node) => ({ machine: node.machine, ramUsed: nodeRamUsed(node), cpu: node.cpuPercent, guard: node.admissionLevel }));
  }
  if (stats.ramUsedPercent === null && !stats.memory) return [];
  return [{ machine: "This machine", ramUsed: stats.ramUsedPercent, cpu: null, guard: stats.memory?.level ?? null }];
}

/** The strip's logins, in the slice's order, each with its own cutoffs from the charts slice. */
export function stripLogins(logins: LoginsSlice | undefined, charts: readonly LoginChart[] | undefined): StripLogin[] {
  return (logins?.logins ?? []).map((card) => {
    const chart = chartOf(charts, card.email);
    return {
      email: card.email,
      name: card.displayName || card.email,
      color: card.color,
      fiveHour: card.fiveHour,
      weekly: card.weekly,
      showFiveHour: chart?.fiveHour !== null,
      fiveHourCutoff: chart?.fiveHourCutoffPercent,
      weeklyCutoff: chart?.weeklyCutoffPercent,
    };
  });
}

/** "42%", or "—" with no reading. */
export const percentText = (value: number | null): string => (value === null ? "—" : `${value.toFixed(0)}%`);

/** The guard's word ("ok", "tight", ...), or "—" when the node doesn't report one. */
export const guardText = (level: GuardLevel | null): string => level ?? "—";

/** The guard's tone, as the Resources card's RAM line: muted at ok or unknown, warn while tight, bad from critical. */
export function guardTone(level: GuardLevel | null): "muted" | "warn" | "bad" {
  if (level === null || level === "ok") return "muted";
  return level === "tight" ? "warn" : "bad";
}

/** "42% · 3hr 14m · cutoff 98%": a window's used share, the time to its reset and the login's cutoff, "—" for any missing. */
export function windowLine(window: UsageWindow, cutoff: number | undefined, nowMs: number): string {
  const left = countdown(window.resetAt, nowMs) ?? "—";
  const limit = cutoff === undefined ? "—" : `${String(cutoff)}%`;
  return `${percentText(window.used)} · ${left} · cutoff ${limit}`;
}
