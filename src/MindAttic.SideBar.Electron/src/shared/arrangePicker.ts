// The Arrange picker's own layer (M.ORCH-T5216): a small window Main opens over everything, outside the sidebar, at the
// sidebar's Arrange square. It starts as one cell and grows outward toward the pointer, as a rich-text editor's table picker
// does. Its sizes and channels live here, apart from Electron and React, so Main, the page and the tests share them.

import type { SlideSide } from "./slide";

/** A grid size: columns x rows. */
export interface GridSize {
  readonly cols: number;
  readonly rows: number;
}

/** A point or rectangle in screen or page pixels. */
export interface Point {
  readonly x: number;
  readonly y: number;
}
export interface Rect extends Point {
  readonly width: number;
  readonly height: number;
}

/** The largest grid the engine lays out (CliWindows.GridAsked): 12 columns by 6 rows. */
export const GRID_MAX: GridSize = { cols: 12, rows: 6 };

/** The picker window's title, which UI Automation finds it by. */
export const ARRANGE_PICKER_TITLE = "Arrange CLI windows";

/** A cell is 20px on a 24px pitch, so a 24px circle on every cell clears its neighbours (WCAG 2.5.8's spacing exception). */
export const PICKER_CELL = 20;
export const PICKER_PITCH = 24;
/** The panel's padding around the cells; the first cell sits this far in, over the sidebar's Arrange square. */
export const PICKER_PAD = 8;
/** Room for the label under the cells: "12 x 6 · 72 of 80 CLIs" at the small text size. */
export const PICKER_LABEL_WIDTH = 160;
export const PICKER_LABEL_HEIGHT = 22;

/**
 * The shapes the picker offers for <paramref name="count"/> CLIs (M.ORCH-T5537), narrowest first: every grid within
 * <paramref name="cap"/> they fill with exactly one cell each. The last row may be short (5 CLIs: 3 over 2), its open
 * space at the lower right (M.ORCH-T5538); a grid the engine would shrink (CliWindows.FitGrid) isn't one. More CLIs than the
 * cap holds get the shapes for as many as it does. Never empty.
 */
export function gridShapes(count: number, cap: GridSize = GRID_MAX): GridSize[] {
  const placed = Math.max(1, Math.min(Math.trunc(count), cap.cols * cap.rows));
  const shapes: GridSize[] = [];
  for (let cols = 1; cols <= Math.min(cap.cols, placed); cols += 1) {
    const rows = Math.ceil(placed / cols);
    if (rows <= cap.rows && Math.ceil(placed / rows) === cols) shapes.push({ cols, rows });
  }
  return shapes;
}

/** The shape whose last cell is closest to <paramref name="cell"/>; the wider of two as close. */
export function nearestShape(shapes: readonly GridSize[], cell: GridSize): GridSize {
  const distance = (s: GridSize) => (s.cols - cell.cols) ** 2 + (s.rows - cell.rows) ** 2;
  return shapes.reduce((best, s) => {
    const by = distance(s) - distance(best);
    return by < 0 || (by === 0 && s.cols > best.cols) ? s : best;
  });
}

/** The smallest grid holding every one of <paramref name="shapes"/>: the cells the picker ever shows. */
export const shapesHull = (shapes: readonly GridSize[]): GridSize => ({
  cols: Math.max(...shapes.map((s) => s.cols)),
  rows: Math.max(...shapes.map((s) => s.rows)),
});

/** How many CLIs a shape's last row holds when <paramref name="count"/> fill it: all its columns, or fewer. */
export const lastRowOf = (shape: GridSize, count: number): number =>
  Math.max(1, Math.min(shape.cols, count - shape.cols * (shape.rows - 1)));

/** The cells the picker shows: one column and one row past the selection, inviting it to grow, held to the cap. */
export const visibleGrid = (selection: GridSize, cap: GridSize): GridSize => ({
  cols: Math.max(1, Math.min(cap.cols, selection.cols + 1)),
  rows: Math.max(1, Math.min(cap.rows, selection.rows + 1)),
});

/** The picker's panel for a selection, in page pixels: its size, the cells it shows, and where the label sits. */
export interface PickerLayout {
  readonly visible: GridSize;
  readonly width: number;
  readonly height: number;
  /** The label's top-left: under the cells, at the selection's last column, so it follows the pointer. */
  readonly label: Point;
}

/** The panel for a selection; a pointer past it (the nearest shape is short of it) keeps the cells growing with it. */
export function pickerLayout(selection: GridSize, cap: GridSize, pointer: GridSize = selection): PickerLayout {
  const visible = visibleGrid(
    { cols: Math.max(selection.cols, pointer.cols), rows: Math.max(selection.rows, pointer.rows) },
    cap,
  );
  const cellsWidth = visible.cols * PICKER_PITCH - (PICKER_PITCH - PICKER_CELL);
  const cellsHeight = visible.rows * PICKER_PITCH - (PICKER_PITCH - PICKER_CELL);
  const labelLeft = PICKER_PAD + (Math.min(selection.cols, visible.cols) - 1) * PICKER_PITCH;
  return {
    visible,
    width: Math.max(PICKER_PAD * 2 + cellsWidth, labelLeft + PICKER_LABEL_WIDTH + PICKER_PAD),
    height: PICKER_PAD + cellsHeight + 4 + PICKER_LABEL_HEIGHT + PICKER_PAD,
    label: { x: labelLeft, y: PICKER_PAD + cellsHeight + 4 },
  };
}

