// The Flow tab's open CLIs table (M.ORCH-T3981). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { routePath } from "../src/shared/deeplink.ts";
import { cliRowRoute, cliRows, formatRate, type AssignedSlice, type TabsSlice } from "../src/renderer/flow/cliRows.ts";
import type { FlowMetricsSlice, FlowTopologySlice } from "../src/renderer/flow/flowLayout.ts";

const tab = (id: string, kind: "terminal" | "chat", node: string | null) => ({
  id,
  kind,
  title: `Tab ${id}`,
  status: "busy" as const,
  color: null,
  order: "a",
  node,
  provider: null,
  repo: null,
});

const tabs = {
  logins: [{ login: "a@x.com", tabs: [tab("s1", "terminal", "Beta"), tab("c1", "chat", null)] }],
  pendingMoves: [],
} as TabsSlice;

const topology: FlowTopologySlice = {
  nodes: [
    { id: "m:a", kind: "machine", machine: null, label: "Alpha" },
    { id: "p:a:term:s1", kind: "termhost", machine: "m:a", label: "termhost s1" },
    { id: "p:a:term:s1:cli", kind: "cli", machine: "m:a", label: "cli s1" },
    { id: "p:a:term:s2", kind: "termhost", machine: "m:a", label: "termhost s2" },
  ],
  edges: [{ id: "cli:p:a:term:s1>p:a:term:s1:cli", kind: "cli", from: "p:a:term:s1", to: "p:a:term:s1:cli", sub: null, path: null }],
};

const metrics: FlowMetricsSlice = {
  at: "2026-12-10T12:00:00Z",
  edges: {
    "cli:p:a:term:s1>p:a:term:s1:cli": {
      bytesSentPerSecond: 100,
      bytesReceivedPerSecond: 400,
      messagesSentPerSecond: 1,
      messagesReceivedPerSecond: 2,
      queue: null,
      lastActivity: "2026-12-10T11:59:59Z",
      errors: 0,
      roundTripMs: null,
    },
  },
};

const assigned = {
  people: [],
  logins: [
    {
      login: "a@x.com",
      assigned: [],
      unassigned: [],
      active: [{ id: "M.ORCH-T1", repo: "r", type: "task", summary: "", priority: "", name: null, sessionId: "s1", assignee: null, waiting: null, status: "open" }],
      pending: [],
      closed: [],
      wontDo: [],
    },
  ],
} as AssignedSlice;

void test("rows from fixture slices: terminal tabs first, then TermHosts no tab shows; chats left out", () => {
  const rows = cliRows(tabs, topology, metrics, assigned);
  assert.deepEqual(rows.map((row) => row.tabId), ["s1", "s2"]);
  const [first, second] = rows;
  assert.deepEqual(first, {
    tabId: "s1",
    tab: "Tab s1",
    login: "a@x.com",
    node: "Alpha",
    state: "busy",
    contextPercent: null,
    ticket: "M.ORCH-T1",
    pipe: "p:a:term:s1",
    viewers: null,
    bytesPerSecond: 500,
    lastOutput: "2026-12-10T11:59:59Z",
  });
  assert.ok(second);
  assert.equal(second.login, null);
  assert.equal(second.node, "Alpha");
  assert.equal(second.bytesPerSecond, null);
});

void test("a tab with no topology keeps its own node and shows the rest as unknown", () => {
  const rows = cliRows(tabs, undefined, undefined, undefined);
  assert.equal(rows.length, 1);
  const [only] = rows;
  assert.ok(only);
  assert.equal(only.node, "Beta");
  assert.equal(only.pipe, null);
  assert.equal(only.ticket, null);
});

void test("the click routes to code/cli/{tabId}", () => {
  const [row] = cliRows(tabs, topology, metrics, assigned);
  assert.ok(row);
  assert.equal(routePath(cliRowRoute(row)), "/code/cli/s1");
});

void test("rates read as B/s, KB/s and MB/s", () => {
  assert.equal(formatRate(500), "500 B/s");
  assert.equal(formatRate(2048), "2.0 KB/s");
  assert.equal(formatRate(3 * 1024 * 1024), "3.0 MB/s");
});
