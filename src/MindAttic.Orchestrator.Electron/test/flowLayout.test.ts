// The Flow graph's layout (M.ORCH-T3967). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  FLOW_LINE_MAX,
  FLOW_LINE_MIN,
  FLOW_RATE_CAP,
  SERVICES_COLUMN,
  flowLayout,
  healthTone,
  lineWidth,
  type FlowEdgeMetrics,
  type FlowMetricsSlice,
  type FlowTopologySlice,
} from "../src/renderer/flow/flowLayout.ts";

const topology: FlowTopologySlice = {
  nodes: [
    { id: "m:a", kind: "machine", machine: null, label: "Alpha" },
    { id: "m:b", kind: "machine", machine: null, label: "Beta" },
    { id: "p:a:uihost", kind: "uihost", machine: "m:a", label: "UiHost" },
    { id: "p:a:renderer:1", kind: "renderer", machine: "m:a", label: "Window 1" },
    { id: "p:a:gateway", kind: "gateway", machine: "m:a", label: "Gateway" },
    { id: "p:b:gateway", kind: "gateway", machine: "m:b", label: "Gateway" },
    { id: "p:c:daemon", kind: "daemon", machine: "m:c", label: "Daemon" },
    { id: "x:sql", kind: "sql", machine: null, label: "SQL Server" },
  ],
  edges: [
    { id: "ui:p:a:renderer:1>p:a:uihost", kind: "ui", from: "p:a:renderer:1", to: "p:a:uihost", sub: null, path: null },
    { id: "mesh:a>b", kind: "mesh", from: "p:a:gateway", to: "m:b", sub: null, path: "lan" },
    { id: "sql:p:a:uihost>x:sql", kind: "sql", from: "p:a:uihost", to: "x:sql", sub: null, path: null },
    { id: "bus:p:a:gateway>p:gone", kind: "bus", from: "p:a:gateway", to: "p:gone", sub: null, path: null },
  ],
};

const row = (bytes: number): FlowEdgeMetrics => ({
  bytesSentPerSecond: bytes,
  bytesReceivedPerSecond: 0,
  messagesSentPerSecond: 0,
  messagesReceivedPerSecond: 0,
  queue: null,
  lastActivity: null,
  errors: 0,
  roundTripMs: null,
});

const metrics: FlowMetricsSlice = {
  at: "2026-12-10T00:00:00Z",
  edges: { "ui:p:a:renderer:1>p:a:uihost": row(4096), "mesh:a>b": row(0) },
};

void test("every process sits in its machine's column with no overlap", () => {
  const layout = flowLayout(topology, metrics, undefined, 1200);
  assert.deepEqual(
    layout.columns.map((column) => column.id),
    ["m:a", "m:b", "m:c", SERVICES_COLUMN],
  );
  const nodes = topology.nodes.filter((node) => node.kind !== "machine");
  assert.equal(layout.boxes.length, nodes.length);
  for (const node of nodes) {
    const box = layout.boxes.find((b) => b.id === node.id);
    assert.ok(box, node.id);
    const column = layout.columns.find((c) => c.id === (node.machine ?? SERVICES_COLUMN));
    assert.ok(column);
    assert.equal(box.column, column.id);
    assert.ok(box.x >= column.x && box.x + box.w <= column.x + column.w, node.id);
  }
  for (const a of layout.boxes)
    for (const b of layout.boxes) {
      if (a === b) continue;
      const apart = a.x + a.w <= b.x || b.x + b.w <= a.x || a.y + a.h <= b.y || b.y + b.h <= a.y;
      assert.ok(apart, `${a.id} overlaps ${b.id}`);
    }
  layout.columns.forEach((column, at) => {
    const before = layout.columns[at - 1];
    if (before) assert.ok(column.x >= before.x + before.w);
  });
});

void test("edges become lines; one to a node not drawn is left out", () => {
  const layout = flowLayout(topology, metrics, undefined, 1200);
  assert.deepEqual(
    layout.lines.map((line) => line.id),
    ["ui:p:a:renderer:1>p:a:uihost", "mesh:a>b", "sql:p:a:uihost>x:sql"],
  );
  const sql = layout.lines.find((line) => line.kind === "sql");
  assert.ok(sql);
  assert.equal(sql.measured, false);
  assert.equal(sql.width, FLOW_LINE_MIN);
});

void test("a line's width rises with its rate on a log scale and is capped", () => {
  assert.equal(lineWidth(0), FLOW_LINE_MIN);
  assert.equal(lineWidth(-5), FLOW_LINE_MIN);
  assert.equal(lineWidth(Number.NaN), FLOW_LINE_MIN);
  assert.ok(lineWidth(1024) > lineWidth(10));
  assert.ok(lineWidth(1024 * 1024) > lineWidth(1024));
  assert.equal(lineWidth(FLOW_RATE_CAP), FLOW_LINE_MAX);
  assert.equal(lineWidth(FLOW_RATE_CAP * 100), FLOW_LINE_MAX);
});

void test("a bad edge is drawn in the bad colour; with no health every line is neutral", () => {
  const plain = flowLayout(topology, metrics, undefined, 1200);
  assert.ok(plain.lines.every((line) => line.tone === "neutral"));
  const graded = flowLayout(
    topology,
    metrics,
    { edges: { "mesh:a>b": { grade: "unhealthy", reason: "stalled" } }, nodes: { "p:a:uihost": { grade: "degraded" } } },
    1200,
  );
  assert.equal(graded.lines.find((line) => line.id === "mesh:a>b")?.tone, "bad");
  assert.equal(graded.lines.find((line) => line.kind === "ui")?.tone, "neutral");
  assert.equal(graded.boxes.find((box) => box.id === "p:a:uihost")?.tone, "warn");
  assert.equal(flowLayout(topology, metrics, {}, 1200).lines[0]?.tone, "neutral");
  assert.equal(healthTone({ grade: "healthy" }), "good");
  assert.equal(healthTone(undefined), "neutral");
});

void test("narrow windows keep columns at their minimum and widen the graph", () => {
  const layout = flowLayout(topology, metrics, undefined, 200);
  assert.ok(layout.w > 200);
  assert.equal(flowLayout(undefined, undefined, undefined, 500).columns.length, 0);
});
