import type { ChartColor, ChartThreshold, ThresholdSeverity } from "@mindattic/electron-react/rich";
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

type Series = NonNullable<LoginChart["fiveHour"]>;
type Tone = Series["points"][number]["tone"];

/** One drawn line: a stretch of the window's own use in one tone, the pace line, or the dotted way to the reset. */
export interface UsageLine {
  readonly label: string;
  readonly color: ChartColor;
  /** One value per x; null outside the line. */
  readonly data: (number | null)[];
}

export interface UsageChartData {
  /** "5-hour" or "Weekly". */
  readonly what: string;
  /** Unix seconds, ascending: the window's start and end and every point any line passes through. */
  readonly x: number[];
  readonly lines: UsageLine[];
  /** The login's own cutoff, then each level reference line (the target) that isn't at the cutoff. */
  readonly thresholds: ChartThreshold[];
  readonly cutoffPercent: number;
  /** The one label WPF's compact chart draws: where the window is predicted to end, else how it ended or stands. */
  readonly caption: string | undefined;
  readonly yMax: number;
}

interface Point {
  readonly at: number;
  readonly percent: number;
}

const secondsOf = (iso: string): number => Date.parse(iso) / 1000;

function pathOf(points: readonly { readonly atUtc: string; readonly percent: number }[]): Point[] {
  return points
    .map((point) => ({ at: secondsOf(point.atUtc), percent: point.percent }))
    .filter((point) => Number.isFinite(point.at) && Number.isFinite(point.percent))
    .sort((a, b) => a.at - b.at);
}

/** `path` at each of the ascending `xs`, straight between its points, null outside it, so no line breaks on another's x. */
export function sampled(path: readonly Point[], xs: readonly number[]): (number | null)[] {
  const first = path[0];
  const last = path[path.length - 1];
  if (!first || !last) return xs.map(() => null);
  let j = 0;
  return xs.map((x) => {
    if (x < first.at || x > last.at) return null;
    for (let next = path[j + 1]; next && next.at < x && j < path.length - 2; next = path[j + 1]) j++;
    const a = path[j] ?? first;
    const b = path[j + 1] ?? a;
    return b.at === a.at ? a.percent : a.percent + ((b.percent - a.percent) * (x - a.at)) / (b.at - a.at);
  });
}

const toneColor = (tone: Tone, none: ChartColor): ChartColor => tone ?? none;
const toneSeverity = (tone: Tone): ThresholdSeverity => (tone === null || tone === "accent" ? "info" : tone);

/**
 * The window's own line split where its tone changes, as WPF's MaLineChart colours each stretch by the point it ends at
 * (Bad above the pace, Good below); a stretch shares its first point with the one before, so the line stays whole.
 */
export function toneRuns(points: Series["points"]): { tone: Tone; path: Point[] }[] {
  const sorted = points
    .map((point) => ({ tone: point.tone, at: secondsOf(point.atUtc), percent: point.percent }))
    .filter((point) => Number.isFinite(point.at))
    .sort((a, b) => a.at - b.at);
  const runs: { tone: Tone; path: Point[] }[] = [];
  let previous: (typeof sorted)[number] | undefined;
  for (const point of sorted) {
    const here = { at: point.at, percent: point.percent };
    const run = runs[runs.length - 1];
    if (!previous) {
      if (sorted.length === 1) runs.push({ tone: point.tone, path: [here] });
    } else if (run?.tone === point.tone) run.path.push(here);
    else runs.push({ tone: point.tone, path: [{ at: previous.at, percent: previous.percent }, here] });
    previous = point;
  }
  return runs;
}

/** The value a level line sits at, or undefined for a line that moves (the pace curve). */
function levelOf(path: readonly Point[]): number | undefined {
  const first = path[0];
  return first && path.length > 1 && path.every((point) => point.percent === first.percent) ? first.percent : undefined;
}

/**
 * The chart WPF draws under a CLI (TerminalUsageChart, Core's LoginCharts in compact form): its login's 5-hour window, or
 * the weekly one where the login has no 5-hour window, over the window's whole span. The window's use in its pace tones,
 * the pace line, the dotted projection to the reset in its landing tone, and the login's own cutoff as a marker (never
 * changed here: it is the login's setting), with any target line that isn't at the cutoff as a second one.
 */
export function usageChartData(chart: LoginChart | undefined): UsageChartData | undefined {
  if (!chart) return undefined;
  const five = chart.fiveHour;
  const [what, series, cutoffPercent] = five
    ? (["5-hour", five, chart.fiveHourCutoffPercent] as const)
    : (["Weekly", chart.weekly, chart.weeklyCutoffPercent] as const);
  if (!series) return undefined;

  const runs = toneRuns(series.points);
  const own = pathOf(series.points);
  const thresholds: ChartThreshold[] = [
    { value: cutoffPercent, label: `${String(cutoffPercent)}% cutoff`, severity: "warn" },
  ];
  const curves: { label: string; color: ChartColor; path: Point[] }[] = [];
  for (const line of series.referenceLines ?? []) {
    const path = pathOf(line.path);
    const value = levelOf(path);
    if (value !== undefined) {
      if (Math.abs(value - cutoffPercent) >= 0.5)
        thresholds.push({
          value,
          label: line.label ?? `${String(Math.round(value))}% target`,
          severity: toneSeverity(line.tone),
        });
    } else if (path.length > 0)
      curves.push({ label: line.label ?? "Pace", color: toneColor(line.tone, "muted"), path });
  }
  const projection = series.projection;
  const lastOwn = own[own.length - 1];
  const projectionPath =
    projection && lastOwn
      ? [lastOwn, { at: secondsOf(projection.atUtc), percent: projection.percent }].filter((p) => Number.isFinite(p.at))
      : [];
  if (own.length === 0 && (series.referenceLines ?? []).length === 0) return undefined;

  const xs = new Set<number>([secondsOf(series.startUtc), secondsOf(series.endUtc)]);
  for (const path of [own, ...curves.map((curve) => curve.path), projectionPath])
    for (const point of path) xs.add(point.at);
  const x = [...xs].filter(Number.isFinite).sort((a, b) => a - b);

  const lines: UsageLine[] = [
    ...curves.map((curve) => ({ label: curve.label, color: curve.color, data: sampled(curve.path, x) })),
    ...runs.map((run) => ({ label: `${what} use`, color: toneColor(run.tone, "accent"), data: sampled(run.path, x) })),
  ];
  if (projection && projectionPath.length === 2)
    lines.push({
      label: projection.label ?? "Projected",
      color: toneColor(projection.tone, "accent"),
      data: sampled(projectionPath, x),
    });

  const top = Math.max(100, ...lines.flatMap((line) => line.data.filter((v): v is number => v !== null)));
  return {
    what,
    x,
    lines,
    thresholds,
    cutoffPercent,
    caption: projection?.label ?? series.endLabel ?? undefined,
    yMax: Math.ceil(top),
  };
}
