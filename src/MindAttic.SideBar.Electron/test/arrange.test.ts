// The sidebar's Arrange strip (M.ORCH-T5118, M.ORCH-T5132, M.ORCH-T5216): the table-size picker's maths, its own layer's
// sizes, and which CLIs an arrangement places. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  cellAt,
  GRID_MAX,
  gridShapes,
  gridSizeOf,
  lastRowOf,
  nearestShape,
  pagePoint,
  PICKER_PAD,
  PICKER_PITCH,
  pickerAnchor,
  pickerBounds,
  pickerRoom,
  PICKER_GAP,
  pickerCap,
  pickerLayout,
  pickerParamsOf,
  pickerRoute,
  shapesHull,
  visibleGrid,
} from "../src/shared/arrangePicker.ts";
import { arrangeOrder, gridLabel, gridStep } from "../src/renderer/sidebar/arrange.ts";

void test("CLIs whose windows are open go first, then the rest, each keeping tree order", () => {
  const open = new Set(["c", "a"]);
  assert.deepEqual(
    arrangeOrder(["a", "b", "c", "d"], (id) => open.has(id)),
    ["a", "c", "b", "d"],
  );
});

void test("with nothing open, or everything open, tree order stands", () => {
  assert.deepEqual(
    arrangeOrder(["a", "b"], () => false),
    ["a", "b"],
  );
  assert.deepEqual(
    arrangeOrder(["a", "b"], () => true),
    ["a", "b"],
  );
  assert.deepEqual(
    arrangeOrder([], () => true),
    [],
  );
});

const sizes = (count: number, cap = GRID_MAX) => gridShapes(count, cap).map((s) => `${String(s.cols)}x${String(s.rows)}`);

void test("the picker offers only shapes the CLIs fill with one cell each, a short last row included (M.ORCH-T5537)", () => {
  assert.deepEqual(GRID_MAX, { cols: 12, rows: 6 });
  assert.deepEqual(sizes(1), ["1x1"]);
  assert.deepEqual(sizes(2), ["1x2", "2x1"]);
  assert.deepEqual(sizes(4), ["1x4", "2x2", "4x1"]);
  assert.deepEqual(sizes(5), ["1x5", "2x3", "3x2", "5x1"]);
  assert.deepEqual(sizes(6), ["1x6", "2x3", "3x2", "6x1"]);
  assert.deepEqual(sizes(7), ["2x4", "3x3", "4x2", "7x1"]);
});

void test("no shape has more columns than the screen has room for (M.ORCH-T5538)", () => {
  assert.deepEqual(sizes(11, { cols: 10, rows: 6 }), ["2x6", "3x4", "4x3", "6x2"]);
  assert.deepEqual(sizes(5, { cols: 3, rows: 6 }), ["1x5", "2x3", "3x2"]);
});

void test("every count has a shape, and each one's rows add up to exactly the CLIs placed, within the cap", () => {
  for (const cap of [GRID_MAX, { cols: 5, rows: 3 }, { cols: 1, rows: 1 }])
    for (let count = 1; count <= 80; count += 1) {
      const placed = Math.min(count, cap.cols * cap.rows);
      const shapes = gridShapes(count, cap);
      assert.ok(shapes.length > 0, String(count));
      for (const s of shapes) {
        assert.ok(s.cols <= cap.cols && s.rows <= cap.rows);
        assert.equal(s.cols * (s.rows - 1) + lastRowOf(s, placed), placed);
      }
    }
});

void test("the pointer's cell takes the nearest shape, the wider of two as close", () => {
  const six = gridShapes(6);
  assert.deepEqual(nearestShape(six, { cols: 1, rows: 1 }), { cols: 3, rows: 2 });
  assert.deepEqual(nearestShape(six, { cols: 5, rows: 1 }), { cols: 6, rows: 1 });
  assert.deepEqual(nearestShape(six, { cols: 1, rows: 4 }), { cols: 2, rows: 3 });
  assert.deepEqual(nearestShape(six, { cols: 1, rows: 6 }), { cols: 1, rows: 6 });
  assert.deepEqual(nearestShape(six, { cols: 12, rows: 6 }), { cols: 6, rows: 1 });
  assert.deepEqual(shapesHull(six), { cols: 6, rows: 6 });
});

void test("the cells grow with a pointer past the highlight, so a wider shape can be reached", () => {
  const hull = shapesHull(gridShapes(12));
  assert.deepEqual(pickerLayout({ cols: 6, rows: 2 }, hull, { cols: 8, rows: 1 }).visible, { cols: 9, rows: 3 });
  assert.deepEqual(pickerLayout({ cols: 12, rows: 1 }, hull).visible, { cols: 12, rows: 2 });
});

