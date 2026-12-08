import { createElement, type ReactNode } from "react";
import { Spinner, type BadgeKind, type BadgeProps } from "@mindattic/electron-react";

/**
 * What only the Orchestrator draws: the colour of each repo and agent state (WPF's Palette.cs), the mesh node colours
 * (MeshNodeColours.Palette) and the tab-status badges (MainWindow.xaml's TabBusyBadge and its siblings). Everything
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

export interface TabStatusBadgeSpec {
  /** The kit kind it stands nearest to, for its dot and meaning. */
  readonly kind: BadgeKind;
  /** The class orchestrator.css fills the badge with. */
  readonly className: string;
  /** The accessible name. */
  readonly label: string;
  /** What the badge shows: a glyph, or a spinner while the CLI works. */
  readonly content: () => ReactNode;
}

const spinner = (label: string) => () => createElement(Spinner, { size: "xs", label, className: "orch-badge__spinner" });

const tabStatusBadges = new Map<string, TabStatusBadgeSpec>([
  ["busy", { kind: "busy", className: "orch-badge orch-badge--busy", label: "Working", content: spinner("Working") }],
  ["goal", { kind: "busy", className: "orch-badge orch-badge--goal", label: "Working toward a goal", content: spinner("Working toward a goal") }],
  ["asking", { kind: "asking", className: "orch-badge orch-badge--asking", label: "Waiting on you", content: () => "?" }],
  ["idle", { kind: "idle", className: "orch-badge orch-badge--idle", label: "Idle", content: () => "zzz" }],
  ["locked", { kind: "bad", className: "orch-badge orch-badge--locked", label: "Locked", content: () => "\u{1F512}" }],
]);

/** Adds or replaces a tab-status badge; {@link tabStatusBadge} picks it up by name. */
export function registerTabStatusBadge(name: string, spec: TabStatusBadgeSpec): void {
  tabStatusBadges.set(name, spec);
}

/** Every registered tab-status badge name. */
export function tabStatusBadgeNames(): string[] {
  return [...tabStatusBadges.keys()];
}

/** The kit Badge's props for tab status `name`: `<Badge {...tabStatusBadge("busy")} />`. */
export function tabStatusBadge(name: string): BadgeProps {
  const spec = tabStatusBadges.get(name);
  if (!spec) throw new RangeError(`No tab-status badge is registered as "${name}".`);
  return { kind: spec.kind, dot: false, className: spec.className, title: spec.label, "aria-label": spec.label, children: spec.content() };
}
