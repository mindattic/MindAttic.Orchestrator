// The route parser shared by hash routes and orchestrator:// links (M.ORCH-T3721). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  areaIds,
  areaOf,
  deepLinkUrl,
  isElectronDefaultUi,
  parseRoute,
  routePath,
  type OrchestratorRoute,
} from "../src/shared/deeplink.ts";
import { areaCommandId, areaInfo } from "../src/renderer/app/areas.ts";

const routes: OrchestratorRoute[] = [
  { kind: "login", email: "someone@example.com" },
  { kind: "cli", tabId: "a1b2-c3" },
  { kind: "panel", name: "inbox" },
  { kind: "tickets" },
  { kind: "tickets", id: "M.ORCH-T3869" },
  { kind: "flow" },
];

void test("each route kind parses from a path, a hash and a deep link", () => {
  assert.deepEqual(parseRoute("/code/login/someone@example.com"), routes[0]);
  assert.deepEqual(parseRoute("#/code/cli/a1b2-c3"), routes[1]);
  assert.deepEqual(parseRoute("orchestrator://code/panel/inbox"), routes[2]);
  assert.deepEqual(parseRoute("code/cli/a1b2-c3"), routes[1]);
  assert.deepEqual(parseRoute("#/tickets"), routes[3]);
  assert.deepEqual(parseRoute("orchestrator://tickets/m.orch-t3869"), routes[4]);
  assert.deepEqual(parseRoute("/flow"), routes[5]);
});

void test("the Code area's routes are under /code; a link from before the areas still opens its page (M.ORCH-T3869)", () => {
  assert.equal(routePath({ kind: "cli", tabId: "a1b2-c3" }), "/code/cli/a1b2-c3");
  assert.equal(routePath({ kind: "tickets", id: "M.ORCH-T3869" }), "/tickets/M.ORCH-T3869");
  assert.equal(routePath({ kind: "flow" }), "/flow");
  assert.deepEqual(parseRoute("orchestrator://cli/a1b2-c3"), routes[1]);
  assert.deepEqual(parseRoute("/panel/inbox"), routes[2]);
});

void test("each route opens its area, and each area's path is its route's first segment", () => {
  assert.deepEqual(
    routes.map((route) => areaOf(route)),
    ["code", "code", "code", "tickets", "tickets", "flow"],
  );
  for (const route of routes) assert.equal(routePath(route).split("/")[1], areaOf(route));
});

void test("Ctrl+1, Ctrl+2 and Ctrl+3 switch to Code, Tickets and Flow; Code stays mounted while hidden", () => {
  assert.deepEqual(
    areaIds.map((id) => [areaCommandId(id), areaInfo[id].accelerator]),
    [
      ["shell.area.code", "CmdOrCtrl+1"],
      ["shell.area.tickets", "CmdOrCtrl+2"],
      ["shell.area.flow", "CmdOrCtrl+3"],
    ],
  );
  assert.equal(areaInfo.code.keepAlive, true);
});

void test("a route's path and deep link read back as the route", () => {
  for (const route of routes) {
    assert.deepEqual(parseRoute(routePath(route)), route);
    assert.deepEqual(parseRoute(deepLinkUrl(route)), route);
  }
});

void test("values are encoded and decoded", () => {
  assert.equal(routePath({ kind: "cli", tabId: "a/b c" }), "/code/cli/a%2Fb%20c");
  assert.deepEqual(parseRoute("/code/cli/a%2Fb%20c"), { kind: "cli", tabId: "a/b c" });
  assert.deepEqual(parseRoute("/code/login/someone%40example.com"), routes[0]);
});

void test("the scheme and kind ignore case; a query, fragment and trailing slash are dropped", () => {
  assert.deepEqual(parseRoute("ORCHESTRATOR://CLI/a1b2-c3/"), routes[1]);
  assert.deepEqual(parseRoute("/panel/inbox?x=1"), routes[2]);
  assert.deepEqual(parseRoute("orchestrator://panel/inbox#top"), routes[2]);
});

void test("anything else names no route", () => {
  for (const text of [
    "",
    "/",
    "/cli",
    "/cli/",
    "/cli/a/b",
    "/code",
    "/code/cli",
    "/code/tab/a",
    "/tab/a",
    "/login/%E0%A4%A",
    "other://cli/a",
    "/flow/x",
    "/tickets/nope",
    "/tickets/M.ORCH-T1/x",
  ]) {
    assert.equal(parseRoute(text), undefined, text);
  }
});

void test("OS registration of orchestrator:// is off unless Electron is the default UI (M.ORCH-T4033)", () => {
  for (const value of ["1", "true", "YES", " on "]) assert.equal(isElectronDefaultUi(value), true, value);
  for (const value of [undefined, "", "0", "false", "off", "electron"]) assert.equal(isElectronDefaultUi(value), false);
});
