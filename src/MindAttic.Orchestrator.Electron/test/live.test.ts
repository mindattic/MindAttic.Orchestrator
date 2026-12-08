// Live activity and host stats over fixture slices (M.ORCH-T3739). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  appendHistory,
  bandTone,
  driveFreeText,
  isOverdue,
  nodeLine,
  overdueText,
  ramReadout,
  ramThresholds,
  resourceMessages,
  span,
  type HostStatsSlice,
  type LiveActivityRow,
  type NodeHostStats,
} from "../src/renderer/live/live.ts";

const started = Date.parse("2026-12-08T00:00:00Z");
const row: LiveActivityRow = { sessionId: "s1", repo: "MindAttic.Orchestrator", summary: "Reading the plans", startedUtc: "2026-12-08T00:00:00Z" };

const node: NodeHostStats = {
  machine: "DESKTOP",
  measuredUtc: "2026-12-08T00:00:00Z",
  ageSeconds: 5,
  ramTotal: 64 * 1024 ** 3,
  ramFree: 16 * 1024 ** 3,
  cpuPercent: 23,
  admissionLevel: "ok",
  admissionFits: 3,
  ramUsedPercent: 75,
  ramFreeGb: 16,
  ramTotalGb: 64,
};

const lines = {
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
};

const stats: HostStatsSlice = {
  drives: [{ root: "C:\\", freeGb: 16.454, usedPercent: 88 }],
  ramUsedPercent: 95,
  ramFreeGb: 3.2,
  memory: {
    level: "critical",
    reading: { freeGb: 3.2, commitPercent: 90, commitCounted: true, simulated: false, usedPercent: 95, commitGb: 58, commitLimitGb: 64, handles: 1000 },
    why: "3.2 GB free",
    key: "critical",
    lines,
  },
  allocatePaused: false,
  diskHold: { drive: { root: "D:\\", freeGb: 4.24 }, floorGb: 5, resumeGb: 10 },
  connectedMembers: [],
  nodes: [node],
  daemonRunning: true,
};

void test("a run's length reads as Core's Formatting.Span", () => {
  assert.equal(span(30_000), "now");
  assert.equal(span(16 * 60_000), "16m");
  assert.equal(span(3 * 3_600_000), "3h");
  assert.equal(span(2 * 86_400_000), "2d");
});

void test("a ticket-less session is flagged after 15 minutes", () => {
  assert.equal(isOverdue(row, started + 14 * 60_000), false);
  assert.equal(isOverdue(row, started + 16 * 60_000), true);
  assert.equal(overdueText(row, started + 16 * 60_000), "No ticket after 16m - every request needs one");
});

void test("the bars take the usage bands' tones", () => {
  assert.equal(bandTone(10), "good");
  assert.equal(bandTone(50), "accent");
  assert.equal(bandTone(80), "warn");
  assert.equal(bandTone(null), "good");
});

void test("a drive reads its free space and share", () => {
  assert.equal(driveFreeText({ root: "C:\\", freeGb: 16.454, usedPercent: 88 }), "16.45 GB (12%) free");
  assert.equal(driveFreeText({ root: "C:\\", freeGb: 1, usedPercent: null }), "1.00 GB free");
});

void test("RAM and the messages line follow the memory guard and the disk hold", () => {
  assert.deepEqual(ramReadout(stats), { text: "3.2 GB (5%) Free", tone: "bad" });
  assert.deepEqual(resourceMessages(stats), { warn: "", bad: "RAM critical · Disk full · holding new work (D:\\ 4.2 GB free)" });
  assert.deepEqual(resourceMessages({ ...stats, memory: null, diskHold: null }), { warn: "", bad: "" });
});

void test("the RAM chart marks the guard's lines as used shares of the node's RAM", () => {
  assert.deepEqual(ramThresholds(node, lines), [
    { value: 87.5, label: "Tight", severity: "warn" },
    { value: 93.75, label: "Critical", severity: "bad" },
  ]);
  assert.deepEqual(ramThresholds(node, undefined), [{ value: 67, label: "High", severity: "warn" }]);
});

void test("a node's line names its free RAM, CPU, room and age", () => {
  assert.equal(nodeLine(node), "16.0 of 64.0 GB free · CPU 23% · fits 3 more · 5s ago");
});

void test("history grows only on a new measurement and drops nodes that left", () => {
  const first = appendHistory({}, [node]);
  assert.deepEqual(first.DESKTOP?.ram, [75]);
  assert.equal(appendHistory(first, [node]), first);
  const second = appendHistory(first, [{ ...node, measuredUtc: "2026-12-08T00:00:05Z", ramUsedPercent: 80, cpuPercent: 40 }]);
  assert.deepEqual({ ram: second.DESKTOP?.ram, cpu: second.DESKTOP?.cpu }, { ram: [75, 80], cpu: [23, 40] });
  assert.deepEqual(appendHistory(second, []), {});
});
