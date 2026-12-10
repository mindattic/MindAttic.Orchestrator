// What the window reports for presence (M.ORCH-T4057). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { presenceReport } from "../src/renderer/shell/presence.ts";
import type { TabsSlice } from "../src/renderer/notices/toastBridge.ts";

const tabs = {
  logins: [
    { login: "a@example.com", tabs: [{ id: "s1" }, { id: "s2" }] },
    { login: "b@example.com", tabs: [{ id: "c1" }] },
  ],
} as unknown as TabsSlice;

void test("a CLI's route reports that tab shown and every tab open, with the last input", () => {
  assert.deepEqual(presenceReport("#/code/cli/s2", tabs, Date.parse("2026-12-08T12:00:00Z")), {
    shown: "s2",
    open: ["s1", "s2", "c1"],
    lastInputAt: "2026-12-08T12:00:00.000Z",
  });
});

void test("another page, an unknown tab or no tabs show none", () => {
  assert.equal(presenceReport("#/tickets", tabs, 0).shown, undefined);
  assert.equal(presenceReport("#/code/cli/gone", tabs, 0).shown, undefined);
  assert.deepEqual(presenceReport("#/code/cli/s1", undefined, 0).open, []);
});

void test("a chat's tab is reported by its chatId beside the terminal tabs (M.ORCH-T4688)", () => {
  const withChat = {
    logins: [{ login: "a@example.com", tabs: [{ id: "s1", kind: "terminal" }, { id: "chat-7f3a", kind: "chat" }] }],
  } as unknown as TabsSlice;
  assert.deepEqual(presenceReport("#/code/cli/chat-7f3a", withChat, 0), {
    shown: "chat-7f3a",
    open: ["s1", "chat-7f3a"],
    lastInputAt: "1970-01-01T00:00:00.000Z",
  });
});
