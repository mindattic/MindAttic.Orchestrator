import type { LoginChart } from "../sidebar/loginCards";

/**
 * The usage strip's sizing and data, ported from Core's TerminalChartSize (M.ORCH-T1887) and WPF's TerminalUsageChart: a
 * share of the terminal frame's height, floored so a short window still draws a readable line, capped so a tall one
 * keeps its rows for the CLI, and never more than a quarter of a very short frame.
 */
export const CHART_SHARE = 0.12;
export const CHART_MIN_PX = 48;
export const CHART_MAX_SHARE = 0.25;
export const CHART_MAX_PX = 220;

/** The strip's height for a frame `frameHeight` tall; 0 before layout. */
export function chartHeightFor(frameHeight: number): number {
  if (!Number.isFinite(frameHeight) || frameHeight <= 0) return 0;
  const floor = Math.min(CHART_MIN_PX, frameHeight * CHART_MAX_SHARE);
  return Math.min(Math.max(frameHeight * CHART_SHARE, floor), CHART_MAX_PX);
}

export interface UsageChartData {
  /** "5-hour" or "Weekly". */
  readonly what: string;
  /** Unix seconds. */
  readonly x: number[];
  readonly percent: number[];
  readonly cutoffPercent: number;
}

/** The chart WPF draws under a CLI: its login's 5-hour line, or the weekly one where the login has no 5-hour window. */
export function usageChartData(chart: LoginChart | undefined): UsageChartData | undefined {
  if (!chart) return undefined;
  const five = chart.fiveHour;
  const [what, series, cutoffPercent] = five
    ? (["5-hour", five, chart.fiveHourCutoffPercent] as const)
    : (["Weekly", chart.weekly, chart.weeklyCutoffPercent] as const);
  if (!series || series.points.length === 0) return undefined;
  const points = series.points
    .map((point) => ({ at: Date.parse(point.atUtc) / 1000, percent: point.percent }))
    .filter((point) => Number.isFinite(point.at))
    .sort((a, b) => a.at - b.at);
  if (points.length === 0) return undefined;
  return { what, x: points.map((p) => p.at), percent: points.map((p) => p.percent), cutoffPercent };
}
