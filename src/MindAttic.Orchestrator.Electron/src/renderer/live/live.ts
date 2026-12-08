import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `activity` state: every running session with no ticket attributed (Core's LiveActivityModel). */
export type LiveActivitySlice = StateOf<typeof contract, "activity">;
export type LiveActivityRow = LiveActivitySlice["rows"][number];
/** UiHost's `hostStats` state: this machine's drives, RAM and guards, and every mesh node's RAM and CPU (Core's HostStatsModel). */
export type HostStatsSlice = StateOf<typeof contract, "hostStats">;
export type DriveStat = HostStatsSlice["drives"][number];
export type NodeHostStats = HostStatsSlice["nodes"][number];
export type MemoryLines = NonNullable<HostStatsSlice["memory"]>["lines"];

export type Tone = "good" | "accent" | "warn" | "bad";

const fixed = (value: number, digits: number) => value.toFixed(digits);

/** "now", "4m", "2h", "3d": Core's Formatting.Span. */
export function span(ms: number): string {
  const minutes = ms / 60_000;
  if (minutes < 1) return "now";
  if (minutes < 60) return `${String(Math.floor(minutes))}m`;
  if (minutes < 1440) return `${String(Math.floor(minutes / 60))}h`;
  return `${String(Math.floor(minutes / 1440))}d`;
}

/** How long a session may run with no ticket before its card is flagged: Core's LiveActivityModel.TicketlessFlagAfter. */
export const ticketlessFlagAfterMs = 15 * 60_000;

/** Whether `row` has run past the grace period with no ticket attributed. */
export const isOverdue = (row: LiveActivityRow, nowMs: number): boolean => nowMs - Date.parse(row.startedUtc) >= ticketlessFlagAfterMs;

/** "No ticket after 16m - every request needs one": Core's LiveActivityModel.OverdueText. */
export const overdueText = (row: LiveActivityRow, nowMs: number): string =>
  `No ticket after ${span(nowMs - Date.parse(row.startedUtc))} - every request needs one`;

/** The tone a used share draws in, by Core's LoginCardsModel.BandOf: high (67% up) warns, mid (34% up) is plain, low is good. */
export function bandTone(usedPercent: number | null): Tone {
  if (usedPercent === null) return "good";
  if (usedPercent >= 67) return "warn";
  return usedPercent >= 34 ? "accent" : "good";
}

/** "C:": the drive's own letter. */
export const driveLabel = (drive: DriveStat): string => drive.root.replace(/[\\/]+$/, "");

/** "16.45 GB (12%) free": WPF's DriveStatusViewModel.FreeText. */
export function driveFreeText(drive: DriveStat): string {
  const share = drive.usedPercent === null ? "" : ` (${fixed(Math.min(100, Math.max(0, 100 - drive.usedPercent)), 0)}%)`;
  return `${fixed(drive.freeGb, 2)} GB${share} free`;
}

/** "31.3 GB (5%) Free": Core's HostStatsModel.RamFreeLine. */
export const ramFreeLine = (freeGb: number, freePercent: number): string =>
  `${fixed(Math.max(0, freeGb), 1)} GB (${fixed(Math.min(100, Math.max(0, freePercent)), 0)}%) Free`;

/** This machine's RAM line and the tone the memory guard gives it: muted at ok, warn while tight, bad from critical. */
export function ramReadout(stats: HostStatsSlice): { readonly text: string; readonly tone: "muted" | "warn" | "bad" } {
  const text = stats.ramUsedPercent !== null && stats.ramFreeGb !== null ? ramFreeLine(stats.ramFreeGb, 100 - stats.ramUsedPercent) : "";
  const level = stats.memory?.level ?? "ok";
  return { text, tone: level === "ok" ? "muted" : level === "tight" ? "warn" : "bad" };
}

/** "Disk full · holding new work (D:\ 4.2 GB free)": Core's HostStatsModel.DiskHoldLine. */
export const diskHoldLine = (hold: HostStatsSlice["diskHold"]): string =>
  hold ? `Disk full · holding new work (${hold.drive.root} ${fixed(hold.drive.freeGb, 1)} GB free)` : "";

/** The line under the bars (Core's ResourceWarnMessage and ResourceBadMessage): the guard holding work, then past tight and the disk hold. */
export function resourceMessages(stats: HostStatsSlice): { readonly warn: string; readonly bad: string } {
  const level = stats.memory?.level;
  const warn = level === "tight" ? "Holding new work" : "";
  const bad = [level === "critical" || level === "emergency" ? `RAM ${stats.memory?.key ?? level}` : "", diskHoldLine(stats.diskHold)]
    .filter(Boolean)
    .join(" · ");
  return { warn, bad };
}

/** A node's RAM used share: the slice's, else worked out from its totals. */
export function nodeRamUsed(node: NodeHostStats): number | null {
  if (node.ramUsedPercent !== null) return node.ramUsedPercent;
  return node.ramTotal > 0 ? (100 * (node.ramTotal - node.ramFree)) / node.ramTotal : null;
}

/** The used share at which `freeGb` is left of `totalGb`, or undefined when it is off the chart. */
const usedAt = (freeGb: number, totalGb: number): number | undefined =>
  totalGb > 0 && freeGb > 0 && freeGb < totalGb ? 100 * (1 - freeGb / totalGb) : undefined;

export interface Threshold {
  readonly value: number;
  readonly label: string;
  readonly severity: "warn" | "bad";
}

/** The RAM chart's markers: the memory guard's tight and critical free-RAM lines as used shares of the node's RAM, else the high band. */
export function ramThresholds(node: NodeHostStats, lines: MemoryLines | undefined): readonly Threshold[] {
  const tight = lines && usedAt(lines.tightGb, node.ramTotalGb);
  const critical = lines && usedAt(lines.criticalGb, node.ramTotalGb);
  const marks: Threshold[] = [];
  if (tight !== undefined) marks.push({ value: tight, label: "Tight", severity: "warn" });
  if (critical !== undefined) marks.push({ value: critical, label: "Critical", severity: "bad" });
  return marks.length > 0 ? marks : [{ value: 67, label: "High", severity: "warn" }];
}

/** The CPU chart's marker: the high band. */
export const cpuThresholds: readonly Threshold[] = [{ value: 67, label: "High", severity: "warn" }];

/** "12.4 of 64.0 GB free · CPU 23% · 5s ago": a node's line beside its charts. */
export function nodeLine(node: NodeHostStats): string {
  const parts = [`${fixed(node.ramFreeGb, 1)} of ${fixed(node.ramTotalGb, 1)} GB free`];
  if (node.cpuPercent !== null) parts.push(`CPU ${fixed(node.cpuPercent, 0)}%`);
  if (node.admissionFits !== null) parts.push(`fits ${String(node.admissionFits)} more`);
  parts.push(node.ageSeconds < 60 ? `${String(node.ageSeconds)}s ago` : `${span(node.ageSeconds * 1000)} ago`);
  return parts.join(" · ");
}

/** How many readings each node's charts keep. */
export const historyLength = 60;

export interface NodeTrend {
  readonly measuredUtc: string;
  readonly ram: readonly (number | null)[];
  readonly cpu: readonly (number | null)[];
}

export type NodeHistory = Readonly<Record<string, NodeTrend>>;

/**
 * Adds each node's reading to its history (oldest first, at most historyLength) when it is a new measurement, and drops nodes
 * no longer in the slice; the same history comes back when nothing new was measured.
 */
export function appendHistory(history: NodeHistory, nodes: readonly NodeHostStats[]): NodeHistory {
  const next: Record<string, NodeTrend> = {};
  let changed = Object.keys(history).length !== nodes.length;
  for (const node of nodes) {
    const before = history[node.machine];
    if (before?.measuredUtc === node.measuredUtc) {
      next[node.machine] = before;
      continue;
    }
    changed = true;
    next[node.machine] = {
      measuredUtc: node.measuredUtc,
      ram: [...(before?.ram ?? []), nodeRamUsed(node)].slice(-historyLength),
      cpu: [...(before?.cpu ?? []), node.cpuPercent].slice(-historyLength),
    };
  }
  return changed ? next : history;
}
