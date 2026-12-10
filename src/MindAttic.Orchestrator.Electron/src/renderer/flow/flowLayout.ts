import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `flow.topology` and `flow.metrics` states (Core's FlowTopologyModel and FlowMetricsModel). */
export type FlowTopologySlice = StateOf<typeof contract, "flow.topology">;
export type FlowMetricsSlice = StateOf<typeof contract, "flow.metrics">;
export type FlowNode = FlowTopologySlice["nodes"][number];
export type FlowEdge = FlowTopologySlice["edges"][number];
export type FlowEdgeMetrics = FlowMetricsSlice["edges"][string];

/** UiHost's `flow.health` state (Core's FlowHealthModel, M.ORCH-T4702). */
export type FlowHealthState = StateOf<typeof contract, "flow.health">;

/** One grade of the `flow.health` slice (docs/electron/flow.md section 5), as `FlowHealth.ToWire` writes it; the reason may be left out. */
export type FlowGrade = Pick<FlowHealthState["nodes"][string], "grade"> & Partial<Pick<FlowHealthState["nodes"][string], "reason">>;

/** The parts of the `flow.health` slice the graph colours by: node and edge grades, by id; a missing part or id is drawn neutral. */
export interface FlowHealthSlice {
  readonly nodes?: Readonly<Record<string, FlowGrade | undefined>>;
  readonly edges?: Readonly<Record<string, FlowGrade | undefined>>;
}

/** What colours a box or a line: a health grade's tone, or neutral while no grade is known. */
export type FlowTone = "good" | "warn" | "bad" | "neutral";

/** A grade's tone: healthy good, degraded warn, unhealthy bad, anything else (or none) neutral. */
export function healthTone(grade: FlowGrade | null | undefined): FlowTone {
  switch (grade?.grade) {
    case "healthy":
      return "good";
    case "degraded":
      return "warn";
    case "unhealthy":
      return "bad";
    default:
      return "neutral";
  }
}

/** The graph's sizes in its own pixels: column width and gap, header, box height and gap, the margin round it. */
export const FLOW_COLUMN_MIN = 180;
export const FLOW_COLUMN_GAP = 64;
export const FLOW_HEADER = 32;
export const FLOW_BOX_H = 28;
export const FLOW_BOX_GAP = 10;
export const FLOW_MARGIN = 12;

/** Line widths: the thinnest (an idle or unmeasured edge), the thickest, and the rate (B/s) that reaches it. */
export const FLOW_LINE_MIN = 1;
export const FLOW_LINE_MAX = 8;
export const FLOW_RATE_CAP = 100 * 1024 * 1024;

/** The column of processes with no machine (rendezvous, SQL Server). */
export const SERVICES_COLUMN = "x:";

export interface FlowColumn {
  readonly id: string;
  readonly label: string;
  readonly x: number;
  readonly w: number;
  readonly tone: FlowTone;
}

export interface FlowBox {
  readonly id: string;
  readonly column: string;
  readonly kind: string;
  readonly label: string;
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly h: number;
  readonly tone: FlowTone;
}

export interface FlowLine {
  readonly id: string;
  readonly kind: string;
  readonly from: string;
  readonly to: string;
  /** The SVG path from its source's side to its target's. */
  readonly d: string;
  readonly width: number;
  /** Bytes per second both ways; 0 when the edge has no metrics row. */
  readonly rate: number;
  readonly tone: FlowTone;
  /** Whether it has a metrics row at all; an edge nobody counts is unknown, not idle. */
  readonly measured: boolean;
}

export interface FlowLayout {
  readonly w: number;
  readonly h: number;
  readonly columns: readonly FlowColumn[];
  readonly boxes: readonly FlowBox[];
  readonly lines: readonly FlowLine[];
}

/** The order processes stack in a column, the outermost first; a kind not named goes last. */
const kindOrder = [
  "electron",
  "renderer",
  "uihost",
  "chathost",
  "claude",
  "gateway",
  "daemon",
  "termhost",
  "cli",
  "viewers",
  "rendezvous",
  "sql",
];

const rank = (kind: string) => {
  const at = kindOrder.indexOf(kind);
  return at < 0 ? kindOrder.length : at;
};

const machineLabel = (id: string) => (id.startsWith("m:") ? id.slice(2) : id);

/** A line's width from its rate: log-scaled from FLOW_LINE_MIN at 0 B/s to FLOW_LINE_MAX at FLOW_RATE_CAP and above. */
export function lineWidth(bytesPerSecond: number): number {
  if (!Number.isFinite(bytesPerSecond) || bytesPerSecond <= 0) return FLOW_LINE_MIN;
  const share = Math.min(1, Math.log10(1 + bytesPerSecond) / Math.log10(1 + FLOW_RATE_CAP));
  return FLOW_LINE_MIN + share * (FLOW_LINE_MAX - FLOW_LINE_MIN);
}

/** An edge's rate: bytes per second sent and received. */
export function edgeRate(metrics: FlowEdgeMetrics | undefined): number {
  if (!metrics) return 0;
  return Math.max(0, metrics.bytesSentPerSecond) + Math.max(0, metrics.bytesReceivedPerSecond);
}

/** A rate for a line's tooltip: B/s, KB/s, MB/s or GB/s. */
export function rateText(bytesPerSecond: number): string {
  const units = ["B/s", "KB/s", "MB/s", "GB/s"];
  let value = Math.max(0, bytesPerSecond);
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${unit === 0 ? String(Math.round(value)) : value.toFixed(1)} ${units[unit] ?? ""}`;
}

/**
 * Lays the graph out: a column per machine (sorted by name, the services outside the mesh last), its processes stacked
 * in it as boxes, and a line per edge between the boxes it joins. An edge whose end is a machine (a mesh link) meets that
 * column's header; an edge to a node not drawn is left out. Columns share the width, none narrower than FLOW_COLUMN_MIN.
 */
export function flowLayout(
  topology: FlowTopologySlice | undefined,
  metrics: FlowMetricsSlice | undefined,
  health: FlowHealthSlice | undefined,
  width: number,
): FlowLayout {
  const nodes = topology?.nodes ?? [];
  const nodeTone = (id: string) => healthTone(health?.nodes?.[id]);

  const machines = new Map<string, string>();
  for (const node of nodes) if (node.kind === "machine") machines.set(node.id, node.label || machineLabel(node.id));
  const processes = nodes.filter((node) => node.kind !== "machine");
  for (const node of processes)
    if (node.machine && !machines.has(node.machine)) machines.set(node.machine, machineLabel(node.machine));

  const columnIds = [...machines.keys()].sort((a, b) => (machines.get(a) ?? a).localeCompare(machines.get(b) ?? b));
  if (processes.some((node) => !node.machine)) columnIds.push(SERVICES_COLUMN);
  if (columnIds.length === 0) return { w: Math.max(0, width), h: 0, columns: [], boxes: [], lines: [] };

  const room = width - 2 * FLOW_MARGIN - (columnIds.length - 1) * FLOW_COLUMN_GAP;
  const columnW = Math.max(FLOW_COLUMN_MIN, room / columnIds.length);
  const columns: FlowColumn[] = columnIds.map((id, at) => ({
    id,
    label: id === SERVICES_COLUMN ? "Services" : (machines.get(id) ?? id),
    x: FLOW_MARGIN + at * (columnW + FLOW_COLUMN_GAP),
    w: columnW,
    tone: id === SERVICES_COLUMN ? "neutral" : nodeTone(id),
  }));

  const boxes: FlowBox[] = [];
  let bottom = FLOW_MARGIN + FLOW_HEADER;
  for (const column of columns) {
    const inColumn = processes
      .filter((node) => (node.machine ?? SERVICES_COLUMN) === column.id)
      .sort((a, b) => rank(a.kind) - rank(b.kind) || a.label.localeCompare(b.label) || a.id.localeCompare(b.id));
    let y = FLOW_MARGIN + FLOW_HEADER + FLOW_BOX_GAP;
    for (const node of inColumn) {
      boxes.push({
        id: node.id,
        column: column.id,
        kind: node.kind,
        label: node.label || node.id,
        x: column.x,
        y,
        w: column.w,
        h: FLOW_BOX_H,
        tone: nodeTone(node.id),
      });
      y += FLOW_BOX_H + FLOW_BOX_GAP;
    }
    bottom = Math.max(bottom, y);
  }

  const anchors = new Map<string, { x: number; y: number; w: number; h: number; column: string }>();
  for (const column of columns)
    anchors.set(column.id, { x: column.x, y: FLOW_MARGIN, w: column.w, h: FLOW_HEADER, column: column.id });
  for (const box of boxes) anchors.set(box.id, box);

  const lines: FlowLine[] = [];
  for (const edge of topology?.edges ?? []) {
    const from = anchors.get(edge.from);
    const to = anchors.get(edge.to);
    if (!from || !to || from === to) continue;
    const row = metrics?.edges[edge.id];
    const rate = edgeRate(row);
    lines.push({
      id: edge.id,
      kind: edge.kind,
      from: edge.from,
      to: edge.to,
      d: linePath(from, to),
      width: lineWidth(rate),
      rate,
      tone: healthTone(health?.edges?.[edge.id]),
      measured: row !== undefined,
    });
  }

  return {
    w: Math.max(width, columns.length * columnW + (columns.length - 1) * FLOW_COLUMN_GAP + 2 * FLOW_MARGIN),
    h: bottom + FLOW_MARGIN,
    columns,
    boxes,
    lines,
  };
}

/**
 * A curve between two boxes: from the side of one facing the other to the near side of the other; two boxes in one
 * column are joined by a loop out of their right sides, bowed further the further apart they are.
 */
function linePath(
  from: { x: number; y: number; w: number; h: number; column: string },
  to: { x: number; y: number; w: number; h: number; column: string },
): string {
  const fy = from.y + from.h / 2;
  const ty = to.y + to.h / 2;
  if (from.column === to.column) {
    const x = from.x + from.w;
    const bow = Math.min(FLOW_COLUMN_GAP - 8, 16 + Math.abs(ty - fy) / 4);
    return pathOf([x, fy], [x + bow, fy], [x + bow, ty], [x, ty]);
  }
  const rightward = from.x < to.x;
  const fx = rightward ? from.x + from.w : from.x;
  const tx = rightward ? to.x : to.x + to.w;
  const mid = (fx + tx) / 2;
  return pathOf([fx, fy], [mid, fy], [mid, ty], [tx, ty]);
}

/** A cubic curve from `start` through the controls `a` and `b` to `end`, as SVG path data. */
function pathOf(...points: readonly (readonly [number, number])[]): string {
  const [start, ...rest] = points.map(([x, y]) => `${x.toFixed(1)},${y.toFixed(1)}`);
  return `M${start ?? ""} C${rest.join(" ")}`;
}