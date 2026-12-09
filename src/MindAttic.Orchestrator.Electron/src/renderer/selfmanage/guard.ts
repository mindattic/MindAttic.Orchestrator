import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** Core's guard slice: the memory guard's level, reading, lines, what it holds back and its last actions. */
export type GuardSlice = StateOf<typeof contract, "guard">;
export type GuardLines = GuardSlice["lines"];
export type GuardAction = GuardSlice["actions"][number];
export type GuardLineName = keyof GuardLines;

/** The guard's level as its badge reads it: off, dormant under the start line, no reading yet, or the level in its tone. */
export function levelBadge(guard: Pick<GuardSlice, "enabled" | "dormant" | "level">): {
  readonly label: string;
  readonly kind: "neutral" | "good" | "warn" | "bad";
} {
  if (!guard.enabled) return { label: "off", kind: "neutral" };
  if (guard.dormant) return { label: "dormant", kind: "neutral" };
  if (guard.level === null) return { label: "no reading", kind: "neutral" };
  return { label: guard.level, kind: guard.level === "ok" ? "good" : guard.level === "tight" ? "warn" : "bad" };
}

/** "12.3 GB free · 64% in use · commit 71% (45.1 of 63.5 GB)", or that there is no reading yet. */
export function readingText(reading: GuardSlice["reading"]): string {
  if (!reading) return "No reading yet";
  const commit = `commit ${reading.commitPercent.toFixed(0)}% (${reading.commitGb.toFixed(1)} of ${reading.commitLimitGb.toFixed(1)} GB)`;
  return `${reading.freeGb.toFixed(1)} GB free · ${reading.usedPercent.toFixed(0)}% in use · ${commit}${
    reading.commitCounted ? "" : ", not counted"
  }${reading.simulated ? " · simulated" : ""}`;
}

/** How many more subagents fit, or nothing while there is no reading. */
export function fitsText(fits: number | null): string {
  if (fits === null) return "";
  return fits === 1 ? "1 more subagent fits" : `${String(fits)} more subagents fit`;
}

/** An action's time of day on this machine, or its text as sent when it isn't a time. */
export function actionTime(atUtc: string): string {
  const at = new Date(atUtc);
  return Number.isNaN(at.getTime()) ? atUtc : at.toLocaleTimeString();
}

/** The guard's lines in the order the panel lists them, each with its label and unit. */
export const lineFields: readonly { readonly name: GuardLineName; readonly label: string; readonly unit: string }[] = [
  { name: "startPercent", label: "Start watching at RAM in use", unit: "%" },
  { name: "tightGb", label: "Tight under free RAM", unit: "GB" },
  { name: "criticalGb", label: "Critical under free RAM", unit: "GB" },
  { name: "emergencyGb", label: "Emergency under free RAM", unit: "GB" },
  { name: "perSubagentGb", label: "RAM counted per subagent", unit: "GB" },
  { name: "tightCommitPercent", label: "Tight at commit", unit: "%" },
  { name: "criticalCommitPercent", label: "Critical at commit", unit: "%" },
  { name: "emergencyCommitPercent", label: "Emergency at commit", unit: "%" },
  { name: "resumeMarginGb", label: "Resume margin, free RAM", unit: "GB" },
  { name: "resumeMarginCommit", label: "Resume margin, commit", unit: "%" },
];

export type LineDrafts = Readonly<Partial<Record<GuardLineName, string>>>;

/**
 * Save's `cmd.guard.setThresholds` params: only the lines whose typed value differs from the one held, or the problem that
 * stops it. Core checks each line's range and refuses the lot when one is outside it.
 */
export function thresholdParams(
  lines: GuardLines,
  drafts: LineDrafts,
): { readonly params?: Partial<Record<GuardLineName, number>>; readonly problem?: string } {
  const params: Partial<Record<GuardLineName, number>> = {};
  for (const field of lineFields) {
    const typed = drafts[field.name]?.trim();
    if (typed === undefined) continue;
    const value = Number(typed);
    if (typed === "" || !Number.isFinite(value)) return { problem: `${field.label} must be a number.` };
    if (value !== lines[field.name]) params[field.name] = value;
  }
  return Object.keys(params).length ? { params } : { problem: "No line was changed." };
}

/** What the hold button does: release new work while it's held by hand, else hold it. */
export function holdAction(heldByHand: boolean): { readonly label: string; readonly hold: boolean } {
  return heldByHand ? { label: "Release new work", hold: false } : { label: "Hold new work", hold: true };
}
