// The hierarchy map's layout (M.ORCH-T3917). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  mapLayout,
  mapTone,
  mapWeights,
  parseTicketView,
  requiresArrows,
  squarify,
  zoomRoots,
  zoomTrail,
  type MapBox,
  type MapRect,
} from "../src/renderer/tickets/mapLayout.ts";
import { ticketNodes, type TicketTreeNode, type TicketTreeSlice } from "../src/renderer/tickets/ticketNodes.ts";

const node = (
  id: string,
  parentId: string | null,
  level: string,
  over: Partial<TicketTreeNode> = {},
): TicketTreeNode => ({
  id,
  repo: "Repo.A",
  parentId,
  title: `Title ${id}`,
  level,
  status: "open",
  approval: "approved",
  priority: 0,
  estimate: null,
  blocked: false,
  blockedBy: [],
  leaves: 1,
  leavesDone: 0,
  progress: 0,
  childCount: 0,
  expandable: false,
  working: null,
  ...over,
});

const slice: TicketTreeSlice = {
  repos: [
    { repo: "Repo.A", open: 6, leaves: 4, leavesDone: 1, progress: 0.25, roots: 2 },
    { repo: "Repo.B", open: 1, leaves: 3, leavesDone: 0, progress: 0, roots: 0 },
  ],
  nodes: [
    node("A-T1", null, "epic", { childCount: 2, expandable: true, leaves: 3 }),
    node("A-T2", "A-T1", "feature", { childCount: 2, expandable: true, leaves: 2 }),
    node("A-T3", "A-T2", "task", { estimate: 30000 }),
    node("A-T4", "A-T2", "task", { blocked: true, blockedBy: ["A-T5", "X-T1"], estimate: 90000 }),
    node("A-T5", "A-T1", "task", { status: "closed", leavesDone: 1 }),
    node("A-T6", null, "epic", { childCount: 3, expandable: true, leaves: 3 }),
  ],
  expanded: { "": ["Repo.A", "A-T1", "A-T2"] },
};

const roots = ticketNodes(slice);
const area: MapRect = { x: 0, y: 0, w: 800, h: 500 };
const EPS = 1e-6;

const inside = (child: MapRect, parent: MapRect) =>
  child.x >= parent.x - EPS &&
  child.y >= parent.y - EPS &&
  child.x + child.w <= parent.x + parent.w + EPS &&
  child.y + child.h <= parent.y + parent.h + EPS;

const overlap = (a: MapRect, b: MapRect) =>
  Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x) > EPS &&
  Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y) > EPS;

void test("squarify fills the rect with no overlap, each share its weight's", () => {
  const weights = [6, 6, 4, 3, 2, 2, 1];
  const rects = squarify(weights, area);
  const total = weights.reduce((a, b) => a + b, 0);
  rects.forEach((rect, i) => {
    assert.ok(inside(rect, area), `rect ${String(i)} inside`);
    assert.ok(
      Math.abs(rect.w * rect.h - ((weights[i] ?? 0) / total) * area.w * area.h) < 1e-3,
      `rect ${String(i)} area`,
    );
    rects.slice(i + 1).forEach((other) => {
      assert.ok(!overlap(rect, other));
    });
  });
});

void test("children are laid out inside their parent and siblings never overlap", () => {
  const boxes = mapLayout(roots, area);
  const byKey = new Map(boxes.map((box) => [box.key, box]));
  assert.deepEqual(boxes.map((box) => box.key).sort(), [
    "r|Repo.A",
    "r|Repo.B",
    "t|A-T1",
    "t|A-T2",
    "t|A-T3",
    "t|A-T4",
    "t|A-T5",
    "t|A-T6",
  ]);
  for (const box of boxes) {
    if (box.parentKey === null) {
      assert.ok(inside(box, area));
      continue;
    }
    const parent = byKey.get(box.parentKey);
    assert.ok(parent, `${box.key}'s parent drawn`);
    assert.ok(inside(box, parent), `${box.key} inside ${parent.key}`);
    assert.equal(box.depth, parent.depth + 1);
  }
  const siblings = new Map<string | null, MapBox[]>();
  for (const box of boxes) siblings.set(box.parentKey, [...(siblings.get(box.parentKey) ?? []), box]);
  for (const group of siblings.values())
    group.forEach((a, i) => {
      group.slice(i + 1).forEach((b) => {
        assert.ok(!overlap(a, b), `${a.key} and ${b.key}`);
      });
    });
});

void test("weights come from the loaded children, else the leaves or the estimate", () => {
  const leaves = mapWeights(roots, "leaves");
  assert.equal(leaves.get("t|A-T6"), 3, "an unloaded epic weighs its leaves");
  assert.equal(leaves.get("t|A-T1"), 3, "a loaded one its children's sum");
  assert.equal(leaves.get("r|Repo.B"), 3);
  const estimate = mapWeights(roots, "estimate");
  assert.equal(estimate.get("t|A-T4"), 90000);
  assert.equal(estimate.get("t|A-T5"), 60000, "a missing estimate is the known mean");
  assert.equal(estimate.get("t|A-T2"), 120000);
});

void test("a box too small for its children draws without them", () => {
  const boxes = mapLayout(roots, { x: 0, y: 0, w: 60, h: 30 });
  assert.ok(boxes.every((box) => !box.container || box.h >= 30));
  assert.ok(!boxes.some((box) => box.key === "t|A-T3"));
});

void test("zoom shows one subtree and the trail back to it", () => {
  assert.deepEqual(
    zoomRoots(roots, "t|A-T2").map((n) => n.key),
    ["t|A-T2"],
  );
  assert.equal(zoomRoots(roots, "t|gone"), roots);
  assert.deepEqual(
    zoomTrail(roots, "t|A-T2").map((n) => n.key),
    ["r|Repo.A", "t|A-T1", "t|A-T2"],
  );
  assert.deepEqual(zoomTrail(roots, null), []);
});

void test("status colours and the selected ticket's requires arrows", () => {
  const boxes = mapLayout(roots, area);
  const tone = (key: string) => {
    const box = boxes.find((candidate) => candidate.key === key);
    assert.ok(box, key);
    return mapTone(box);
  };
  assert.equal(tone("r|Repo.A"), "repo");
  assert.equal(tone("t|A-T4"), "blocked");
  assert.equal(tone("t|A-T5"), "closed");
  assert.equal(tone("t|A-T3"), "ready");
  const arrows = requiresArrows(boxes, "t|A-T4");
  assert.deepEqual(
    arrows.map((arrow) => arrow.to.key),
    ["t|A-T5"],
    "only the drawn prerequisites",
  );
  assert.deepEqual(requiresArrows(boxes, undefined), []);
});

void test("the view choice reads back, anything else the tree by leaves", () => {
  assert.deepEqual(parseTicketView('{"view":"map","size":"estimate"}'), { view: "map", size: "estimate" });
  assert.deepEqual(parseTicketView(null), { view: "tree", size: "leaves" });
  assert.deepEqual(parseTicketView("not json"), { view: "tree", size: "leaves" });
});
