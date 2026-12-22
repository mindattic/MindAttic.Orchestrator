// The Arrange strip's data (M.ORCH-T5118), apart from its React so it can be tested alone.

import type { GridSize } from "../../shared/arrangePicker";

export { GRID_MAX, type GridSize } from "../../shared/arrangePicker";

/** The CLIs an arrangement places: those whose windows are open first, then the rest, in tree order. */
export function arrangeOrder(tabIds: readonly string[], shown: (tabId: string) => boolean): string[] {
  return [...tabIds.filter(shown), ...tabIds.filter((id) => !shown(id))];
}

/**
 * What a shape will do, as the picker says it: "3 x 2 · 6 CLIs", or "3 x 2 · 5 CLIs" when its last cell stays open
 * (M.ORCH-T5538); "72 of 80 CLIs" when there are more than any shape holds.
 */
export function gridLabel(shape: GridSize, count: number): string {
  const placed = Math.max(0, Math.min(shape.cols * shape.rows, count));
  const clis = count > placed ? `${String(placed)} of ${String(count)}` : String(placed);
  return `${String(shape.cols)} x ${String(shape.rows)} · ${clis} ${count === 1 ? "CLI" : "CLIs"}`;
}

/**
 * The shape a key moves the picker to (M.ORCH-T5537), of <paramref name="shapes"/> narrowest first: Right or Up the next wider,
 * Left or Down the next taller, Home the narrowest, End the widest, staying put past either end; undefined for any other key.
 */
export function gridStep(shapes: readonly GridSize[], selection: GridSize, key: string): GridSize | undefined {
  if (key === "Home") return shapes[0];
  if (key === "End") return shapes.at(-1);
  const step = key === "ArrowRight" || key === "ArrowUp" ? 1 : key === "ArrowLeft" || key === "ArrowDown" ? -1 : 0;
  if (step === 0) return undefined;
  const at = shapes.findIndex((s) => s.cols === selection.cols && s.rows === selection.rows);
  return shapes[at + step] ?? selection;
}
