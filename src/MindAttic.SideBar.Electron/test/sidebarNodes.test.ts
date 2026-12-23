// The sidebar tree built from the sidebar slice (M.ORCH-T3722). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  CHART_ROWS,
  elbowOf,
  expandedKeysOf,
  expansionChanges,
  peerCliParams,
  peerLost,
  peerTabId,
  repoGroupKeys,
  rowOfKey,
  sidebarKeys,
  sidebarNodes,
  tabIdOfKey,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarNode,
  type SidebarSlice,
  loginsShown,
  paneKeys,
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
      linked: true,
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
/** A machine's pane (M.ORCH-T5414): Pacing, Users or Resources. */
const paneOf = (machineNode: SidebarNode | undefined, pane: string): SidebarNode | undefined =>
  machineNode?.children?.find((node) => node.data?.kind === "pane" && node.data.pane === pane);
/** A machine's Users pane rows: its logins, or its repo groups. */
const usersOf = (machineNode: SidebarNode | undefined): readonly SidebarNode[] => paneOf(machineNode, "users")?.children ?? [];
const userAt = (machineNode: SidebarNode | undefined, index: number): SidebarNode | undefined => usersOf(machineNode).at(index);
/** A login's children; its cutoff chart rows (M.ORCH-T5396) are its lead rows, not among them. */
const belowChart = (node: SidebarNode | undefined) => node?.children ?? [];
const kindsOf = (node: SidebarNode | undefined) => node && belowChart(node).map((child) => child.data?.kind);
const spineOf = (node: SidebarNode) => belowChart(node).filter((child) => child.data?.kind !== "agents");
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
    for (const loginNode of usersOf(machineNode)) {
      const spine = spineOf(loginNode);
      assert.equal(spine.at(-1)?.data?.kind, "add", loginNode.key);
      const marks = elbows(loginNode);
      assert.deepEqual(marks, [...marks.slice(0, -1).map(() => "tee"), "last"], loginNode.key);
    }
  }
  const first = userAt(nodes.at(0), 0);
  assert.deepEqual(kindsOf(first), ["cli", "cli", "add", "agents"]);
  const agentsNode = childAt(first, -1);
  assert.equal(agentsNode?.data?.kind === "agents" ? agentsNode.data.elbow : undefined, "none");
});

void test("the Pacing pane has a header per person, each with their cutoff chart rows under it open or closed; the API key has none, and a login in Users carries no chart (M.ORCH-T5396, M.ORCH-T5414)", () => {
  const pc1 = sidebarNodes(slice, agents).at(0);
  const first = userAt(pc1, 0);
  const of = first?.data?.kind === "login" ? first.data : undefined;
  assert.deepEqual(first?.lead ?? [], []);
  assert.notEqual(first?.chevron, false);
  const header = paneOf(pc1, "pacing")?.children?.at(0);
  assert.ok(header?.data?.kind === "pacingUser" && header.data.login === of?.login);
  assert.equal(header.chevron, false);
  assert.ok(header.disabled);
  const lead = header.lead ?? [];
  assert.deepEqual(
    lead.map((child) => child.data),
    Array.from({ length: CHART_ROWS }, (_, i) => ({ kind: "chart", login: of.login, first: i === 0 })),
  );
  assert.ok(lead.every((child) => child.disabled));
  const key: SidebarSlice = { machines: [machine("pc9", [login("api-key@mindattic.vault")])] };
  assert.equal(paneOf(sidebarNodes(key).at(0), "pacing"), undefined);
});

void test("no login shows a General Prompt stand-in any more, only + Add (M.ORCH-T5135)", () => {
  const pc1 = sidebarNodes(slice).at(0);
  assert.deepEqual(kindsOf(userAt(pc1, 1)), ["add"]);
  assert.deepEqual(kindsOf(userAt(pc1, 2)), ["add"]);
});

void test("+ Add is disabled when the login can't add", () => {
  const pc1 = sidebarNodes(slice).at(0);
  const addOf = (index: number) => userAt(pc1, index)?.children?.find((child) => child.data?.kind === "add");
  assert.equal(addOf(0)?.disabled, false);
  assert.equal(addOf(2)?.disabled, true);
  const row = addOf(2)?.data;
  assert.equal(row?.kind === "add" ? row.login.addDimmed : undefined, true);
});

void test("only this machine's logins carry their agents", () => {
  const nodes = sidebarNodes(slice, agents);
  assert.ok(!kindsOf(userAt(nodes.at(1), 0))?.includes("agents"));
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
      { isThis: false, linked: true, colour: "#336699" },
    ),
  ],
};

