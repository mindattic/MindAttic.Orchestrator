// A login's tab strip from the tabs slice (M.ORCH-T3725). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { blinkPhase, blinks, broadcastPaused, colourCall, tabColourChoices, loginOfTab, loginTabs, pauseCall, renameCall, watchersLine, type TabEntry, type TabsSlice } from "../src/renderer/tabs/tabStrip.ts";
import { tabBadgeOf } from "../src/renderer/theme/variants.ts";

const tab = (id: string, status: TabEntry["status"], over: Partial<TabEntry> = {}): TabEntry => ({
  id,
  kind: "terminal",
  title: id,
  status,
  color: null,
  order: "a",
  node: null,
  provider: null,
  repo: null,
  ...over,
});

const slice: TabsSlice = {
  logins: [
    { login: "Someone@example.com", tabs: [tab("t1", "busy"), tab("t2", "asking")] },
    { login: "other@example.com", tabs: [tab("t3", "disabled")] },
  ],
  pendingMoves: [],
};

void test("a tab's Change Color offers every swatch, its own checked, then its login's colour (M.ORCH-T4283)", () => {
  const own = tabColourChoices(tab("a", "idle", { color: "#1565c0" }));
  assert.equal(own.length, 13);
  assert.deepEqual(own.filter((c) => c.checked).map((c) => c.colour), ["#1565C0"]);
  const follows = tabColourChoices(tab("a", "idle"));
  assert.deepEqual(follows.filter((c) => c.checked), [{ label: "Follow its login's colour", colour: null, checked: true }]);
});

void test("a swatch is sent as its colour; following the login sends none", () => {
  assert.deepEqual(colourCall("t1", "#1565C0"), { tabId: "t1", colour: "#1565C0" });
  assert.deepEqual(colourCall("t1", null), { tabId: "t1" });
});

void test("each status draws its own badge; disabled draws none", () => {
  for (const status of ["busy", "goal", "asking", "idle", "locked"] as const) assert.equal(tabBadgeOf(tab("a", status).status), `tab-${status}`);
  assert.equal(tabBadgeOf(tab("a", "disabled").status), undefined);
  assert.equal(tabBadgeOf(null), undefined);
});

void test("only a tab waiting on you blinks", () => {
  assert.equal(blinks(tab("a", "asking")), true);
  for (const status of ["idle", "busy", "goal", "locked", "disabled"] as const) assert.equal(blinks(tab("a", status)), false, status);
});

void test("the blink phase is TabBlinker.PhaseOf: stable, in 0..1 and different per tab", () => {
  assert.equal(blinkPhase("t1"), blinkPhase("t1"));
  // FNV-1a 32-bit of "" is 2166136261; mod 1000 is 261.
  assert.equal(blinkPhase(""), 0.261);
  for (const key of ["t1", "t2", "a-long-session-id"]) {
    const phase = blinkPhase(key);
    assert.ok(phase >= 0 && phase < 1, key);
  }
  assert.notEqual(blinkPhase("t1"), blinkPhase("t2"));
});

void test("a tab's login and a login's strip are found, the email's case ignored", () => {
  assert.equal(loginOfTab(slice, "t3")?.login, "other@example.com");
  assert.equal(loginOfTab(slice, "nope"), undefined);
  assert.equal(loginTabs(slice, "someone@example.com")?.tabs.length, 2);
});

void test("Rename sends cmd.tab.rename with the trimmed name, nothing when cancelled or unchanged", () => {
  const t1 = tab("t1", "idle", { title: "Old" });
  assert.deepEqual(renameCall(t1, "  New name "), { tabId: "t1", title: "New name" });
  assert.equal(renameCall(t1, null), undefined);
  assert.equal(renameCall(t1, "Old"), undefined);
  assert.deepEqual(renameCall(t1, ""), { tabId: "t1", title: "" });
});

void test("the broadcast banner names who is watching", () => {
  assert.equal(watchersLine(undefined), undefined);
  assert.equal(watchersLine([]), undefined);
  assert.equal(watchersLine([{ machine: "pc2", name: "Laptop", colour: null }, { machine: "pc3", name: "", colour: null }]), "Being watched on Laptop, pc3");
});

void test("the banner's pause reads the broadcast slice and sends cmd.broadcast.pause (M.ORCH-T4035)", () => {
  assert.equal(broadcastPaused(undefined, "abc"), false);
  assert.equal(broadcastPaused({ pauseAll: false, paused: ["abc"] }, "ABC"), true);
  assert.equal(broadcastPaused({ pauseAll: false, paused: ["abc"] }, "def"), false);
  assert.equal(broadcastPaused({ pauseAll: true, paused: [] }, "def"), true);
  assert.deepEqual(pauseCall("abc", true), { sessionId: "abc", paused: true });
  assert.deepEqual(pauseCall("abc", false), { sessionId: "abc", paused: false });
});
