// The route parser shared by hash routes and orchestrator:// links (M.ORCH-T3721). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { deepLinkUrl, isElectronDefaultUi, parseRoute, routePath, type OrchestratorRoute } from "../src/shared/deeplink.ts";

const routes: OrchestratorRoute[] = [
  { kind: "login", email: "someone@example.com" },
  { kind: "cli", tabId: "a1b2-c3" },
  { kind: "panel", name: "inbox" },
];

void test("each route kind parses from a path, a hash and a deep link", () => {
  assert.deepEqual(parseRoute("/login/someone@example.com"), routes[0]);
  assert.deepEqual(parseRoute("#/cli/a1b2-c3"), routes[1]);
  assert.deepEqual(parseRoute("orchestrator://panel/inbox"), routes[2]);
  assert.deepEqual(parseRoute("cli/a1b2-c3"), routes[1]);
});

void test("a route's path and deep link read back as the route", () => {
  for (const route of routes) {
    assert.deepEqual(parseRoute(routePath(route)), route);
    assert.deepEqual(parseRoute(deepLinkUrl(route)), route);
  }
});

void test("values are encoded and decoded", () => {
  assert.equal(routePath({ kind: "cli", tabId: "a/b c" }), "/cli/a%2Fb%20c");
  assert.deepEqual(parseRoute("/cli/a%2Fb%20c"), { kind: "cli", tabId: "a/b c" });
  assert.deepEqual(parseRoute("/login/someone%40example.com"), routes[0]);
});

void test("the scheme and kind ignore case; a query, fragment and trailing slash are dropped", () => {
  assert.deepEqual(parseRoute("ORCHESTRATOR://CLI/a1b2-c3/"), routes[1]);
  assert.deepEqual(parseRoute("/panel/inbox?x=1"), routes[2]);
  assert.deepEqual(parseRoute("orchestrator://panel/inbox#top"), routes[2]);
});

void test("anything else names no route", () => {
  for (const text of ["", "/", "/cli", "/cli/", "/cli/a/b", "/tab/a", "/login/%E0%A4%A", "other://cli/a"]) {
    assert.equal(parseRoute(text), undefined, text);
  }
});

void test("OS registration of orchestrator:// is off unless Electron is the default UI (M.ORCH-T4033)", () => {
  for (const value of ["1", "true", "YES", " on "]) assert.equal(isElectronDefaultUi(value), true, value);
  for (const value of [undefined, "", "0", "false", "off", "electron"]) assert.equal(isElectronDefaultUi(value), false);
});