void test("another machine shows once its link has come up, and this machine always opens (M.ORCH-T5478)", () => {
  assert.deepEqual(
    sidebarNodes({ machines: twoNodes.machines.map((m) => ({ ...m, linked: false })) }).map((n) => n.label),
    ["PC1"],
  );
  assert.deepEqual(
    sidebarNodes(twoNodes).map((n) => n.label),
    ["PC1", "PC2"],
  );
  const [here] = twoNodes.machines;
  assert.ok(here);
  assert.ok(expandedKeysOf({ machines: [{ ...here, expanded: false }] }).has(sidebarKeys.machine(here)));
});

void test("a lost machine keeps its section, greyed, and one that answers isn't (M.ORCH-T5478)", () => {
  const [here, peer] = twoNodes.machines;
  assert.ok(here && peer);
  const lost = { ...peer, online: false, problem: "PC2's gateway isn't answering: its mesh link is down" };
  assert.deepEqual(
    sidebarNodes({ machines: [here, lost] }).map((n) => n.label),
    ["PC1", "PC2"],
  );
  assert.equal(peerLost(lost), true);
  assert.equal(peerLost(peer), false);
  assert.equal(peerLost({ ...here, problem: "x" }), false);
});

void test("another node is its own section with its logins, their CLIs and + Open Claude last", () => {
  const peer = sidebarNodes(twoNodes)[1];
  assert.ok(peer);
  assert.equal(peer.label, "PC2");
  const logins = usersOf(peer);
  assert.deepEqual(
    logins.map((n) => n.label),
    ["a", "l", "o"],
  );
  assert.deepEqual(
    belowChart(logins[0]).map((n) => n.label),
    ["pc2/s1", "pc2/s2", "Open Claude"],
  );
});