/**
 * The cell the pointer at a page point is on, as the size from the top-left to it, held to the cap (the picker takes the
 * nearest shape to it), so the pointer past the last cell keeps the cap. Undefined above or left of the first cell, or more than a cell past the cap:
 * a release there cancels.
 */
export function cellAt(point: Point, cap: GridSize): GridSize | undefined {
  const dx = point.x - PICKER_PAD;
  const dy = point.y - PICKER_PAD;
  if (dx < 0 || dy < 0) return undefined;
  const col = Math.floor(dx / PICKER_PITCH);
  const row = Math.floor(dy / PICKER_PITCH);
  if (col > cap.cols || row > cap.rows) return undefined;
  return { cols: Math.min(cap.cols, col + 1), rows: Math.min(cap.rows, row + 1) };
}

/**
 * The cap for a picker whose first cell is at <paramref name="anchor"/> on screen: the largest grid up to
 * <paramref name="max"/> whose panel, at the page's zoom, still fits the work area right of and below it. At least 1 x 1.
 */
export function pickerCap(
  anchor: Point,
  work: Rect,
  zoom: number,
  max: GridSize = GRID_MAX,
  lead = 0,
): GridSize {
  const left = anchor.x - PICKER_PAD * zoom;
  const top = anchor.y - (PICKER_PAD + lead) * zoom;
  const fits = (size: GridSize) => {
    const { width, height } = pickerLayout(size, size);
    return {
      cols: left + width * zoom <= work.x + work.width,
      rows: top + (height + lead) * zoom <= work.y + work.height,
    };
  };
  let cols = max.cols;
  while (cols > 1 && !fits({ cols, rows: 1 }).cols) cols -= 1;
  let rows = max.rows;
  while (rows > 1 && !fits({ cols: 1, rows }).rows) rows -= 1;
  return { cols, rows };
}

/** The gap, in page pixels, between the Arrange square's bottom and the picker's first cell (M.ORCH-T5261). */
export const PICKER_GAP = 4;

/**
 * How far the picker window reaches above its panel (M.ORCH-T5382), in page pixels: the window's transparent area covers the
 * Arrange square, so the panel's first frame sits on the square's rect and a close shrinks back onto it.
 */
export const pickerLead = (square: { readonly height: number }): number =>
  Math.max(0, square.height + PICKER_GAP - PICKER_PAD);

/**
 * Where the picker's first cell goes (M.ORCH-T5261): just below the Arrange square, its left edge on the square's, so the
 * grid spreads down and to the right of the square instead of over it. `content` is the sidebar's content origin on screen;
 * `square` is in page pixels.
 */
export const pickerAnchor = (
  content: Point,
  square: { readonly x: number; readonly y: number; readonly height: number },
  zoom: number,
): Point => ({ x: content.x + square.x * zoom, y: content.y + (square.y + square.height + PICKER_GAP) * zoom });

/**
 * The room the picker may take (M.ORCH-T5261): the work area's height, but the whole screen's width from the sidebar's edge, since
 * a pinned sidebar's strip is cut out of the work area (M.ORCH-T5246) and the picker opens over that strip. On the right
 * (M.ORCH-T5301) that strip is at the right, so the room runs to the screen's right edge (bughunt M.ORCH-T5465: it ended at the
 * work area's, left of the square, and the grid was capped at one column).
 */
export const pickerRoom = (screenBounds: Rect, workArea: Rect, side: SlideSide = "left"): Rect => ({
  x: side === "right" ? workArea.x : screenBounds.x,
  y: workArea.y,
  width: side === "right" ? screenBounds.x + screenBounds.width - workArea.x : workArea.x + workArea.width - screenBounds.x,
  height: workArea.height,
});

/**
 * The picker window's screen bounds for a panel of <paramref name="size"/> page pixels: its first cell over the anchor,
 * scaled by the page's zoom, and held inside the work area. The window reaches <paramref name="lead"/> page pixels above the
 * panel (see pickerLead).
 */
export function pickerBounds(
  anchor: Point,
  size: { readonly width: number; readonly height: number },
  zoom: number,
  work: Rect,
  lead = 0,
): Rect {
  const width = Math.min(work.width, Math.ceil(size.width * zoom));
  const height = Math.min(work.height, Math.ceil((size.height + lead) * zoom));
  const x = Math.round(anchor.x - PICKER_PAD * zoom);
  const y = Math.round(anchor.y - (PICKER_PAD + lead) * zoom);
  return {
    x: Math.max(work.x, Math.min(x, work.x + work.width - width)),
    y: Math.max(work.y, Math.min(y, work.y + work.height - height)),
    width,
    height,
  };
}

