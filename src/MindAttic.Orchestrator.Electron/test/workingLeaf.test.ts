// A worked leaf's badge and the Code tab's ticket links (M.ORCH-T3923). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { routePath } from "../src/shared/deeplink.ts";
import { ticketParts, ticketRoute } from "../src/renderer/shared/ticketLinks.ts";
import type { LoginsSlice } from "../src/renderer/sidebar/loginCards.ts";
import type { SidebarSlice } from "../src/renderer/sidebar/sidebarNodes.ts";
import { workingTip, workingView } from "../src/renderer/tickets/working.ts";

const login = (email: string, clis: { tabId: string; title: string }[]) => ({
  email,
  name: email,
  signedInThere: true,
  showBars: true,
  canAdd: true,
  addDimmed: false,
  locked: false,
  off: false,
  expanded: true,
  clis: clis.map((cli) => ({ ...cli, status: "busy" as const, kind: "terminal" as const })),
  statusWord: "",
  said: null,
});

const machine = (name: string, nodeId: string, isThis: boolean, clis: { tabId: string; title: string }[]) => ({
  name,
  nodeId,
  isThis,
  online: true,
  logins: [login("a@example.com", clis)],
  problem: null,
  note: null,
  colour: null,
  expanded: true,
  mirror: null,
});

const sidebar: SidebarSlice = {
  machines: [
    machine("PC1", "pc1", true, [{ tabId: "s-here", title: "MindAttic.Web" }]),
    machine("PC2", "pc2", false, [{ tabId: "pc2/s-there", title: "GTFO.EZ" }]),
  ],
};

const logins = { logins: [{ email: "A@example.com", color: "#AA3366" }] } as unknown as LoginsSlice;

void test("a worked leaf on this machine shows its CLI tab, login colour and node, and routes to code/cli/{tabId}", () => {
  const view = workingView({ login: "a@example.com", session: "s-here", node: "pc1" }, sidebar, logins);
  assert.equal(view.title, "MindAttic.Web");
  assert.equal(view.colour, "#AA3366");
  assert.equal(view.node, "PC1");
  assert.ok(view.route);
  assert.equal(routePath(view.route), "/code/cli/s-here");
  assert.equal(workingTip(view), "Being worked by a@example.com on PC1; click to open MindAttic.Web in Code");
});

void test("a leaf another node works is named by that node and routes nowhere here", () => {
  const view = workingView({ login: "a@example.com", session: "pc2/s-there", node: "pc2" }, sidebar, logins);
  assert.equal(view.title, "GTFO.EZ");
  assert.equal(view.node, "PC2");
  assert.equal(view.route, undefined);
});

void test("an unlisted session keeps the mark's node and says working", () => {
  const view = workingView({ login: null, session: "gone", node: "pc9" }, sidebar, undefined);
  assert.equal(view.title, "working");
  assert.equal(view.node, "pc9");
  assert.equal(view.colour, null);
  assert.equal(view.route, undefined);
  assert.equal(workingTip(view), "Being worked on pc9");
});

void test("a ticket link routes to tickets/{id}", () => {
  assert.equal(routePath(ticketRoute("m.orch-t3923")), "/tickets/M.ORCH-T3923");
});

void test("ticket ids in text become links; other text stays plain", () => {
  assert.deepEqual(ticketParts("Closed M.ORCH-T3923 and UR-T62."), [
    { text: "Closed ", ticket: false },
    { text: "M.ORCH-T3923", ticket: true },
    { text: " and ", ticket: false },
    { text: "UR-T62", ticket: true },
    { text: ".", ticket: false },
  ]);
  assert.deepEqual(ticketParts("no ids here"), [{ text: "no ids here", ticket: false }]);
  assert.deepEqual(ticketParts(""), [{ text: "", ticket: false }]);
});
