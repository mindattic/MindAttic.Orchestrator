// The sidebar tree built from the sidebar slice (M.ORCH-T3722). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  elbowOf,
  expandedKeysOf,
  expansionChanges,
  sidebarKeys,
  sidebarNodes,
  tabIdOfKey,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarNode,
  type SidebarSlice,
} from "../src/renderer/sidebar/sidebarNodes.ts";

const login = (email: string, over: Partial<SidebarLogin> = {}): SidebarLogin => ({
  email,
  name: email.split("@")[0] ?? email,
  signedInThere: true,
  showBars: true,
  canAdd: true,
  addDimmed: false,
  locked: false,
  off: false,
  expanded: true,
  clis: [],
  statusWord: "",
  said: null,
  ...over,
});

const machine = (nodeId: string, logins: SidebarLogin[], over: Partial<SidebarMachine> = {}): SidebarMachine => ({
  name: nodeId.toUpperCase(),
  nodeId,
  isThis: true,
  online: true,
  logins,
  problem: null,
  note: null,
  colour: null,
  expanded: true,
  mirror: null,
  ...over,
});

const cli = (tabId: string, status: SidebarLogin["clis"][number]["status"] = "idle") => ({ tabId, title: tabId, status, kind: "terminal" as const });

const slice: SidebarSlice = {
  machines: [
    machine("pc1", [
      login("a@example.com", { clis: [cli("t1", "busy"), cli("t2", "asking")] }),
      login("b@example.com"),
      login("c@example.com", { canAdd: false, addDimmed: true, locked: true, statusWord: "Locked" }),
    ]),
    machine("pc2", [login("a@example.com", { clis: [cli("r1")], expanded: false })], { isThis: false, expanded: false }),
  ],
};

const agents = { logins: [{ login: "A@example.com", agents: [{ id: "agt-1", role: "reviewer", state: "idle", unit: "", heartbeat: "", isRunning: false, line: "idle", tip: "", key: "k" }] }] };

const childAt = (node: SidebarNode | undefined, index: number): SidebarNode | undefined => node?.children?.at(index);
const kindsOf = (node: SidebarNode | undefined) => node?.children?.map((child) => child.data?.kind);
const spineOf = (node: SidebarNode) => (node.children ?? []).filter((child) => child.data?.kind !== "agents");
const elbows = (node: SidebarNode) => spineOf(node).map((child) => (child.data && "elbow" in child.data ? child.data.elbow : undefined));

void test("only the last spine child is the L elbow", () => {
  assert.equal(elbowOf(0, 1), "last");
  assert.equal(elbowOf(0, 3), "tee");
  assert.equal(elbowOf(2, 3), "last");
});

void test("every login's last child is + Add with the L elbow, every other a tee; Agents sit off the spine", () => {
  const nodes = sidebarNodes(slice, agents);
  for (const machineNode of nodes) {
    for (const loginNode of machineNode.children ?? []) {
      const spine = spineOf(loginNode);
      assert.equal(spine.at(-1)?.data?.kind, "add", loginNode.key);
      const marks = elbows(loginNode);
      assert.deepEqual(marks, [...marks.slice(0, -1).map(() => "tee"), "last"], loginNode.key);
    }
  }
  const first = childAt(nodes.at(0), 0);
  assert.deepEqual(kindsOf(first), ["cli", "cli", "add", "agents"]);
  const agentsNode = childAt(first, -1);
  assert.equal(agentsNode?.data?.kind === "agents" ? agentsNode.data.elbow : undefined, "none");
});

void test("a signed-in login with no CLI shows the General Prompt's place; a locked one does not", () => {
  const pc1 = sidebarNodes(slice).at(0);
  assert.deepEqual(kindsOf(childAt(pc1, 1)), ["generalPrompt", "add"]);
  assert.deepEqual(kindsOf(childAt(pc1, 2)), ["add"]);
});

void test("+ Add is disabled when the login can't add", () => {
  const pc1 = sidebarNodes(slice).at(0);
  const addOf = (index: number) => childAt(pc1, index)?.children?.find((child) => child.data?.kind === "add");
  assert.equal(addOf(0)?.disabled, false);
  assert.equal(addOf(2)?.disabled, true);
  const row = addOf(2)?.data;
  assert.equal(row?.kind === "add" ? row.login.addDimmed : undefined, true);
});

void test("only this machine's logins carry their agents", () => {
  const nodes = sidebarNodes(slice, agents);
  assert.ok(!kindsOf(childAt(nodes.at(1), 0))?.includes("agents"));
});

void test("expansion comes from the slice and a chevron becomes cmd.sidebar.setExpanded calls", () => {
  const [pc1, pc2] = slice.machines as [SidebarMachine, SidebarMachine];
  const open = expandedKeysOf(slice);
  assert.ok(open.has(sidebarKeys.machine(pc1)));
  assert.ok(!open.has(sidebarKeys.machine(pc2)));
  assert.deepEqual(expansionChanges(slice, open), []);

  const next = new Set(open);
  const someone = pc1.logins.at(0);
  assert.ok(someone);
  next.delete(sidebarKeys.login(pc1, someone));
  next.add(sidebarKeys.machine(pc2));
  assert.deepEqual(expansionChanges(slice, next), [
    { machine: "pc1", login: "a@example.com", expanded: false },
    { machine: "pc2", expanded: true },
  ]);
});

void test("a CLI key carries its tab id", () => {
  const [pc1] = slice.machines as [SidebarMachine];
  assert.equal(tabIdOfKey(sidebarKeys.cli(pc1, cli("t|1"))), "t|1");
  assert.equal(tabIdOfKey(sidebarKeys.machine(pc1)), undefined);
});