/** A screen point as a page point in a window whose content starts at <paramref name="content"/>, at the page's zoom. */
export const pagePoint = (screenPoint: Point, content: Point, zoom: number): Point => ({
  x: (screenPoint.x - content.x) / zoom,
  y: (screenPoint.y - content.y) / zoom,
});

/** What the picker page starts with: how many CLIs it places (the unpinned ones), its cap, and whether a drag opened it. */
export interface PickerParams {
  readonly running: number;
  readonly cap: GridSize;
  readonly dragging: boolean;
}

/** The hash route the picker page loads on. */
export const ARRANGE_PICKER_ROUTE = "/arrange-picker";

/** The picker page's hash route with its params. */
export const pickerRoute = ({ running, cap, dragging }: PickerParams): string =>
  `${ARRANGE_PICKER_ROUTE}?running=${String(running)}&cols=${String(cap.cols)}&rows=${String(cap.rows)}&drag=${dragging ? "1" : "0"}`;

const whole = (raw: string | null, min: number, max: number, fallback: number): number => {
  const n = Number(raw);
  return raw !== null && Number.isInteger(n) ? Math.max(min, Math.min(max, n)) : fallback;
};

/** The params in a page's location hash, or undefined when it isn't the picker's route. */
export function pickerParamsOf(hash: string): PickerParams | undefined {
  const route = hash.startsWith("#") ? hash.slice(1) : hash;
  const [path, query = ""] = route.split("?", 2);
  if (path !== ARRANGE_PICKER_ROUTE) return undefined;
  const q = new URLSearchParams(query);
  return {
    running: whole(q.get("running"), 0, 10_000, 0),
    cap: {
      cols: whole(q.get("cols"), 1, GRID_MAX.cols, GRID_MAX.cols),
      rows: whole(q.get("rows"), 1, GRID_MAX.rows, GRID_MAX.rows),
    },
    dragging: q.get("drag") === "1",
  };
}

/** A grid size from IPC, held to 1..max, or undefined when it isn't one. */
export function gridSizeOf(raw: unknown, max: GridSize = GRID_MAX): GridSize | undefined {
  const o = typeof raw === "object" && raw !== null ? (raw as Record<string, unknown>) : undefined;
  if (typeof o?.cols !== "number" || typeof o.rows !== "number") return undefined;
  if (!Number.isFinite(o.cols) || !Number.isFinite(o.rows)) return undefined;
  return {
    cols: Math.max(1, Math.min(max.cols, Math.trunc(o.cols))),
    rows: Math.max(1, Math.min(max.rows, Math.trunc(o.rows))),
  };
}

/** What the sidebar asks for when it opens the picker: its Arrange square in page pixels, how many CLIs it places, and how. */
export interface PickerOpen {
  readonly anchor: Rect;
  readonly running: number;
  readonly dragging: boolean;
  /** The largest grid whose windows are no smaller than they can go (cmd.cli.room, M.ORCH-T5538). */
  readonly room?: GridSize;
}

/** What Main sends the picker page during a drag that started in the sidebar, which holds the pointer until release. */
export type PickerInput =
  { readonly kind: "point"; readonly x: number; readonly y: number } | { readonly kind: "release" };

/**
 * What Main tells the kept-warm picker page (M.ORCH-T5378): a press opens a session, with the Arrange square's rect in the
 * picker's own page pixels (and how far the window reaches above the panel) so the panel grows out of it; the end of a session closes it back into the square.
 */
export type PickerSession =
  | {
      readonly kind: "open";
      /** New for each session: the page sends it back with its resize and done, so Main drops a late one from an earlier session (M.ORCH-T5384). */
      readonly id: number;
      readonly params: PickerParams;
      readonly from: Rect;
      readonly lead: number;
    }
  | { readonly kind: "close" };

/** How long the panel takes to grow out of the square and back, in ms; Main hides the window once a close has run. */
export const PICKER_ANIMATION_MS = 170;

/** The sidebar opens, releases (the drag let go) and closes (Escape) the picker; Main tells it what was picked. */
export const ARRANGE_OPEN_CHANNEL = "orchestrator:arrange-open";
export const ARRANGE_RELEASE_CHANNEL = "orchestrator:arrange-release";
export const ARRANGE_CLOSE_CHANNEL = "orchestrator:arrange-close";
export const ARRANGE_PICKED_EVENT = "orchestrator:arrange-picked";
/** The picker page asks for its size and says what it picked (null: cancelled); Main sends it the drag's input. */
export const ARRANGE_RESIZE_CHANNEL = "orchestrator:arrange-resize";
export const ARRANGE_DONE_CHANNEL = "orchestrator:arrange-done";
export const ARRANGE_INPUT_EVENT = "orchestrator:arrange-input";
/** The sidebar asks for the picker window ahead of a press; the page says it is listening; Main sends it its sessions. */
export const ARRANGE_WARM_CHANNEL = "orchestrator:arrange-warm";
export const ARRANGE_READY_CHANNEL = "orchestrator:arrange-ready";
export const ARRANGE_SESSION_EVENT = "orchestrator:arrange-session";
