// The terminal page's focus rules and usage strip (M.ORCH-T3730). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { shouldPinFocus, type FocusContext } from "../src/renderer/terminal/focus.ts";
import { chartHeightFor, usageChartData } from "../src/renderer/terminal/usageChart.ts";
import type { LoginChart } from "../src/renderer/sidebar/loginCards.ts";

const ready: FocusContext = { windowFocused: true, dialogOpen: false, terminalVisible: true, focused: "none" };

void test("the terminal takes back a keyboard that went nowhere, or one on another control", () => {
  assert.equal(shouldPinFocus(ready), true);
  assert.equal(shouldPinFocus({ ...ready, focused: "other" }), true);
  assert.equal(shouldPinFocus(ready, true), true);
});

void test("with onlyIfLost it leaves a control the person tabbed to", () => {
  assert.equal(shouldPinFocus({ ...ready, focused: "other" }, true), false);
});

void test("it never takes the keyboard from a text box, a menu, itself, a dialog, a background window or a hidden page", () => {
  for (const focused of ["text", "popup", "terminal"] as const) {
    assert.equal(shouldPinFocus({ ...ready, focused }), false, focused);
  }
  assert.equal(shouldPinFocus({ ...ready, dialogOpen: true }), false);
  assert.equal(shouldPinFocus({ ...ready, windowFocused: false }), false);
  assert.equal(shouldPinFocus({ ...ready, terminalVisible: false }), false);
});

void test("the usage strip is a share of the frame, floored, capped and never over a quarter", () => {
  assert.equal(chartHeightFor(0), 0);
  assert.equal(chartHeightFor(Number.NaN), 0);
  assert.equal(chartHeightFor(1000), 120);
  assert.equal(chartHeightFor(300), 48);
  assert.equal(chartHeightFor(160), 40);
  assert.equal(chartHeightFor(5000), 220);
});

const series = (percents: readonly number[]) => ({
  startUtc: "2026-12-08T00:00:00Z",
  endUtc: "2026-12-08T05:00:00Z",
  points: percents.map((percent, i) => ({ atUtc: `2026-12-08T0${String(4 - i)}:00:00Z`, percent, tone: null })),
  endLabel: null,
  projection: null,
  referenceLines: null,
});

void test("the strip draws the 5-hour line with its cutoff, else the weekly one", () => {
  const chart: LoginChart = {
    email: "a@b.c",
    fiveHour: series([30, 20]),
    weekly: series([60]),
    fiveHourCutoffPercent: 98,
    weeklyCutoffPercent: 90,
  };
  const five = usageChartData(chart);
  assert.ok(five);
  assert.equal(five.what, "5-hour");
  assert.deepEqual(five.percent, [20, 30]);
  assert.equal(five.cutoffPercent, 98);
  assert.ok((five.x[0] ?? 0) < (five.x[1] ?? 0));
  const weekly = usageChartData({ ...chart, fiveHour: null });
  assert.ok(weekly);
  assert.equal(weekly.what, "Weekly");
  assert.equal(weekly.cutoffPercent, 90);
  assert.equal(usageChartData({ ...chart, fiveHour: null, weekly: null }), undefined);
  assert.equal(usageChartData(undefined), undefined);
});