void test("another node's + Open Claude is disabled while that login is locked or signed out there, and no General Prompt stands in", () => {
  const peer = sidebarNodes(twoNodes)[1];
  assert.ok(peer);
  const [, locked, off] = usersOf(peer);
  assert.ok(locked && off);
  assert.deepEqual(
    belowChart(locked).map((n) => [n.label, n.disabled]),
    [["Open Claude", true]],
  );
  assert.deepEqual(
    belowChart(off).map((n) => [n.label, n.disabled]),
    [["Open Claude", true]],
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

void test("a peer's Stop and open name its gateway and session", () => {
  const peer = twoNodes.machines[1];
  assert.ok(peer);
  assert.deepEqual(peerCliParams(peer, cli("pc2/s1")), { gateway: "pc2", sessionId: "s1" });
  assert.deepEqual(peerCliParams(peer, cli("bare")), { gateway: "pc2", sessionId: "bare" });
  assert.equal(peerTabId(peer, cli("pc2/s1")), "pc2/s1");
  assert.equal(peerTabId(peer, cli("bare")), "pc2/bare");
});

// Resources (M.ORCH-T5117): this machine's Resources pane (M.ORCH-T5414), one bar per drive and RAM.
const statsHere = {
  drives: [{ root: "C:\\", freeGb: 120, usedPercent: 60 }],
  ramFreeGb: 9.4,
  ramUsedPercent: 70,
  nodes: [],
} as unknown as Parameters<typeof sidebarNodes>[4];

void test("this machine's Resources pane is one block of a bar for each drive and RAM (M.ORCH-T5414)", () => {
  const [here] = sidebarNodes(twoNodes, undefined, undefined, undefined, statsHere);
  assert.ok(here);
  const block = paneOf(here, "resources")?.children ?? [];
  // Two bars fit one row since they're clustered (M.ORCH-T5242); no capacity lines follow them (M.ORCH-T5388).
  assert.deepEqual(
    block.map((n) => n.data?.kind),
    ["resource"],
  );
  assert.ok(block.every((n) => n.disabled === true));
  const barsRow = block[0];
  assert.ok(barsRow?.data?.kind === "resource");
  assert.deepEqual(
    barsRow.data.bars.map((bar) => bar.label),
    ["C:", "RAM"],
  );
});

void test("with no host stats there are no Resources rows, and a peer's section has none while the mesh has no reading of it (M.ORCH-T5329)", () => {
  const [here] = sidebarNodes(twoNodes);
  assert.ok(here);
  assert.equal(paneOf(here, "resources"), undefined);
  const peer = sidebarNodes(twoNodes, undefined, undefined, undefined, statsHere)[1];
  assert.ok(peer);
  assert.equal(paneOf(peer, "resources"), undefined);
});

void test("a person's CLIs list pinned first, then waiting on you when asked (M.ORCH-T5129)", () => {
  const ordered: SidebarSlice = {
    machines: [machine("pc9", [login("r@example.com", { clis: [cli("A"), cli("B", "asking"), cli("C")] })])],
  };
  const titles = (options: Parameters<typeof sidebarNodes>[5]) =>
    (usersOf(sidebarNodes(ordered, undefined, undefined, undefined, undefined, options)[0])[0]?.children ?? [])
      .filter((node) => node.data?.kind === "cli")
      .map((node) => node.label);
  assert.deepEqual(titles({}), ["A", "B", "C"]);
  assert.deepEqual(titles({ pinned: new Set(["C"]) }), ["C", "A", "B"]);
  assert.deepEqual(titles({ waitingFirst: true }), ["B", "A", "C"]);
  assert.deepEqual(titles({ pinned: new Set(["C"]), waitingFirst: true }), ["C", "B", "A"]);
});

void test("grouped by repo, this machine's CLIs list under a heading per repo, A to Z, each row naming its person (M.ORCH-T5129)", () => {
  const grouped: SidebarSlice = {
    machines: [
      machine("pc8", [
        login("amy@example.com", { clis: [cli("SideBar"), cli("Docs", "asking")] }),
        login("jordan@example.com", { clis: [cli("sidebar")] }),
        login("erin@example.com"),
      ]),
    ],
  };
  const [pc] = sidebarNodes(grouped, undefined, undefined, undefined, undefined, { byRepo: true });
  const groups = usersOf(pc).filter((node) => node.data?.kind === "repoGroup");
  assert.deepEqual(
    groups.map((group) => group.label),
    ["Docs", "SideBar"],
  );
  const sidebar = groups[1];
  assert.equal(sidebar?.data?.kind === "repoGroup" ? sidebar.data.count : -1, 2);
  assert.deepEqual(
    (sidebar?.children ?? []).map((node) => node.label),
    ["amy", "jordan"],
  );
  const rows = (sidebar?.children ?? []).map((node) => node.data);
  assert.ok(rows.every((row) => row?.kind === "cli" && row.byRepo === true));
  assert.deepEqual(
    rows.map((row) => (row?.kind === "cli" ? row.elbow : undefined)),
    ["tee", "last"],
  );
  // No person rows, no + Add, in the repo view.
  assert.equal(
    usersOf(pc).some((node) => node.data?.kind === "login"),
    false,
  );
  assert.deepEqual(repoGroupKeys(sidebarNodes(grouped, undefined, undefined, undefined, undefined, { byRepo: true })), [
    "rg|pc8|docs",
    "rg|pc8|sidebar",
  ]);
  // The person view is unchanged.
  assert.equal(repoGroupKeys(sidebarNodes(grouped)).length, 0);
});

void test("Show only this person keeps just their CLIs on this machine, and everyone when they aren't listed (M.ORCH-T5130)", () => {
  const amy = login("amy@x.com");
  const bo = login("Bo@x.com");
  const here = machine("n1", [amy, bo]);
  assert.deepEqual(loginsShown(here, "bo@x.com"), [bo]);
  assert.deepEqual(loginsShown(here, null), [amy, bo]);
  // Someone who has gone doesn't leave the tree empty.
  assert.deepEqual(loginsShown(here, "gone@x.com"), [amy, bo]);
  // Another machine is never filtered.
  assert.deepEqual(loginsShown(machine("n2", [amy, bo], { isThis: false }), "bo@x.com"), [amy, bo]);
});

void test("a machine holds three panes in order, Users, Resources and Pacing, each a group of its own (M.ORCH-T5414, M.ORCH-T5415)", () => {
  const [here] = sidebarNodes(twoNodes, undefined, undefined, undefined, statsHere);
  assert.deepEqual(
    (here?.children ?? []).map((node) => [node.key, node.label, node.children !== undefined]),
    [
      ["pn|pc1|users", "Users", true],
      ["pn|pc1|resources", "Resources", true],
      ["pn|pc1|pacing", "Pacing", true],
    ],
  );
  assert.deepEqual(paneKeys(sidebarNodes(twoNodes, undefined, undefined, undefined, statsHere)), [
    "pn|pc1|users",
    "pn|pc1|resources",
    "pn|pc1|pacing",
  ]);
});
