// The prompt compose box (M.ORCH-T3735). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { TabsSlice } from "../src/renderer/notices/toastBridge.ts";
import {
  base64Of,
  canSend,
  chatSendMissing,
  composeTargets,
  focusesBox,
  insertPlaceholders,
  sendResultText,
  sendsOnKey,
  splitTargets,
} from "../src/renderer/prompts/compose.ts";

const tab = (id: string, kind: "terminal" | "chat", repo: string | null) => ({
  id, kind, title: id, status: "idle" as const, color: null, order: "a", node: null, provider: null, repo,
});
const tabs: TabsSlice = {
  logins: [
    { login: "a@example.com", tabs: [tab("term-1", "terminal", "MindAttic.Orchestrator"), tab("chat-2", "chat", null)] },
    { login: "b@example.com", tabs: [tab("term-3", "terminal", "MindAttic.Tickets")] },
  ],
  pendingMoves: [],
};

void test("targeting lists every terminal and chat CLI of every login", () => {
  assert.deepEqual(composeTargets(tabs), [
    { id: "term-1", label: "MindAttic.Orchestrator Â· a@example.com", kind: "terminal" },
    { id: "chat-2", label: "chat-2 Â· a@example.com", kind: "chat" },
    { id: "term-3", label: "MindAttic.Tickets Â· b@example.com", kind: "terminal" },
  ]);
  assert.deepEqual(composeTargets(undefined), []);
});

void test("an image paste puts numbered placeholders over the selection", () => {
  assert.deepEqual(insertPlaceholders("look here", 5, 9, 1, 1), { text: "look [Image #1]", caret: 15 });
  assert.deepEqual(insertPlaceholders("ab", 1, 1, 3, 2), { text: "a[Image #3] [Image #4]b", caret: 23 });
});

void test("a waiting CLI focuses the box when it is a target, or any while none is chosen", () => {
  assert.equal(focusesBox(["term-1"], new Set(["term-1"])), true);
  assert.equal(focusesBox(["term-3"], new Set(["term-1"])), false);
  assert.equal(focusesBox(["term-3"], new Set()), true);
  assert.equal(focusesBox([], new Set()), false);
});

void test("Enter sends a non-blank draft and Shift+Enter is a newline", () => {
  assert.equal(sendsOnKey({ key: "Enter", shiftKey: false }), true);
  assert.equal(sendsOnKey({ key: "Enter", shiftKey: true }), false);
  assert.equal(sendsOnKey({ key: "Enter", shiftKey: false, isComposing: true }), false);
  assert.equal(canSend("  \n"), false);
  assert.equal(canSend("go"), true);
});

void test("Send queues on the chosen terminal CLIs and says what it did; chat CLIs wait on chat.send", async () => {
  const all = [
    { id: "term-1", label: "A · x", kind: "terminal" as const },
    { id: "chat-1", label: "B · x", kind: "chat" as const },
    { id: "term-2", label: "C · x", kind: "terminal" as const },
  ];
  assert.deepEqual(splitTargets(new Set(["term-2", "chat-1", "term-1"]), all), { terminals: ["term-1", "term-2"], chats: ["chat-1"] });
  assert.equal(sendResultText({ queued: ["term-1"], problems: [] }, 0), "Queued on 1 CLI.");
  assert.equal(sendResultText({ queued: ["term-1", "term-2"], problems: [] }, 1), `Queued on 2 CLIs. ${chatSendMissing}`);
  assert.equal(sendResultText({ queued: [], problems: ["The prompt is blank."] }, 0), "The prompt is blank.");
  assert.equal(await base64Of(new Blob([new Uint8Array([1, 2, 3])])), "AQID");
});
