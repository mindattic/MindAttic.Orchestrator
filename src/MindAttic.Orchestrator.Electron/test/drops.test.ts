// Dragging tabs and logins (M.ORCH-T3726). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  sidebarKeys,
  sidebarNodes,
  type SidebarCli,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarSlice,
} from "../src/renderer/sidebar/sidebarNodes.ts";
import {
  ghostText,
  LOGIN_REORDER_TIP,
  tabDropPlan,
  tabReorderPlan,
  treeDropPlan,
  waitingOn,
} from "../src/renderer/tabs/drops.ts";
import type { TabEntry } from "../src/renderer/tabs/tabStrip.ts";

const cli = (tabId: string): SidebarCli =>
  ({ tabId, title: tabId, repo: null, status: "idle", kind: "terminal" }) as unknown as SidebarCli;

const login = (email: string, clis: SidebarCli[] = [], over: Partial<SidebarLogin> = {}): SidebarLogin => ({
  email,
  name: email.split("@")[0] ?? email,
  signedInThere: true,
  showBars: true,
  canAdd: true,
  addDimmed: false,
  locked: false,
  off: false,
  expanded: true,
  clis,
  statusWord: "",
  said: null,
  ...over,
});

const machine = (nodeId: string, logins: SidebarLogin[], isThis: boolean): SidebarMachine => ({
  name: nodeId.toUpperCase(),
  nodeId,
  isThis,
  online: true,
  logins,
  problem: null,
  note: null,
  colour: null,
  expanded: true,
  mirror: null,
});

const ann = login("ann@x", [cli("t1"), cli("t2")]);
const bob = login("bob@x", [cli("t3")]);
const cal = login("cal@x", [], { locked: true });
const here = machine("here", [ann, bob, cal], true);
const peerDee = login("dee@x", [cli("p1")]);
const peer = machine("peer", [peerDee], false);
const slice: SidebarSlice = { machines: [here, peer] };
const nodes = sidebarNodes(slice);
const drop = (key: string, target: string, position: "before" | "after" | "inside" = "inside") => ({
  keys: [key],
  target,
  position,
});

void test("a strip reorder lands between the moved tab's new neighbours", () => {
  assert.deepEqual(tabReorderPlan(["a", "c", "b"], "c"), {
    kind: "reorderTab",
    params: { tabId: "c", before: "b", after: "a" },
  });
  assert.deepEqual(tabReorderPlan(["c", "a", "b"], "c"), { kind: "reorderTab", params: { tabId: "c", before: "a" } });
  assert.deepEqual(tabReorderPlan(["a", "b", "c"], "c"), { kind: "reorderTab", params: { tabId: "c", after: "b" } });
  assert.equal(tabReorderPlan(["a"], "a").kind, "rejected");
  assert.equal(tabReorderPlan(["a", "b"], "z").kind, "rejected");
});

void test("a tab dropped on another login here moves the CLI there", () => {
  assert.deepEqual(tabDropPlan("t1", "ann@x", { machine: here, login: bob }), {
    kind: "moveTab",
    params: { tabId: "t1", toLogin: "bob@x" },
  });
  assert.equal(waitingOn(tabDropPlan("t1", "ann@x", { machine: here, login: bob })), undefined);
});

void test("a tab dropped on its own login or a locked one is rejected", () => {
  assert.equal(tabDropPlan("t1", "ANN@x", { machine: here, login: ann }).kind, "rejected");
  assert.equal(tabDropPlan("t1", "ann@x", { machine: here, login: cal }).kind, "rejected");
  assert.equal(tabDropPlan("t1", "ann@x", undefined).kind, "rejected");
});

void test("a tab dropped on another machine's login moves it there, its own login's email included", () => {
  const plan = tabDropPlan("t1", "ann@x", { machine: peer, login: peerDee });
  assert.deepEqual(plan, { kind: "moveTabToNode", params: { tabId: "t1", toLogin: "dee@x", toNode: "peer" } });
  assert.equal(waitingOn(plan), undefined);
  assert.deepEqual(tabDropPlan("t1", "dee@x", { machine: peer, login: peerDee }), plan);
});

void test("a CLI row dropped in the tree moves onto the login under the target row", () => {
  const key = sidebarKeys.cli(here, cli("t1"));
  assert.deepEqual(treeDropPlan(nodes, drop(key, sidebarKeys.login(here, bob))), {
    kind: "moveTab",
    params: { tabId: "t1", toLogin: "bob@x" },
  });
  assert.deepEqual(treeDropPlan(nodes, drop(key, sidebarKeys.cli(here, cli("t3")), "before")), {
    kind: "moveTab",
    params: { tabId: "t1", toLogin: "bob@x" },
  });
  assert.equal(treeDropPlan(nodes, drop(key, sidebarKeys.login(peer, peerDee))).kind, "moveTabToNode");
});

void test("a CLI row dropped beside a CLI of its own login reorders it", () => {
  const key = sidebarKeys.cli(here, cli("t1"));
  const plan = treeDropPlan(nodes, drop(key, sidebarKeys.cli(here, cli("t2")), "after"));
  assert.deepEqual(plan, { kind: "reorderTab", params: { tabId: "t1", after: "t2" } });
  assert.equal(waitingOn(plan), undefined);
});

void test("a login reorders within its own machine only", () => {
  const key = sidebarKeys.login(here, bob);
  const plan = treeDropPlan(nodes, drop(key, sidebarKeys.login(here, ann), "before"));
  assert.deepEqual(plan, { kind: "reorderLogin", params: { nodeId: "here", login: "bob@x", before: "ann@x" } });
  assert.equal(waitingOn(plan), LOGIN_REORDER_TIP);
  assert.deepEqual(treeDropPlan(nodes, drop(key, sidebarKeys.login(here, cal), "after")).kind, "reorderLogin");
  assert.equal(treeDropPlan(nodes, drop(key, sidebarKeys.login(peer, peerDee), "before")).kind, "rejected");
  assert.equal(treeDropPlan(nodes, drop(key, sidebarKeys.cli(here, cli("t1")), "before")).kind, "rejected");
});

void test("other drags are rejected: a peer's CLI, a machine, several rows, a row onto itself", () => {
  assert.equal(
    treeDropPlan(nodes, drop(sidebarKeys.cli(peer, cli("p1")), sidebarKeys.login(here, ann))).kind,
    "rejected",
  );
  assert.equal(treeDropPlan(nodes, drop(sidebarKeys.machine(here), sidebarKeys.login(here, ann))).kind, "rejected");
  const a = sidebarKeys.cli(here, cli("t1"));
  assert.equal(
    treeDropPlan(nodes, {
      keys: [a, sidebarKeys.cli(here, cli("t2"))],
      target: sidebarKeys.login(here, bob),
      position: "inside",
    }).kind,
    "rejected",
  );
  assert.equal(treeDropPlan(nodes, drop(a, a)).kind, "rejected");
});

void test("the ghost names the tab, its repo and its login", () => {
  const tab = { id: "t1", title: "Fix it", repo: "Web" } as unknown as TabEntry;
  assert.equal(ghostText(tab, "ann@x"), "Fix it · Web · ann@x");
  assert.equal(ghostText({ ...tab, repo: null }, "ann@x"), "Fix it · ann@x");
});