void test("the picker always shows one column and one row past the highlight, up to its cap", () => {
  assert.deepEqual(visibleGrid({ cols: 1, rows: 1 }, GRID_MAX), { cols: 2, rows: 2 });
  assert.deepEqual(visibleGrid({ cols: 3, rows: 2 }, GRID_MAX), { cols: 4, rows: 3 });
  assert.deepEqual(visibleGrid({ cols: 12, rows: 6 }, GRID_MAX), GRID_MAX);
  assert.deepEqual(visibleGrid({ cols: 4, rows: 2 }, { cols: 4, rows: 6 }), { cols: 4, rows: 3 });
  assert.deepEqual(visibleGrid({ cols: 1, rows: 1 }, { cols: 1, rows: 1 }), { cols: 1, rows: 1 });
});

/** The page point at the centre of the zero-based cell. */
const centre = (col: number, row: number) => ({
  x: PICKER_PAD + col * PICKER_PITCH + PICKER_PITCH / 2 - 2,
  y: PICKER_PAD + row * PICKER_PITCH + PICKER_PITCH / 2 - 2,
});

void test("the pointer reads as the size from the first cell to the one under it", () => {
  assert.deepEqual(cellAt(centre(0, 0), GRID_MAX), { cols: 1, rows: 1 });
  assert.deepEqual(cellAt(centre(2, 1), GRID_MAX), { cols: 3, rows: 2 });
  assert.deepEqual(cellAt(centre(11, 5), GRID_MAX), GRID_MAX);
});

void test("past the cap the pointer keeps the cap for a cell's width, and further out, or above and left, it picks nothing", () => {
  assert.deepEqual(cellAt(centre(12, 2), GRID_MAX), { cols: 12, rows: 3 });
  assert.deepEqual(cellAt(centre(4, 6), GRID_MAX), { cols: 5, rows: 6 });
  assert.equal(cellAt(centre(13, 0), GRID_MAX), undefined);
  assert.equal(cellAt(centre(0, 7), GRID_MAX), undefined);
  assert.equal(cellAt({ x: PICKER_PAD - 1, y: PICKER_PAD + 2 }, GRID_MAX), undefined);
  assert.equal(cellAt({ x: PICKER_PAD + 2, y: PICKER_PAD - 1 }, GRID_MAX), undefined);
  assert.deepEqual(cellAt(centre(2, 2), { cols: 2, rows: 2 }), { cols: 2, rows: 2 });
  assert.equal(cellAt(centre(3, 3), { cols: 2, rows: 2 }), undefined);
});

void test("the panel grows with the grid, and its label sits under the cells at the selection's last column", () => {
  const small = pickerLayout({ cols: 1, rows: 1 }, GRID_MAX);
  const big = pickerLayout({ cols: 3, rows: 2 }, GRID_MAX);
  assert.deepEqual(big.visible, { cols: 4, rows: 3 });
  assert.ok(big.height > small.height);
  assert.ok(big.width >= small.width);
  assert.equal(small.label.x, PICKER_PAD);
  assert.equal(big.label.x, PICKER_PAD + 2 * PICKER_PITCH);
  assert.ok(big.label.y > PICKER_PAD + 2 * PICKER_PITCH, "under the cells");
  assert.ok(big.label.y < big.height);
});

const work = { x: 0, y: 0, width: 1920, height: 1040 };

void test("the cap is the engine's 12 x 6 where the screen has room", () => {
  assert.deepEqual(pickerCap({ x: 100, y: 100 }, work, 1), GRID_MAX);
});

void test("the cap shrinks to what fits the work area right of and below the square, at the page's zoom", () => {
  const cap = pickerCap({ x: 1700, y: 900 }, work, 1);
  assert.ok(cap.cols < 12 && cap.cols >= 1, JSON.stringify(cap));
  assert.ok(cap.rows < 6 && cap.rows >= 1, JSON.stringify(cap));
  const panel = pickerLayout(cap, cap);
  assert.ok(1700 - PICKER_PAD + panel.width <= work.width);
  assert.ok(900 - PICKER_PAD + panel.height <= work.height);
  const zoomed = pickerCap({ x: 1500, y: 100 }, work, 2);
  assert.ok(zoomed.cols < pickerCap({ x: 1500, y: 100 }, work, 1).cols);
  assert.deepEqual(pickerCap({ x: 1915, y: 1035 }, work, 1), { cols: 1, rows: 1 });
});

