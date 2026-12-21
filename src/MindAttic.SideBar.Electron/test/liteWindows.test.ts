// Every CliLite gets its window as it starts (M.ORCH-T5510): which chats in the chats slice are new Lite chats on this
// machine. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { newLiteChats } from "../src/renderer/sidebar/liteWindows.ts";

const chat = (chatId: string, provider: string | null = "Lite", node: string | null = null) => ({ chatId, provider, node });

void test("a Lite chat on this machine not seen before is new", () => {
  assert.deepEqual(newLiteChats([chat("a"), chat("b")], new Set(["a"])), ["b"]);
});

void test("Claude chats, other engines and other machines' chats are never opened", () => {
  assert.deepEqual(newLiteChats([chat("c", null), chat("k", "Kimi"), chat("p", "Lite", "omni")], new Set()), []);
});

void test("the provider is matched in any case and a missing node is this machine", () => {
  assert.deepEqual(newLiteChats([{ chatId: "x", provider: "lite" }], new Set()), ["x"]);
});
