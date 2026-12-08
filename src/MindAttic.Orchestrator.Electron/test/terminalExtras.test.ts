// The terminal page's focus rules and usage strip (M.ORCH-T3730). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { shouldPinFocus, type FocusContext } from "../src/renderer/terminal/focus.ts";
import { chartHeightFor, sampled, toneRuns, usageChartData } from "../src/renderer/terminal/usageChart.ts";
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

const at = (hour: number) => Date.parse(`2026-12-08T0${String(hour)}:00:00Z`) / 1000;

void test("the strip draws the 5-hour window with its own cutoff, else the weekly one", () => {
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
  assert.deepEqual(five.x, [at(0), at(3), at(4), at(5)]);
  assert.equal(five.lines.length, 1);
  assert.deepEqual(five.lines[0]?.data, [null, 20, 30, null]);
  assert.equal(five.cutoffPercent, 98);
  assert.deepEqual(five.thresholds, [{ value: 98, label: "98% cutoff", severity: "warn" }]);
  assert.equal(five.yMax, 100);
  const weekly = usageChartData({ ...chart, fiveHour: null });
  assert.ok(weekly);
  assert.equal(weekly.what, "Weekly");
  assert.equal(weekly.cutoffPercent, 90);
  assert.equal(weekly.thresholds[0]?.value, 90);
  assert.equal(usageChartData({ ...chart, fiveHour: null, weekly: null }), undefined);
  assert.equal(usageChartData(undefined), undefined);
});

void test("a custom cutoff is drawn where the login set it", () => {
  const chart: LoginChart = {
    email: "a@b.c",
    fiveHour: null,
    weekly: series([40]),
    fiveHourCutoffPercent: 95,
    weeklyCutoffPercent: 75,
  };
  assert.deepEqual(usageChartData(chart)?.thresholds, [{ value: 75, label: "75% cutoff", severity: "warn" }]);
});

void test("the window's line splits where its tone changes, each stretch sharing its first point", () => {
  const runs = toneRuns([
    { atUtc: "2026-12-08T00:00:00Z", percent: 0, tone: "good" },
    { atUtc: "2026-12-08T01:00:00Z", percent: 10, tone: "good" },
    { atUtc: "2026-12-08T02:00:00Z", percent: 40, tone: "bad" },
    { atUtc: "2026-12-08T03:00:00Z", percent: 45, tone: "good" },
  ]);
  assert.deepEqual(
    runs.map((run) => [run.tone, run.path.map((p) => p.percent)]),
    [
      ["good", [0, 10]],
      ["bad", [10, 40]],
      ["good", [40, 45]],
    ],
  );
});

void test("a line is sampled straight between its points and null outside it", () => {
  const path = [
    { at: 10, percent: 0 },
    { at: 20, percent: 50 },
  ];
  assert.deepEqual(sampled(path, [0, 10, 15, 20, 30]), [null, 0, 25, 50, null]);
  assert.deepEqual(sampled([], [1, 2]), [null, null]);
});

void test("the pace line, the projection and a target off the cutoff are drawn; a target at the cutoff is the cutoff marker", () => {
  const level = (percent: number, label: string | null) => ({
    path: [
      { atUtc: "2026-12-08T00:00:00Z", percent, tone: null },
      { atUtc: "2026-12-08T05:00:00Z", percent, tone: null },
    ],
    tone: "accent" as const,
    dash: "solid" as const,
    thickness: 1,
    label,
  });
  const pace = {
    path: [
      { atUtc: "2026-12-08T00:00:00Z", percent: 0, tone: null },
      { atUtc: "2026-12-08T05:00:00Z", percent: 98, tone: null },
    ],
    tone: null,
    dash: "dashed" as const,
    thickness: 1.5,
    label: null,
  };
  const chart: LoginChart = {
    email: "a@b.c",
    fiveHour: {
      ...series([60, 30]),
      projection: { atUtc: "2026-12-08T05:00:00Z", percent: 120, tone: "bad", label: "120%" },
      referenceLines: [level(98, null), pace, level(80, "80% target")],
    },
    weekly: null,
    fiveHourCutoffPercent: 98,
    weeklyCutoffPercent: 90,
  };
  const data = usageChartData(chart);
  assert.ok(data);
  assert.deepEqual(
    data.thresholds.map((t) => [t.value, t.label, t.severity]),
    [
      [98, "98% cutoff", "warn"],
      [80, "80% target", "info"],
    ],
  );
  assert.deepEqual(
    data.lines.map((line) => [line.label, line.color]),
    [
      ["Pace", "muted"],
      ["5-hour use", "accent"],
      ["120%", "bad"],
    ],
  );
  assert.deepEqual(data.lines[2]?.data, [null, null, 60, 120]);
  assert.equal(data.caption, "120%");
  assert.equal(data.yMax, 120);
});
