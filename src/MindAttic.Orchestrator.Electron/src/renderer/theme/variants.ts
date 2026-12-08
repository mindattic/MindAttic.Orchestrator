import { registerBadgeVariant, type BadgeVariantSpec } from "@mindattic/electron-react";

/**
 * What only the Orchestrator draws: the colour of each repo and agent state (WPF's Palette.cs), the mesh node colours
 * (MeshNodeColours.Palette) and the tab-status badges (MainWindow.xaml's TabBusyBadge and its siblings), registered
 * as kit Badge kinds. Everything
 * else is the kit's, on its --ma-* tokens. The CSS for each lives in orchestrator.css.
 */

export type TaskState = "working" | "waiting" | "tickets" | "quiet" | "over" | "other";

export interface TaskStateSpec {
  readonly label: string;
  /** The CSS colour, an --orch-task-* variable defined over the theme's --ma-* token. */
  readonly colour: string;
}

export const taskStates: Readonly<Record<TaskState, TaskStateSpec>> = {
  working: { label: "Working", colour: "var(--orch-task-working)" },
  waiting: { label: "Waiting on you", colour: "var(--orch-task-waiting)" },
  tickets: { label: "Open tickets", colour: "var(--orch-task-tickets)" },
  quiet: { label: "Quiet", colour: "var(--orch-task-quiet)" },
  over: { label: "Over a limit", colour: "var(--orch-task-over)" },
  other: { label: "Other", colour: "var(--orch-task-other)" },
};

/** The mesh's default node colours in slot order, as MeshNodeColours.Palette hands them out. */
export const nodeColours: readonly string[] = [
  "#4FC3F7",
  "#FFB74D",
  "#81C784",
  "#F06292",
  "#BA68C8",
  "#FFF176",
  "#4DB6AC",
  "#E57373",
  "#7986CB",
  "#AED581",
  "#FF8A65",
  "#9575CD",
];

/** The CSS colour for palette slot `slot` (wrapping), an --orch-node-* variable. */
export function nodeColour(slot: number): string {
  const count = nodeColours.length;
  return `var(--orch-node-${String((((slot % count) + count) % count) + 1)})`;
}

/** WPF's tab statuses that draw a badge, in the order the variants page shows them. */
export const tabStatusNames = ["busy", "goal", "asking", "idle", "locked"] as const;

export type TabStatus = (typeof tabStatusNames)[number];

/** The kit Badge kind (and TabStrip status) registered for tab status `status`: `<Badge kind={tabStatusKind("busy")} />`. */
export function tabStatusKind(status: TabStatus): `tab-${TabStatus}` {
  return `tab-${status}`;
}

const tabStatusBadges: Readonly<Record<TabStatus, BadgeVariantSpec>> = {
  busy: { className: "orch-badge orch-badge--busy", spinner: true, label: "Working" },
  goal: { className: "orch-badge orch-badge--goal", spinner: true, label: "Working toward a goal" },
  asking: { className: "orch-badge orch-badge--asking", icon: "?", label: "Waiting on you" },
  idle: { className: "orch-badge orch-badge--idle", icon: "zzz", label: "Idle" },
  locked: { className: "orch-badge orch-badge--locked", icon: "\u{1F512}", label: "Locked" },
};

for (const status of tabStatusNames) registerBadgeVariant(tabStatusKind(status), tabStatusBadges[status]);

/** The badge a tab state draws: its own for busy, goal, asking, idle and locked; none for disabled or unknown. */
export function tabStatusOf(state: string | null | undefined): TabStatus | undefined {
  return (tabStatusNames as readonly string[]).includes(state ?? "") ? (state as TabStatus) : undefined;
}

/** The Badge kind a tab state leads with, or undefined for disabled or unknown. */
export function tabBadgeOf(state: string | null | undefined): `tab-${TabStatus}` | undefined {
  const status = tabStatusOf(state);
  return status ? tabStatusKind(status) : undefined;
}
