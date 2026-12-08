// The dashboard's navigation keys: the next and previous login and CLI, and the next waiting CLI (M.ORCH-T4106). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { nextWaitingRoute, shownLogin, stepCliRoute, stepIndex, stepLoginRoute } from "../src/renderer/tabs/tabNav.ts";
import type { TabEntry, TabsSlice } from "../src/renderer/tabs/tabStrip.ts";

const tab = (id: string): TabEntry => ({
  id,
  kind: "terminal",
  title: id,
  status: "idle",
  color: null,
  order: "a",
  node: null,
  provider: null,
  repo: null,
});

const slice: TabsSlice = {
  logins: [
    { login: "One@example.com", tabs: [tab("t1"), tab("t2"), tab("t3")] },
    { login: "two@example.com", tabs: [tab("t4")] },
    { login: "three@example.com", tabs: [] },
  ],
  pendingMoves: [],
};

void test("the shown login is the routed CLI's, or the login page's, and none elsewhere", () => {
  assert.equal(shownLogin(slice, { kind: "cli", tabId: "t4" })?.login, "two@example.com");
  assert.equal(shownLogin(slice, { kind: "login", email: "one@EXAMPLE.com" })?.login, "One@example.com");
  assert.equal(shownLogin(slice, { kind: "panel", name: "inbox" }), undefined);
  assert.equal(shownLogin(undefined, { kind: "cli", tabId: "t4" }), undefined);
});

void test("stepping cycles, starts at an end from none shown, and has nowhere to go from the only one", () => {
  assert.equal(stepIndex(3, 0, 1), 1);
  assert.equal(stepIndex(3, 2, 1), 0);
  assert.equal(stepIndex(3, 0, -1), 2);
  assert.equal(stepIndex(3, -1, 1), 0);
  assert.equal(stepIndex(3, -1, -1), 2);
  assert.equal(stepIndex(1, -1, 1), 0);
  assert.equal(stepIndex(1, 0, 1), undefined);
  assert.equal(stepIndex(0, -1, 1), undefined);
});

void test("Ctrl+Tab and Ctrl+Shift+Tab go to the next and previous login, wrapping", () => {
  assert.deepEqual(stepLoginRoute(slice, { kind: "cli", tabId: "t2" }, 1), { kind: "login", email: "two@example.com" });
  assert.deepEqual(stepLoginRoute(slice, { kind: "login", email: "three@example.com" }, 1), { kind: "login", email: "One@example.com" });
  assert.deepEqual(stepLoginRoute(slice, { kind: "login", email: "one@example.com" }, -1), { kind: "login", email: "three@example.com" });
  assert.deepEqual(stepLoginRoute(slice, { kind: "flow" }, 1), { kind: "login", email: "One@example.com" });
  assert.deepEqual(stepLoginRoute(slice, undefined, -1), { kind: "login", email: "three@example.com" });
  assert.equal(stepLoginRoute(undefined, undefined, 1), undefined);
});

void test("Ctrl+Right and Ctrl+Left go to the next and previous CLI of the shown login's, wrapping", () => {
  assert.deepEqual(stepCliRoute(slice, { kind: "cli", tabId: "t1" }, 1), { kind: "cli", tabId: "t2" });
  assert.deepEqual(stepCliRoute(slice, { kind: "cli", tabId: "t3" }, 1), { kind: "cli", tabId: "t1" });
  assert.deepEqual(stepCliRoute(slice, { kind: "cli", tabId: "t1" }, -1), { kind: "cli", tabId: "t3" });
  assert.deepEqual(stepCliRoute(slice, { kind: "login", email: "one@example.com" }, 1), { kind: "cli", tabId: "t1" });
  assert.deepEqual(stepCliRoute(slice, { kind: "login", email: "one@example.com" }, -1), { kind: "cli", tabId: "t3" });
  assert.equal(stepCliRoute(slice, { kind: "cli", tabId: "t4" }, 1), undefined);
  assert.equal(stepCliRoute(slice, { kind: "login", email: "three@example.com" }, 1), undefined);
  assert.equal(stepCliRoute(slice, { kind: "panel", name: "inbox" }, 1), undefined);
});

void test("Ctrl+J goes to the waiting CLI after the shown one, wrapping, and to the longest wait from any other page", () => {
  const keys = ["t3", "peer/t9", "t1"];
  assert.deepEqual(nextWaitingRoute(keys, { kind: "cli", tabId: "t3" }), { kind: "cli", tabId: "peer/t9" });
  assert.deepEqual(nextWaitingRoute(keys, { kind: "cli", tabId: "t1" }), { kind: "cli", tabId: "t3" });
  assert.deepEqual(nextWaitingRoute(keys, { kind: "cli", tabId: "t2" }), { kind: "cli", tabId: "t3" });
  assert.deepEqual(nextWaitingRoute(keys, { kind: "login", email: "one@example.com" }), { kind: "cli", tabId: "t3" });
  assert.deepEqual(nextWaitingRoute(["t3"], { kind: "cli", tabId: "t3" }), { kind: "cli", tabId: "t3" });
  assert.equal(nextWaitingRoute([], { kind: "cli", tabId: "t3" }), undefined);
});