void test("the window puts its first cell over the square and stays inside the work area", () => {
  assert.deepEqual(pickerBounds({ x: 100, y: 200 }, { width: 150, height: 90 }, 1, work), {
    x: 100 - PICKER_PAD,
    y: 200 - PICKER_PAD,
    width: 150,
    height: 90,
  });
  assert.deepEqual(pickerBounds({ x: 100, y: 200 }, { width: 150, height: 90 }, 1.5, work), {
    x: 100 - PICKER_PAD * 1.5,
    y: 200 - PICKER_PAD * 1.5,
    width: 225,
    height: 135,
  });
  const clamped = pickerBounds({ x: 1900, y: 1030 }, { width: 150, height: 90 }, 1, work);
  assert.deepEqual(clamped, { x: 1770, y: 950, width: 150, height: 90 });
  const offset = pickerBounds({ x: 2, y: 2 }, { width: 150, height: 90 }, 1, { x: 0, y: 0, width: 800, height: 600 });
  assert.equal(offset.x, 0);
  assert.equal(offset.y, 0);
});

void test("a screen point reads as a page point in the picker at its zoom", () => {
  assert.deepEqual(pagePoint({ x: 150, y: 260 }, { x: 100, y: 200 }, 1), { x: 50, y: 60 });
  assert.deepEqual(pagePoint({ x: 150, y: 260 }, { x: 100, y: 200 }, 2), { x: 25, y: 30 });
});

void test("the picker's route carries what it starts with, and only its route is read as one", () => {
  const params = { running: 7, cap: { cols: 9, rows: 4 }, dragging: true };
  assert.deepEqual(pickerParamsOf(`#${pickerRoute(params)}`), params);
  assert.deepEqual(pickerParamsOf(pickerRoute({ ...params, dragging: false })), { ...params, dragging: false });
  assert.equal(pickerParamsOf("#/terminal"), undefined);
  assert.equal(pickerParamsOf(""), undefined);
  assert.deepEqual(pickerParamsOf("#/arrange-picker?running=x&cols=40&rows=0"), {
    running: 0,
    cap: { cols: 12, rows: 1 },
    dragging: false,
  });
});

void test("a pick from the picker page is held to its cap; anything else is no pick", () => {
  assert.deepEqual(gridSizeOf({ cols: 3, rows: 2 }), { cols: 3, rows: 2 });
  assert.deepEqual(gridSizeOf({ cols: 30, rows: 2.7 }, { cols: 8, rows: 6 }), { cols: 8, rows: 2 });
  assert.equal(gridSizeOf(null), undefined);
  assert.equal(gridSizeOf({ cols: "3", rows: 2 }), undefined);
  assert.equal(gridSizeOf({ cols: Number.NaN, rows: 2 }), undefined);
});

void test("the label says the shape and the CLIs it places, and says so when more run than any shape holds", () => {
  assert.equal(gridLabel({ cols: 3, rows: 2 }, 6), "3 x 2 · 6 CLIs");
  assert.equal(gridLabel({ cols: 3, rows: 2 }, 5), "3 x 2 · 5 CLIs");
  assert.equal(gridLabel({ cols: 1, rows: 1 }, 1), "1 x 1 · 1 CLI");
  assert.equal(gridLabel(GRID_MAX, 80), "12 x 6 · 72 of 80 CLIs");
});

void test("arrows step between the shapes, wider or taller, and Home and End jump to the ends", () => {
  const six = gridShapes(6);
  const at = { cols: 3, rows: 2 };
  assert.deepEqual(gridStep(six, at, "ArrowRight"), { cols: 6, rows: 1 });
  assert.deepEqual(gridStep(six, at, "ArrowUp"), { cols: 6, rows: 1 });
  assert.deepEqual(gridStep(six, at, "ArrowLeft"), { cols: 2, rows: 3 });
  assert.deepEqual(gridStep(six, at, "ArrowDown"), { cols: 2, rows: 3 });
  assert.deepEqual(gridStep(six, { cols: 6, rows: 1 }, "ArrowRight"), { cols: 6, rows: 1 });
  assert.deepEqual(gridStep(six, { cols: 1, rows: 6 }, "ArrowLeft"), { cols: 1, rows: 6 });
  assert.deepEqual(gridStep(six, at, "Home"), { cols: 1, rows: 6 });
  assert.deepEqual(gridStep(six, at, "End"), { cols: 6, rows: 1 });
  assert.equal(gridStep(six, at, "a"), undefined);
});

void test("the picker opens just below the Arrange square, its left edge on the square's (M.ORCH-T5261)", () => {
  const square = { x: 40, y: 8, height: 28 };
  assert.deepEqual(pickerAnchor({ x: 0, y: 0 }, square, 1), { x: 40, y: 8 + 28 + PICKER_GAP });
  assert.deepEqual(pickerAnchor({ x: 100, y: 50 }, square, 1.5), { x: 160, y: 50 + (8 + 28 + PICKER_GAP) * 1.5 });
});

void test("a pinned sidebar's strip counts as room: the picker may open over it", () => {
  const screenBounds = { x: 0, y: 0, width: 1920, height: 1080 };
  const workArea = { x: 360, y: 0, width: 1560, height: 1040 };
  assert.deepEqual(pickerRoom(screenBounds, workArea), { x: 0, y: 0, width: 1920, height: 1040 });
});
