// A CliLite chat's own window (M.ORCH-T5351, T5352): its title marker, the solo-chat route's chat id and the ids Main opens.
// Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { CHAT_WINDOWS_MAX, SOLO_CHAT_ROUTE, chatIdsOf, chatWindowKey, chatWindowMarker, chatWindowTitle, chatWindowTitleFor, soloChatOf, soloChatRoute } from "../src/shared/chatWindow.ts";

void test("a chat's window title carries its marker, and its key and route name the chat", () => {
  assert.equal(chatWindowMarker("abc-1"), "[chat:abc-1]");
  assert.ok(chatWindowTitle("abc-1").includes(chatWindowMarker("abc-1")));
  assert.equal(chatWindowKey("abc-1"), "chat:abc-1");
  assert.equal(soloChatRoute("a b"), `${SOLO_CHAT_ROUTE}?chat=a%20b`);
});

void test("the solo-chat route gives its chat id, with or without the leading hash", () => {
  assert.equal(soloChatOf("#/solo-chat?chat=abc-1"), "abc-1");
  assert.equal(soloChatOf("/solo-chat?chat=a.b_c:d"), "a.b_c:d");
  assert.equal(soloChatOf(`#${soloChatRoute("x:1")}`), "x:1");
});

void test("any other route, a missing chat or a malformed id gives none", () => {
  assert.equal(soloChatOf(""), undefined);
  assert.equal(soloChatOf("#/"), undefined);
  assert.equal(soloChatOf("#/other?chat=abc"), undefined);
  assert.equal(soloChatOf("#/solo-chat"), undefined);
  assert.equal(soloChatOf("#/solo-chat?chat="), undefined);
  assert.equal(soloChatOf("#/solo-chat?chat=a%20b"), undefined);
  assert.equal(soloChatOf("#/solo-chat?chat=a/b"), undefined);
  assert.equal(soloChatOf(`#/solo-chat?chat=${"a".repeat(101)}`), undefined);
  assert.equal(soloChatOf(`#/solo-chat?chat=${"a".repeat(100)}`), "a".repeat(100));
});

void test("chat ids keep only well-formed strings, each once, in order", () => {
  assert.deepEqual(chatIdsOf(["a", "b", "a", "c"]), ["a", "b", "c"]);
  assert.deepEqual(chatIdsOf(["a", 1, null, undefined, {}, "", "bad id", "x/y", "ok-2"]), ["a", "ok-2"]);
});

void test("anything but a list gives no ids", () => {
  assert.deepEqual(chatIdsOf(undefined), []);
  assert.deepEqual(chatIdsOf(null), []);
  assert.deepEqual(chatIdsOf("abc"), []);
  assert.deepEqual(chatIdsOf({ 0: "a", length: 1 }), []);
});

void test("at most 64 chat ids are opened, the first 64 distinct ones", () => {
  assert.equal(CHAT_WINDOWS_MAX, 64);
  const many = Array.from({ length: 100 }, (_, i) => `c${String(i)}`);
  const ids = chatIdsOf([...many, ...many]);
  assert.equal(ids.length, 64);
  assert.deepEqual(ids, many.slice(0, 64));
  const withBad = chatIdsOf(["!", ...many]);
  assert.equal(withBad.length, 64);
  assert.equal(withBad[0], "c0");
});

// M.ORCH-T5516: the page names the window with its state and repo; the marker UiHost finds it by always follows.
void test("the window title keeps the chat's marker after the page's title", () => {
  assert.equal(chatWindowTitleFor("c1", "◑ Prose"), "◑ Prose [chat:c1]");
  assert.equal(chatWindowTitleFor("c1", "  "), chatWindowTitle("c1"));
});
