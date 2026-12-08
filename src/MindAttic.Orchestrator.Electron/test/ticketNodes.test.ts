// The ticket hierarchy tree built from the ticketTree slice (M.ORCH-T3903). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  expandedKeysOf,
  expansionChanges,
  leafStateOf,
  noTicketFilter,
  revealNote,
  revealPath,
  ticketKeys,
  ticketNodes,
  type TicketNode,
  type TicketTreeNode,
  type TicketTreeSlice,
} from "../src/renderer/tickets/ticketNodes.ts";

const node = (id: string, parentId: string | null, level: string | null, over: Partial<TicketTreeNode> = {}): TicketTreeNode => ({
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
    { repo: "Repo.A", open: 4, leaves: 2, leavesDone: 1, progress: 0.5, roots: 1 },
    { repo: "Repo.B", open: 1, leaves: 1, leavesDone: 0, progress: 0, roots: 1 },
  ],
  nodes: [
    node("A-T1", null, "epic", { childCount: 1, expandable: true, leaves: 2, leavesDone: 1 }),
    node("A-T2", "A-T1", "feature", { childCount: 1, expandable: true }),
    node("A-T3", "A-T2", "story", { childCount: 2, expandable: true }),
    node("A-T4", "A-T3", "task", { blocked: true, blockedBy: ["A-T5"] }),
    node("A-T5", "A-T3", "task", { status: "closed", leavesDone: 1 }),
  ],
  expanded: { "": ["Repo.A", "A-T1", "A-T2", "A-T3"], "someone@example.com": ["Repo.B"] },
};

const keysOf = (nodes: readonly TicketNode[]): string[] => nodes.flatMap((n) => [n.key, ...keysOf(n.children ?? [])]);

const childAt = (parent: TicketNode | undefined, index: number): TicketNode => {
  const child = parent?.children?.[index];
  assert.ok(child, `child ${String(index)} of ${parent?.key ?? "the roots"}`);
  return child;
};

void test("rows nest repo > epic > feature > story > task", () => {
  const roots = ticketNodes(slice);
  const repoA = childAt({ key: "", label: "", children: roots }, 0);
  assert.equal(repoA.key, ticketKeys.repo("Repo.A"));
  assert.deepEqual(childAt({ key: "", label: "", children: roots }, 1).children, []);
  const epic = childAt(repoA, 0);
  assert.equal(epic.data?.kind === "ticket" && epic.data.node.level, "epic");
  const story = childAt(childAt(epic, 0), 0);
  assert.deepEqual(
    story.children?.map((n) => n.key),
    [ticketKeys.ticket("A-T4"), ticketKeys.ticket("A-T5")],
  );
  assert.equal(childAt(story, 0).children, undefined, "a task is a leaf");
});

void test("an expandable ticket not loaded is an empty group", () => {
  const nodes = ticketNodes({ ...slice, nodes: [node("A-T1", null, "epic", { childCount: 3, expandable: true })] });
  assert.deepEqual(nodes[0]?.children?.[0]?.children, []);
});

void test("filters keep a ticket that passes or has a passing descendant", () => {
  assert.deepEqual(keysOf(ticketNodes(slice, { ...noTicketFilter, status: "closed" })), ["r|Repo.A", "t|A-T1", "t|A-T2", "t|A-T3", "t|A-T5", "r|Repo.B"]);
  assert.deepEqual(keysOf(ticketNodes(slice, { ...noTicketFilter, level: "feature" })), ["r|Repo.A", "t|A-T1", "t|A-T2", "r|Repo.B"]);
  assert.deepEqual(keysOf(ticketNodes(slice, { ...noTicketFilter, repo: "Repo.B" })), ["r|Repo.B"]);
  assert.deepEqual(keysOf(ticketNodes(slice, { ...noTicketFilter, find: "a-t4" })), ["r|Repo.A", "t|A-T1", "t|A-T2", "t|A-T3", "t|A-T4", "r|Repo.B"]);
  const unapproved = { ...slice, nodes: slice.nodes.map((n) => (n.id === "A-T4" ? { ...n, approval: "proposed" } : n)) };
  assert.ok(!keysOf(ticketNodes(unapproved, { ...noTicketFilter, approvedOnly: true })).includes("t|A-T4"));
});

void test("expansion is the global login's, and changes become expand and collapse ids", () => {
  assert.deepEqual([...expandedKeysOf(slice)], ["r|Repo.A", "t|A-T1", "t|A-T2", "t|A-T3"]);
  const keys = new Set(["r|Repo.A", "r|Repo.B", "t|A-T1", "t|A-T2"]);
  assert.deepEqual(expansionChanges(slice, keys), { expand: ["Repo.B"], collapse: ["A-T3"] });
});

void test("reveal expands the repo and the ancestors from the top", () => {
  assert.deepEqual(revealPath(slice, "a-t4"), ["Repo.A", "A-T1", "A-T2", "A-T3"]);
  assert.deepEqual(revealPath(slice, "A-T1"), ["Repo.A"]);
  assert.equal(revealPath(slice, "A-T99"), undefined);
});

void test("a leaf is working, blocked or ready", () => {
  assert.equal(leafStateOf(node("X-T1", null, "task", { working: { login: "a@b.c", session: null, node: null } })), "working");
  assert.equal(leafStateOf(node("X-T1", null, "task", { blocked: true })), "blocked");
  assert.equal(leafStateOf(node("X-T1", null, "task")), "ready");
  assert.equal(leafStateOf(node("X-T1", null, "task", { approval: "proposed" })), undefined);
  assert.equal(leafStateOf(node("X-T1", null, "task", { status: "closed" })), undefined);
});

void test("an unloaded ticket's note follows what cmd.tickets.reveal answered", () => {
  assert.equal(revealNote("a-t9", new Map()), "Finding a-t9 in the tree…");
  assert.equal(revealNote("a-t9", new Map([["A-T9", null]])), "There's no ticket a-t9.");
  assert.equal(revealNote("a-t9", new Map([["A-T9", "Repo.A"]])), "a-t9 is in Repo.A, under a finished branch the tree leaves out.");
});
