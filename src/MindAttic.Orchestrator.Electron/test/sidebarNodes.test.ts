// The sidebar tree built from the sidebar slice (M.ORCH-T3722). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  elbowOf,
  expandedKeysOf,
  expansionChanges,
  peerAddHint,
  peerCliParams,
  peerTabId,
  rowOfKey,
  sidebarKeys,
  sidebarNodes,
  startOnPeerParams,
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

const cli = (tabId: string, status: SidebarLogin["clis"][number]["status"] = "idle") => ({
  tabId,
  title: tabId,
  status,
  kind: "terminal" as const,
});

const slice: SidebarSlice = {
  machines: [
    machine("pc1", [
      login("a@example.com", { clis: [cli("t1", "busy"), cli("t2", "asking")] }),
      login("b@example.com"),
      login("c@example.com", { canAdd: false, addDimmed: true, locked: true, statusWord: "Locked" }),
    ]),
    machine("pc2", [login("a@example.com", { clis: [cli("r1")], expanded: false })], {
      isThis: false,
      expanded: false,
    }),
  ],
};

const agents = {
  logins: [
    {
      login: "A@example.com",
      agents: [
        {
          id: "agt-1",
          role: "reviewer",
          state: "idle",
          unit: "",
          heartbeat: "",
          isRunning: false,
          line: "idle",
          tip: "",
          key: "k",
        },
      ],
    },
  ],
};

const childAt = (node: SidebarNode | undefined, index: number): SidebarNode | undefined => node?.children?.at(index);
const kindsOf = (node: SidebarNode | undefined) => node?.children?.map((child) => child.data?.kind);
const spineOf = (node: SidebarNode) => (node.children ?? []).filter((child) => child.data?.kind !== "agents");
const elbows = (node: SidebarNode) =>
  spineOf(node).map((child) => (child.data && "elbow" in child.data ? child.data.elbow : undefined));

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

// Other nodes' sections (M.ORCH-T3724), over a two-node fixture: this PC and pc2 with a locked and a signed-out login.
const twoNodes: SidebarSlice = {
  machines: [
    machine("pc1", [login("a@example.com", { clis: [cli("t1", "busy")] })]),
    machine(
      "pc2",
      [
        login("a@example.com", { clis: [cli("pc2/s1", "asking"), cli("pc2/s2")] }),
        login("l@example.com", { canAdd: false, addDimmed: true, locked: true, statusWord: "Locked on PC2" }),
        login("o@example.com", {
          signedInThere: false,
          showBars: false,
          canAdd: false,
          addDimmed: true,
          off: true,
          statusWord: "Signed out",
        }),
      ],
      { isThis: false, colour: "#336699" },
    ),
  ],
};

void test("another node is its own section with its logins, their CLIs and + Add last", () => {
  const peer = sidebarNodes(twoNodes)[1];
  assert.ok(peer);
  assert.equal(peer.label, "PC2");
  const logins = peer.children ?? [];
  assert.deepEqual(
    logins.map((n) => n.label),
    ["a", "l", "o"],
  );
  assert.deepEqual(
    (logins[0]?.children ?? []).map((n) => n.label),
    ["pc2/s1", "pc2/s2", "Add"],
  );
});

void test("another node's + Add is disabled while that login is locked or signed out there, and no General Prompt stands in", () => {
  const peer = sidebarNodes(twoNodes)[1];
  assert.ok(peer);
  const [, locked, off] = peer.children ?? [];
  assert.ok(locked && off);
  assert.deepEqual(
    (locked.children ?? []).map((n) => [n.label, n.disabled]),
    [["Add", true]],
  );
  assert.deepEqual(
    (off.children ?? []).map((n) => [n.label, n.disabled]),
    [["Add", true]],
  );
  const row = locked.data;
  assert.ok(row?.kind === "login" && row.login.locked && !row.login.off);
  const offRow = off.data;
  assert.ok(offRow?.kind === "login" && offRow.login.off && !offRow.login.showBars);
});

void test("a key finds its row, and a peer CLI's key is not this machine's", () => {
  const nodes = sidebarNodes(twoNodes);
  const [here, peer] = twoNodes.machines;
  assert.ok(here && peer);
  const own = rowOfKey(nodes, sidebarKeys.cli(here, cli("t1")));
  assert.ok(own?.kind === "cli" && own.machine.isThis);
  const remote = rowOfKey(nodes, sidebarKeys.cli(peer, cli("pc2/s1")));
  assert.ok(remote?.kind === "cli" && !remote.machine.isThis);
  const add = rowOfKey(nodes, sidebarKeys.add(peer, login("a@example.com")));
  assert.ok(add?.kind === "add" && add.machine.nodeId === "pc2");
  assert.equal(rowOfKey(nodes, "c|nowhere|x"), undefined);
});

void test("a peer's Stop, open and + Add name its gateway, session, login and repo", () => {
  const peer = twoNodes.machines[1];
  assert.ok(peer);
  assert.deepEqual(peerCliParams(peer, cli("pc2/s1")), { gateway: "pc2", sessionId: "s1" });
  assert.deepEqual(peerCliParams(peer, cli("bare")), { gateway: "pc2", sessionId: "bare" });
  assert.equal(peerTabId(peer, cli("pc2/s1")), "pc2/s1");
  assert.equal(peerTabId(peer, cli("bare")), "pc2/bare");
  assert.deepEqual(startOnPeerParams(peer, login("a@example.com"), "MindAttic.Web"), {
    machine: "pc2",
    login: "a@example.com",
    repo: "MindAttic.Web",
  });
  assert.equal(
    peerAddHint(peer, login("a@example.com")),
    "Tick the repos to start a CLI in on a@example.com on PC2, then Add. PC2 clones any it doesn't have.",
  );
});
