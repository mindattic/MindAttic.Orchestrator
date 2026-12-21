// Open CliLite shows each new CliLite's window at once (M.ORCH-T5510): which new chats in the chats slice answer which asks,
// and when an ask is dropped. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { matchNewLiteChats, PENDING_LITE_MS } from "../src/renderer/sidebar/liteWindows.ts";

const ask = (repo: string, login = "a@b.com", askedAt = 1000) => ({ login, repo, askedAt });
const chat = (chatId: string, cwd: string, login = "a@b.com", provider: string | null = "Lite") => ({ chatId, cwd, login, provider });

void test("a new Lite chat in the asked repo on the asked login is opened", () => {
  const result = matchNewLiteChats([ask("Prose")], [chat("c1", "D:\\Projects\\MindAttic\\Prose")], new Set(), 2000);
  assert.deepEqual(result, { open: ["c1"], waiting: [] });
});

void test("a folder path ask matches by its last segment, any case and slash", () => {
  const result = matchNewLiteChats([ask("D:/Projects/MindAttic/prose/")], [chat("c1", "D:\\Projects\\MindAttic\\Prose")], new Set(), 2000);
  assert.deepEqual(result.open, ["c1"]);
});

void test("chats already known, on another login, in another repo or not Lite are never taken", () => {
  const chats = [
    chat("old", "D:/P/Prose"),
    chat("other", "D:/P/Prose", "x@y.com"),
    chat("repo", "D:/P/IdiotProof"),
    chat("claude", "D:/P/Prose", "a@b.com", null),
  ];
  const result = matchNewLiteChats([ask("Prose")], chats, new Set(["old"]), 2000);
  assert.deepEqual(result, { open: [], waiting: [ask("Prose")] });
});

void test("two asks for the same repo take two chats, one each", () => {
  const result = matchNewLiteChats([ask("Prose"), ask("Prose")], [chat("c1", "D:/P/Prose"), chat("c2", "D:/P/Prose")], new Set(), 2000);
  assert.deepEqual(result.open, ["c1", "c2"]);
});

void test("an ask nothing answered is dropped once it is a minute old", () => {
  assert.deepEqual(matchNewLiteChats([ask("Prose")], [], new Set(), 1000 + PENDING_LITE_MS - 1).waiting.length, 1);
  assert.deepEqual(matchNewLiteChats([ask("Prose")], [], new Set(), 1000 + PENDING_LITE_MS).waiting.length, 0);
});
