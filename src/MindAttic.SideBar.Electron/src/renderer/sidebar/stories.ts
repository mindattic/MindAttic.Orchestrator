import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

// What the sidebar's Stories strip says (M.ORCH-T5591). Pure.

export type StoriesSlice = StateOf<typeof contract, "stories">;
export type StoriesRepoRow = StoriesSlice["repos"][number];

/** `done` of `total` as a whole percent, rounded down so 100 means all of them; 0 without any. */
export const donePercent = (done: number, total: number): number => (total > 0 ? Math.floor((done / total) * 100) : 0);

const count = (n: number): string => n.toLocaleString("en-US");

/** "4,112 of 5,199 done, 4,052 tickets open". */
export const storiesLine = (slice: StoriesSlice): string =>
  `${count(slice.done)} of ${count(slice.total)} done, ${count(slice.openTickets)} tickets open`;

/** The share a repo's row shows: its milestone's, or its stories' when it has no milestone. */
export const repoPercent = (row: StoriesRepoRow): number =>
  row.milestone === null ? donePercent(row.done, row.total) : donePercent(row.milestoneDone, row.milestoneTotal);

/** What a repo's row says under its name: its milestone (with its state unless it's the active one), or that it has none. */
export function milestoneLine(row: StoriesRepoRow): string {
  if (row.milestone === null) return "No milestone";
  return row.milestoneState === "active" ? row.milestone : `${row.milestone} (${row.milestoneState ?? ""})`;
}

/** A repo's row in full, for its tooltip. */
export function repoTip(row: StoriesRepoRow): string {
  return [
    row.repo,
    milestoneLine(row),
    ...(row.milestone === null ? [] : [`Milestone: ${count(row.milestoneDone)} of ${count(row.milestoneTotal)} tickets done`]),
    ...(row.milestones > 1 ? [`${count(row.milestonesReached)} of ${count(row.milestones)} milestones reached`] : []),
    `Stories: ${count(row.done)} of ${count(row.total)} done`,
    `${count(row.openTickets)} tickets open`,
    "Click to open its Roadmap in Tickets",
  ].join("\n");
}

/** The repos nearest their milestone first, then by name. */
export const nearestFirst = (rows: readonly StoriesRepoRow[]): StoriesRepoRow[] =>
  [...rows].sort((a, b) => repoPercent(b) - repoPercent(a) || a.repo.localeCompare(b.repo));
