import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `plans` state: every saved plan newest first and the Roadmap's done share. */
export type PlansSlice = StateOf<typeof contract, "plans">;
export type PlanRow = PlansSlice["rows"][number];
/** UiHost's `phases` state: every repo's phase on the Roadmap with its epics (Core's PlansModel.PhasesOf). */
export type PhasesSlice = StateOf<typeof contract, "phases">;
export type PhaseRow = PhasesSlice["phases"][number];
export type PhaseEpic = PhaseRow["epics"][number];

/** "42%": a 0-to-1 share as a whole percent. */
export const percent = (fraction: number): string => `${String(Math.round(fraction * 100))}%`;

/** "Roadmap (42%)", or "Roadmap" before the Roadmap is read: Core's PlansModel.RoadmapLabelOf. */
export const roadmapLabel = (fraction: number | null | undefined): string =>
  fraction === null || fraction === undefined ? "Roadmap" : `Roadmap (${percent(fraction)})`;

/** "3/5 checks · 12 open tasks": a phase's line under its milestone. */
export function phaseLine(phase: PhaseRow): string {
  const parts: string[] = [];
  if (phase.checksTotal > 0) parts.push(`${String(phase.checksPassed)}/${String(phase.checksTotal)} checks`);
  parts.push(`${String(phase.openTasks)} open ${phase.openTasks === 1 ? "task" : "tasks"}`);
  return parts.join(" · ");
}

/** The tone a done share draws in: good once done, accent while under way. */
export const doneTone = (fraction: number): "good" | "accent" => (fraction >= 1 ? "good" : "accent");

/** The badge kind a ticket status shows as. */
export function statusKind(status: string): "good" | "info" | "neutral" | "warn" {
  switch (status.toLowerCase()) {
    case "closed":
    case "done":
      return "good";
    case "in-progress":
    case "active":
      return "info";
    case "blocked":
      return "warn";
    default:
      return "neutral";
  }
}
