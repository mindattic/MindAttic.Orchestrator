// The page and selected CLI restored at start on this machine (M.ORCH-T3752). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  cliFallback,
  pageStart,
  parseSession,
  sessionOf,
  sharedPage,
  shownStart,
  startPath,
} from "../src/renderer/restore.ts";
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

const tabs = (logins: Record<string, string[]>): TabsSlice =>
  ({ logins: Object.entries(logins).map(([login, ids]) => ({ login, tabs: ids.map(tab) })) }) as unknown as TabsSlice;

void test("a saved session reads back only when it is a route", () => {
  assert.deepEqual(parseSession(JSON.stringify({ path: "/code/cli/abc", login: "ann@x" })), {
    path: "/code/cli/abc",
    login: "ann@x",
  });
  assert.deepEqual(parseSession(JSON.stringify({ path: "/tickets" })), { path: "/tickets" });
  assert.equal(parseSession(JSON.stringify({ path: "/nowhere/at/all" })), undefined);
  assert.equal(parseSession("{not json"), undefined);
  assert.equal(parseSession(null), undefined);
  assert.equal(parseSession("42"), undefined);
});

void test("a CLI page is saved with its login, so it can fall back to it", () => {
  const slice = tabs({ "ann@x": ["abc"], "bob@x": ["def"] });
  assert.deepEqual(sessionOf("/code/cli/def", slice), { path: "/code/cli/def", login: "bob@x" });
  assert.deepEqual(sessionOf("/code/cli/def", undefined), { path: "/code/cli/def" });
  assert.deepEqual(sessionOf("/code/panel/inbox", slice), { path: "/code/panel/inbox" });
  assert.deepEqual(sessionOf("/code", slice), { path: "/code" });
  assert.deepEqual(sessionOf("/code/variants", slice), { path: "/code/variants" });
  assert.equal(sessionOf("/", slice), undefined);
  assert.equal(sessionOf("/code/nowhere", slice), undefined);
});

void test("Home and Variants are shared pages like any route, so a window moved to them is followed (M.ORCH-T4709)", () => {
  assert.deepEqual(parseSession(JSON.stringify({ path: "/code" })), { path: "/code" });
  assert.deepEqual(sharedPage({ path: "/code/variants" }), { path: "/code/variants" });
  const open = tabs({ "ann@x": ["abc"] });
  assert.deepEqual(pageStart("/flow", "/flow", { path: "/code" }, "abc", open), { done: true, to: "/code" });
  assert.deepEqual(pageStart("/code", undefined, { path: "/code" }, "abc", open), { done: true });
  assert.deepEqual(pageStart("/code", undefined, { path: "/flow" }, "abc", open), { done: true, to: "/flow" });
});

void test("restore order: the saved page first, only in a window that started on no route; a start link routes after it", () => {
  const saved = { path: "/code/cli/abc", login: "ann@x" };
  assert.equal(startPath(saved, ""), "/code/cli/abc");
  assert.equal(startPath(saved, "#/"), "/code/cli/abc");
  assert.equal(startPath(saved, "#/code/panel/dashboard"), undefined);
  assert.equal(startPath(undefined, ""), undefined);
});

void test("restore order: once the tabs are in, a restored CLI still open stays; a gone one lands on its login, else Code", () => {
  const saved = { path: "/code/cli/abc", login: "Ann@x" };
  assert.equal(cliFallback(saved, tabs({ "ann@x": ["abc"] })), undefined);
  assert.equal(cliFallback(saved, tabs({ "ann@x": ["zzz"] })), "/code/login/ann%40x");
  assert.equal(cliFallback(saved, tabs({ "bob@x": [] })), "/code");
  assert.equal(cliFallback({ path: "/tickets" }, tabs({})), undefined);
});

void test("the shown tab wins over the start page and the restored page, waiting until it is open; any other page stands", () => {
  const open = tabs({ "ann@x": ["abc"] });
  assert.deepEqual(shownStart("/", undefined, "abc", open), { done: true, to: "/code/cli/abc" });
  assert.deepEqual(shownStart("/code", undefined, "abc", open), { done: true, to: "/code/cli/abc" });
  assert.deepEqual(shownStart("/flow", "/flow", "abc", open), { done: true, to: "/code/cli/abc" });
  assert.deepEqual(shownStart("#/flow/", "/flow", "abc", open), { done: true, to: "/code/cli/abc" });
  assert.deepEqual(shownStart("/flow", "/flow", "abc", tabs({})), { done: false });
  assert.deepEqual(shownStart("/", undefined, null, open), { done: false });
  assert.deepEqual(shownStart("/tickets", "/flow", "abc", open), { done: true });
  assert.deepEqual(shownStart("/flow", undefined, "abc", open), { done: true });
});

void test("UiHost's kept page reads back only when it is a route; an older UiHost's missing page is none", () => {
  assert.deepEqual(sharedPage({ path: "/code/cli/abc", login: "ann@x" }), { path: "/code/cli/abc", login: "ann@x" });
  assert.deepEqual(sharedPage({ path: "/tickets", login: "" }), { path: "/tickets" });
  assert.equal(sharedPage({ path: "/nowhere/at/all" }), undefined);
  assert.equal(sharedPage({ login: "ann@x" }), undefined);
  assert.equal(sharedPage(undefined), undefined);
});

void test("the shared page wins over the start and restored pages; a CLI page waits for its tab; any other page stands", () => {
  const open = tabs({ "ann@x": ["abc", "def"] });
  assert.deepEqual(pageStart("/", undefined, { path: "/flow" }, "abc", open), { done: true, to: "/flow" });
  assert.deepEqual(pageStart("/code/cli/abc", "/code/cli/abc", { path: "/flow" }, null, open), {
    done: true,
    to: "/flow",
  });
  assert.deepEqual(pageStart("/flow", "/flow", { path: "/flow" }, "abc", open), { done: true });
  assert.deepEqual(pageStart("/tickets", undefined, { path: "/flow" }, "abc", open), { done: true });
  const cli = { path: "/code/cli/def", login: "ann@x" };
  assert.deepEqual(pageStart("/", undefined, cli, "abc", open), { done: true, to: "/code/cli/def" });
  assert.deepEqual(pageStart("/", undefined, cli, null, tabs({})), { done: false });
  assert.deepEqual(pageStart("/", undefined, cli, "abc", tabs({ "ann@x": ["abc"] })), {
    done: true,
    to: "/code/cli/abc",
  });
});

void test("with no shared page the window goes to the shown tab when it is open, else stands, and never waits", () => {
  const open = tabs({ "ann@x": ["abc"] });
  assert.deepEqual(pageStart("/flow", "/flow", undefined, "abc", open), { done: true, to: "/code/cli/abc" });
  assert.deepEqual(pageStart("/", undefined, undefined, null, open), { done: true });
  assert.deepEqual(pageStart("/flow", "/flow", undefined, null, open), { done: true });
  assert.deepEqual(pageStart("/flow", "/flow", undefined, "abc", tabs({})), { done: true });
  assert.deepEqual(pageStart("/tickets", "/flow", undefined, "abc", open), { done: true });
});
