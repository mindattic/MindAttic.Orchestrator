// The Flow tab's resource strip over fixture hostStats, logins and charts slices (M.ORCH-T3979). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { HostStatsSlice, NodeHostStats } from "../src/renderer/live/live.ts";
import type { LoginChart, LoginsSlice, UsageWindow } from "../src/renderer/sidebar/loginCards.ts";
import { guardText, guardTone, percentText, stripLogins, stripNodes, windowLine } from "../src/renderer/flow/stripRows.ts";

const gb = 1024 ** 3;
const node = (machine: string, over: Partial<NodeHostStats> = {}): NodeHostStats => ({
  machine,
  measuredUtc: "2026-12-10T12:00:00Z",
  ageSeconds: 2,
  ramTotal: 64 * gb,
  ramFree: 16 * gb,
  cpuPercent: 23,
  admissionLevel: "ok",
  admissionFits: 3,
  ramUsedPercent: null,
  ramFreeGb: 16,
  ramTotalGb: 64,
  ...over,
});

const stats = (nodes: NodeHostStats[], over: Partial<HostStatsSlice> = {}): HostStatsSlice => ({
  drives: [],
  ramUsedPercent: 81,
  ramFreeGb: 6,
  memory: null,
  allocatePaused: false,
  diskHold: null,
  connectedMembers: [],
  nodes,
  daemonRunning: true,
  ...over,
});

const window = (used: number | null, resetAt: string | null): UsageWindow => ({ used, resetAt, bar: Math.max(0, used ?? 0), band: "mid" });
const now = Date.parse("2026-12-10T12:00:00Z");

void test("each mesh node's RAM, CPU and guard level from hostStats", () => {
  const rows = stripNodes(stats([node("ALPHA"), node("BETA", { ramUsedPercent: 90, cpuPercent: null, admissionLevel: "tight" })]));
  assert.deepEqual(rows, [
    { machine: "ALPHA", ramUsed: 75, cpu: 23, guard: "ok" },
    { machine: "BETA", ramUsed: 90, cpu: null, guard: "tight" },
  ]);
});

void test("outside a mesh, this machine alone from the slice's own RAM and guard, CPU unread", () => {
  const memory = { level: "critical" } as NonNullable<HostStatsSlice["memory"]>;
  assert.deepEqual(stripNodes(stats([], { memory })), [{ machine: "This machine", ramUsed: 81, cpu: null, guard: "critical" }]);
  assert.deepEqual(stripNodes(stats([], { ramUsedPercent: null })), []);
  assert.deepEqual(stripNodes(undefined), []);
});

void test("guard tones and words, a dash for what's unread", () => {
  assert.equal(guardTone(null), "muted");
  assert.equal(guardTone("ok"), "muted");
  assert.equal(guardTone("tight"), "warn");
  assert.equal(guardTone("emergency"), "bad");
  assert.equal(guardText(null), "—");
  assert.equal(percentText(null), "—");
  assert.equal(percentText(41.6), "42%");
});

void test("each login's windows with its own cutoffs from charts", () => {
  const logins: LoginsSlice = {
    logins: [
      { email: "A@x.com", displayName: "Ann", color: "#2E7D32", signedIn: true, locked: false, off: false, fiveHour: window(42, null), weekly: window(71, null), billing: null, org: null },
      { email: "b@x.com", displayName: "", color: null, signedIn: true, locked: false, off: false, fiveHour: window(null, null), weekly: window(5, null), billing: null, org: null },
    ],
  };
  const charts: LoginChart[] = [{ email: "a@x.com", fiveHour: null, weekly: null, fiveHourCutoffPercent: 98, weeklyCutoffPercent: 90 }];
  const rows = stripLogins(logins, charts).map((login) => [login.name, login.showFiveHour, login.fiveHourCutoff, login.weeklyCutoff]);
  assert.deepEqual(rows, [
    ["Ann", false, 98, 90],
    ["b@x.com", true, undefined, undefined],
  ]);
  assert.deepEqual(stripLogins(undefined, undefined), []);
});

void test("a window's line: used, countdown to reset and cutoff, counting down as time passes", () => {
  const fiveHour = window(42, "2026-12-10T15:14:30Z");
  assert.equal(windowLine(fiveHour, 98, now), "42% · 3hr 14m · cutoff 98%");
  assert.equal(windowLine(fiveHour, 98, now + 60_000), "42% · 3hr 13m · cutoff 98%");
  assert.equal(windowLine(window(null, null), undefined, now), "— · — · cutoff —");
});
