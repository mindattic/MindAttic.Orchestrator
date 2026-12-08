// The prompt queue panel's reorder, step and image captions (M.ORCH-T3734), its keys' item and its row menu (M.ORCH-T4175). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { chosenItem, dropIndex, editedText, imageLabel, queueMenu, queueTitle, stepIndex, type QueuedPrompt } from "../src/renderer/prompts/promptQueue.ts";

const item = (id: string, isSending = false): QueuedPrompt => ({
  id,
  text: `prompt ${id}`,
  order: id,
  by: "someone",
  at: "2026-12-08T00:00:00Z",
  state: isSending ? "sending" : "queued",
  isSending,
  node: null,
  images: [],
});

const items = [item("a", true), item("b"), item("c"), item("d")];

void test("a drop before or after a row gives the dragged item's index among the others", () => {
  assert.equal(dropIndex(items, { keys: ["d"], target: "b", position: "before" }), 1);
  assert.equal(dropIndex(items, { keys: ["b"], target: "d", position: "after" }), 3);
  assert.equal(dropIndex(items, { keys: ["b"], target: "c", position: "after" }), 2);
});

void test("a drop that moves nothing, or drags a sending item, reorders nothing", () => {
  assert.equal(dropIndex(items, { keys: ["c"], target: "b", position: "after" }), undefined);
  assert.equal(dropIndex(items, { keys: ["c"], target: "c", position: "before" }), undefined);
  assert.equal(dropIndex(items, { keys: ["a"], target: "d", position: "after" }), undefined);
});

void test("Alt+Up and Alt+Down step one place and stop at either end", () => {
  assert.equal(stepIndex(items, "c", -1), 1);
  assert.equal(stepIndex(items, "c", 1), 3);
  assert.equal(stepIndex(items, "d", 1), undefined);
  assert.equal(stepIndex(items, "a", 1), undefined);
});

void test("an image's caption is its type and size", () => {
  assert.equal(imageLabel({ sha256: "ff", ext: ".png", bytes: 34_816 }), "PNG · 34 KB");
  assert.equal(imageLabel({ sha256: "ff", ext: "jpg", bytes: 10 }), "JPG · 1 KB");
});

void test("a queue is titled by its CLI tab, else its session id", () => {
  const tabs = {
    logins: [{ login: "me@example.com", tabs: [{ id: "s1", kind: "terminal" as const, title: "Repo", status: "idle" as const, color: null, order: "a", node: null, provider: null, repo: null }] }],
    pendingMoves: [],
  };
  assert.equal(queueTitle("s1", tabs), "Repo · me@example.com");
  assert.equal(queueTitle("s2", tabs), "s2");
});

void test("the keys act on the selected item, and on none while it is being sent or nothing is selected", () => {
  assert.equal(chosenItem(items, "c")?.id, "c");
  assert.equal(chosenItem(items, "a"), undefined);
  assert.equal(chosenItem(items, undefined), undefined);
  assert.equal(chosenItem(items, "gone"), undefined);
});

void test("a row's menu is Edit (F2) and Cancel (Del), Cancel off while the item is being sent", () => {
  const [edit, cancel] = queueMenu(item("b"));
  assert.deepEqual([edit?.label, edit?.accelerator, cancel?.label, cancel?.accelerator], ["Edit", "F2", "Cancel", "Delete"]);
  assert.equal(cancel?.enabled, true);
  assert.equal(queueMenu(item("a", true))[1]?.enabled, false);
});

void test("Edit is on while the item may still change, and off while it is being sent", () => {
  assert.equal(queueMenu(item("b"))[0]?.enabled, true);
  assert.equal(queueMenu(item("a", true))[0]?.enabled, false);
});

void test("an edit sends the new text, and nothing when it is blank or unchanged", () => {
  assert.equal(editedText(item("b"), "prompt b, reworded"), "prompt b, reworded");
  assert.equal(editedText(item("b"), "prompt b"), undefined);
  assert.equal(editedText(item("b"), "  "), undefined);
});
