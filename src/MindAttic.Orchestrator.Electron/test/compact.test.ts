// The phone layout's breakpoints, compact toggle, touch keys, say row (M.ORCH-T3728) and status line (M.ORCH-T4124). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  COMPACT_BELOW,
  COMPACT_HYSTERESIS,
  phoneBarRows,
  phoneLayout,
  phoneStatus,
  sayInputs,
  touchKeys,
  touchSequence,
  wantsCompact,
} from "../src/renderer/shell/compact.ts";
import type { HostStatsSlice } from "../src/renderer/live/live.ts";
import { registerShownTerminal, shownTerminal } from "../src/renderer/shell/shownTerminal.ts";

void test("the layout switches at WPF's breakpoints", () => {
  assert.equal(wantsCompact(COMPACT_BELOW - 1, 600, false), true);
  assert.equal(wantsCompact(COMPACT_BELOW, 600, false), false);
  assert.equal(wantsCompact(900, 1600, false), true, "portrait under 1000");
  assert.equal(wantsCompact(1000, 1600, false), false);
  assert.equal(wantsCompact(1400, 900, false), false);
});

void test("leaving the phone layout takes the hysteresis, and a zero size keeps it as it is", () => {
  assert.equal(wantsCompact(COMPACT_BELOW + COMPACT_HYSTERESIS - 1, 600, true), true);
  assert.equal(wantsCompact(COMPACT_BELOW + COMPACT_HYSTERESIS, 600, true), false);
  assert.equal(wantsCompact(0, 0, true), true);
  assert.equal(wantsCompact(0, 0, false), false);
});

void test("Compact layout turns the phone layout on at any width", () => {
  assert.equal(phoneLayout(false, true), true);
  assert.equal(phoneLayout(true, false), true);
  assert.equal(phoneLayout(false, false), false);
});

void test("each touch key sends the bytes its key would", () => {
  assert.deepEqual(
    touchKeys.map((k) => k.name),
    ["esc", "tab", "shift-tab", "up", "down", "left", "right", "ctrl-c", "enter", "voice"],
  );
  assert.ok(touchKeys.every((k) => touchSequence(k.name) !== undefined));
  assert.equal(touchSequence("shift-tab"), "\x1b[Z");
  assert.equal(touchSequence("CTRL-C"), "\x03");
  assert.equal(touchSequence("voice"), "/voice\r");
  assert.equal(touchSequence("f13"), undefined);
});

void test("Send pastes the box and presses Enter; an empty box just Enter", () => {
  assert.deepEqual(sayInputs("  hello  ", false), ["hello", "\r"]);
  assert.deepEqual(sayInputs("a\nb", true), ["\x1b[200~a\rb\x1b[201~", "\r"]);
  assert.deepEqual(sayInputs("   ", true), ["\r"]);
});

void test("the shown terminal is the last one registered until it leaves", () => {
  const first = { input: () => undefined, bracketed: () => false };
  const second = { input: () => undefined, bracketed: () => true };
  const leaveFirst = registerShownTerminal(first);
  const leaveSecond = registerShownTerminal(second);
  leaveFirst();
  assert.equal(shownTerminal(), second);
  leaveSecond();
  assert.equal(shownTerminal(), undefined);
});

void test("the bottom bar holds the CLI rows on Code only and the area tabs everywhere (M.ORCH-T3902)", () => {
  assert.deepEqual(phoneBarRows("code"), { cli: true, areas: true });
  assert.deepEqual(phoneBarRows("tickets"), { cli: false, areas: true });
  assert.deepEqual(phoneBarRows("flow"), { cli: false, areas: true });
  assert.deepEqual(phoneBarRows(undefined), { cli: true, areas: true });
});

const stats: HostStatsSlice = {
  drives: [
    { root: "C:\\", freeGb: 16.454, usedPercent: 88 },
    { root: "D:\\", freeGb: 200, usedPercent: 50 },
  ],
  ramUsedPercent: 95,
  ramFreeGb: 3.2,
  memory: {
    level: "critical",
    reading: { freeGb: 3.2, commitPercent: 90, commitCounted: true, simulated: false, usedPercent: 95, commitGb: 58, commitLimitGb: 64, handles: 1000 },
    why: "3.2 GB free",
    key: "critical",
    lines: {
      tightGb: 8,
      criticalGb: 4,
      emergencyGb: 2,
      perSubagentGb: 1,
      tightCommitPercent: 85,
      criticalCommitPercent: 92,
      emergencyCommitPercent: 97,
      resumeMarginGb: 1,
      resumeMarginCommit: 3,
      startPercent: 80,
    },
  },
  allocatePaused: false,
  diskHold: null,
  connectedMembers: [],
  nodes: [],
  daemonRunning: true,
};

void test("the phone status line says the notices, RAM, the first drive and the repo count, in that order (M.ORCH-T4124)", () => {
  const notices = [
    { text: "Allocate paused", detail: "Paused by the owner", isError: false },
    { text: "Mesh down", detail: "", isError: true },
  ];
  assert.deepEqual(phoneStatus(notices, stats, 42), [
    { text: "Allocate paused", tone: "warn", title: "Paused by the owner" },
    { text: "Mesh down", tone: "bad" },
    { text: "RAM 3.2 GB (5%) Free", tone: "bad", title: "3.2 GB free" },
    { text: "16.45 GB (12%) free", tone: "muted" },
    { text: "42 repos", tone: "muted" },
  ]);
});

void test("the phone status line leaves out what no slice has said yet", () => {
  assert.deepEqual(phoneStatus([], undefined, undefined), []);
  assert.deepEqual(phoneStatus([], undefined, 0), [{ text: "0 repos", tone: "muted" }]);
  assert.deepEqual(phoneStatus([], { ...stats, drives: [], ramUsedPercent: null, ramFreeGb: null }, undefined), []);
});
