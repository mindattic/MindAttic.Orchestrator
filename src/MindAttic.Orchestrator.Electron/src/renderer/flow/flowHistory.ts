import { edgeRate, type FlowMetricsSlice, type FlowTopologySlice } from "./flowLayout";

/** How far back the Flow detail drawer's sparkline reaches (M.ORCH-T3978). */
export const FLOW_HISTORY_MS = 15 * 60 * 1000;

/** One `flow.metrics` sample: its time in ms and its rows by edge id. */
export interface FlowSample {
  readonly at: number;
  readonly edges: FlowMetricsSlice["edges"];
}

/**
 * The `flow.metrics` samples seen since the Flow tab opened, oldest first, none older than the window. No slice keeps
 * history, so it starts empty each time the tab opens.
 */
export type FlowHistory = readonly FlowSample[];

/**
 * The history with a new sample at its end and every sample older than `windowMs` before it dropped. A sample with no
 * time, or one not newer than the last, leaves the history as it is.
 */
export function recordSample(history: FlowHistory, metrics: FlowMetricsSlice | undefined, windowMs = FLOW_HISTORY_MS): FlowHistory {
  const at = metrics?.at ? Date.parse(metrics.at) : Number.NaN;
  if (!metrics || !Number.isFinite(at)) return history;
  const last = history[history.length - 1];
  if (last && at <= last.at) return history;
  const from = at - windowMs;
  return [...history.filter((sample) => sample.at >= from), { at, edges: metrics.edges }];
}

/** What the drawer shows: a process (or machine) node, or an edge, by id. */
export interface FlowSelection {
  readonly kind: "node" | "edge";
  readonly id: string;
}

/** The edge ids a selection covers: the edge itself, or every edge that starts or ends at the node. */
export function selectionEdges(selection: FlowSelection, topology: FlowTopologySlice | undefined): string[] {
  if (selection.kind === "edge") return [selection.id];
  return (topology?.edges ?? []).filter((edge) => edge.from === selection.id || edge.to === selection.id).map((edge) => edge.id);
}

/** A selection's history: per sample its time in Unix seconds, its rate (B/s both ways, null when no edge was counted) and its errors. */
export interface FlowSeries {
  readonly x: number[];
  readonly rates: (number | null)[];
  readonly errors: (number | null)[];
}

/** The summed rate and error count of `edgeIds` in each sample. */
export function selectionSeries(history: FlowHistory, edgeIds: readonly string[]): FlowSeries {
  const x: number[] = [];
  const rates: (number | null)[] = [];
  const errors: (number | null)[] = [];
  for (const sample of history) {
    let rate: number | null = null;
    let errorCount: number | null = null;
    for (const id of edgeIds) {
      const row = sample.edges[id];
      if (!row) continue;
      rate = (rate ?? 0) + edgeRate(row);
      errorCount = (errorCount ?? 0) + Math.max(0, row.errors);
    }
    x.push(sample.at / 1000);
    rates.push(rate);
    errors.push(errorCount);
  }
  return { x, rates, errors };
}

/** The errors counted over the history: the last count less the first; 0 with fewer than two counts. */
export function errorsInWindow(series: FlowSeries): number {
  const counts = series.errors.filter((count): count is number => count !== null);
  const first = counts[0];
  const last = counts[counts.length - 1];
  return first === undefined || last === undefined ? 0 : Math.max(0, last - first);
}
