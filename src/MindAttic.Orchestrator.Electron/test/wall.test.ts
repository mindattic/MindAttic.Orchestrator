// The team wall's tiles, watch list and click route over fixture slices (M.ORCH-T3738). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { routePath } from "../src/shared/deeplink.ts";
import type { TabEntry, TabsSlice } from "../src/renderer/tabs/tabStrip.ts";
import {
  sameList,
  snapshotsById,
  stateText,
  tileLines,
  tileRoute,
  TILE_ROWS,
  wallEntries,
  watchList,
  type WallSlice,
} from "../src/renderer/wall/wall.ts";

const tab = (id: string, kind: TabEntry["kind"], status: TabEntry["status"], node: string | null = null): TabEntry => ({
  id, kind, title: id, status, color: null, order: id, node, provider: "Claude", repo: "MindAttic.Orchestrator",
});

const tabs: TabsSlice = {
  logins: [
    { login: "a@x.com", tabs: [tab("t1", "terminal", "busy"), tab("c1", "chat", "idle")] },
    { login: "b@x.com", tabs: [tab("t2", "terminal", "asking", "LAPTOP"), tab("t3", "terminal", "idle", "LAPTOP")] },
  ],
  pendingMoves: [],
};

const wall: WallSlice = {
  tiles: [
    { tabId: "c1", lines: ["Done.", "Want me to land it?"], asking: true, at: "2026-12-10T00:00:00Z" },
    { tabId: "t1", lines: Array.from({ length: 40 }, (_, i) => `row ${String(i)}`), asking: false, at: "2026-12-10T00:00:00Z" },
  ],
};

void test("every CLI of every login and node, terminal and chat, those that need you first", () => {
  const entries = wallEntries(tabs, snapshotsById(wall));
  assert.deepEqual(entries.map((entry) => entry.tab.id), ["c1", "t2", "t1", "t3"]);
  const [first, , third] = entries;
  assert.ok(first && third);
  assert.equal(stateText(first), "Needs you");
  assert.equal(stateText(third), "Working");
  assert.deepEqual(wallEntries(undefined, new Map()), []);
});

void test("offscreen tiles are unsubscribed: only tiles on screen are watched, none while hidden", () => {
  const entries = wallEntries(tabs, snapshotsById(wall));
  assert.deepEqual(watchList(entries, new Set(["t1", "t3"]), false), ["t1", "t3"]);
  assert.deepEqual(watchList(entries, new Set(["gone"]), false), []);
  assert.deepEqual(watchList(entries, new Set(["t1"]), true), []);
  assert.equal(sameList(["t1", "t3"], ["t3", "t1"]), true);
  assert.equal(sameList(["t1"], ["t1", "t3"]), false);
});

void test("a tile shows the bottom of its text", () => {
  const snapshots = snapshotsById(wall);
  assert.equal(tileLines(snapshots.get("t1")).length, TILE_ROWS);
  assert.equal(tileLines(snapshots.get("t1")).at(-1), "row 39");
  assert.deepEqual(tileLines(undefined), []);
});

void test("a click routes to the tile's tab", () => {
  const [first] = wallEntries(tabs, snapshotsById(wall));
  assert.ok(first);
  assert.deepEqual(tileRoute(first), { kind: "cli", tabId: "c1" });
  assert.equal(routePath(tileRoute(first)), routePath({ kind: "cli", tabId: "c1" }));
});

void test("40 tiles are laid out well within the 50 ms task budget", () => {
  const many: TabsSlice = {
    logins: [{ login: "a@x.com", tabs: Array.from({ length: 40 }, (_, i) => tab(`t${String(i)}`, "terminal", i % 7 ? "busy" : "asking")) }],
    pendingMoves: [],
  };
  const started = performance.now();
  const entries = wallEntries(many, snapshotsById(wall));
  watchList(entries, new Set(entries.map((entry) => entry.tab.id)), false);
  assert.equal(entries.length, 40);
  assert.ok(performance.now() - started < 50);
});
