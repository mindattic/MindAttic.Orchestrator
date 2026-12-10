// The composer's @ file mentions and slash command menu (M.ORCH-T3675): when the popup opens and closes, what picking a
// row inserts, how commands are filtered, and how keys route while the popup is open. Run only when the owner asks:
// npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatCommand } from "../src/shared/chat-contract.ts";
import {
  commandPicker,
  commandText,
  completionTrigger,
  filterCommands,
  insertCompletion,
  mentionText,
  moveActive,
  triggerKey,
} from "../src/renderer/chat/composer/caret.ts";
import { composerKeyAction, type ComposerKey, type ComposerKeyState } from "../src/renderer/chat/composer/keys.ts";

function key(name: string, extra: Partial<ComposerKey> = {}): ComposerKey {
  return { key: name, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, isComposing: false, ...extra };
}

function state(extra: Partial<ComposerKeyState> = {}): ComposerKeyState {
  return { draft: "hello", running: false, disabledReason: null, lastMessage: "earlier", popupRows: 3, ...extra };
}

const commands: ChatCommand[] = [
  { name: "compact", description: "Summarise the conversation", argumentHint: "" },
  { name: "model", description: "Switch the model", argumentHint: "[name]" },
  { name: "review", description: "Review a pull request", argumentHint: "" },
  { name: "permissions", description: "Manage tool permissions", argumentHint: "" },
];

void test("@ at the start of a word opens a mention with the word typed so far", () => {
  assert.deepEqual(completionTrigger("look at @src/ma", 15), { kind: "mention", start: 8, end: 15, query: "src/ma" });
  assert.deepEqual(completionTrigger("@", 1), { kind: "mention", start: 0, end: 1, query: "" });
});

void test("@ inside a word, or a caret past the word, opens nothing", () => {
  assert.equal(completionTrigger("me@example.com", 14), null);
  assert.equal(completionTrigger("@src done", 9), null);
  assert.equal(completionTrigger("@src ", 5), null);
  assert.equal(completionTrigger("", 0), null);
});

void test("a mention's end runs to the end of its word when the caret is inside it", () => {
  assert.deepEqual(completionTrigger("see @srcfile now", 7), { kind: "mention", start: 4, end: 12, query: "sr" });
});

void test("/ at the start opens the command menu until a space", () => {
  assert.deepEqual(completionTrigger("/", 1), { kind: "slash", start: 0, end: 1, query: "" });
  assert.deepEqual(completionTrigger("/com", 4), { kind: "slash", start: 0, end: 4, query: "com" });
  assert.equal(completionTrigger("/compact now", 12), null);
  assert.equal(completionTrigger("see /com", 8), null);
});

void test("commands are filtered by name prefix, then name, then description, keeping their order", () => {
  assert.deepEqual(
    filterCommands(commands, "").map((c) => c.name),
    ["compact", "model", "review", "permissions"],
  );
  assert.deepEqual(
    filterCommands(commands, "RE").map((c) => c.name),
    ["review"],
  );
  assert.deepEqual(
    filterCommands(commands, "e").map((c) => c.name),
    ["model", "review", "permissions", "compact"],
  );
  assert.deepEqual(
    filterCommands(commands, "model").map((c) => c.name),
    ["model"],
  );
  assert.deepEqual(
    filterCommands(commands, "pull").map((c) => c.name),
    ["review"],
  );
  assert.deepEqual(filterCommands(commands, "zzz"), []);
});

void test("picking inserts the path or command and a space, replacing the trigger's word", () => {
  const draft = "look at @src/ma please";
  const trigger = completionTrigger(draft, 15);
  assert.ok(trigger);
  assert.deepEqual(insertCompletion(draft, trigger, mentionText("src/main.ts")), {
    text: "look at @src/main.ts please",
    caret: 21,
  });
  const end = completionTrigger("@sr", 3);
  assert.ok(end);
  assert.deepEqual(insertCompletion("@sr", end, mentionText("src")), { text: "@src ", caret: 5 });
  const slash = completionTrigger("/rev", 4);
  assert.ok(slash);
  assert.deepEqual(insertCompletion("/rev", slash, commandText("review")), { text: "/review ", caret: 8 });
});

void test("a path with whitespace is quoted as one mention", () => {
  assert.equal(mentionText("docs/My Notes.md"), '@"docs/My Notes.md"');
  assert.equal(mentionText("docs/a.md"), "@docs/a.md");
  assert.equal(commandText("/help"), "/help");
});

void test("model and permissions open this page's pickers; other commands are sent as typed", () => {
  assert.equal(commandPicker("model"), "model");
  assert.equal(commandPicker("/permissions"), "mode");
  assert.equal(commandPicker("compact"), null);
});

void test("the highlight wraps at either end", () => {
  assert.equal(moveActive(0, -1, 3), 2);
  assert.equal(moveActive(2, 1, 3), 0);
  assert.equal(moveActive(1, 1, 3), 2);
  assert.equal(moveActive(0, 1, 0), 0);
});

void test("a closed popup's trigger is named by kind and start", () => {
  assert.equal(triggerKey(completionTrigger("a @b", 4)), "mention:2");
  assert.equal(triggerKey(null), null);
});

void test("while the popup is open Up and Down move, Enter and Tab pick, Esc closes it", () => {
  assert.equal(composerKeyAction(key("ArrowUp"), state()), "popupUp");
  assert.equal(composerKeyAction(key("ArrowDown"), state()), "popupDown");
  assert.equal(composerKeyAction(key("Enter"), state()), "popupPick");
  assert.equal(composerKeyAction(key("Tab"), state()), "popupPick");
  assert.equal(composerKeyAction(key("Escape"), state()), "popupClose");
});

void test("Esc with the popup open closes it rather than interrupting the turn", () => {
  assert.equal(composerKeyAction(key("Escape"), state({ running: true })), "popupClose");
  assert.equal(composerKeyAction(key("Escape"), state({ running: true, popupRows: 0 })), "interrupt");
});

void test("with the popup closed or empty the composer's own keys apply", () => {
  assert.equal(composerKeyAction(key("Enter"), state({ popupRows: 0 })), "send");
  assert.equal(composerKeyAction(key("ArrowUp"), state({ draft: "", popupRows: undefined })), "recall");
  assert.equal(composerKeyAction(key("Tab", { shiftKey: true }), state()), "cycleMode");
  assert.equal(composerKeyAction(key("Enter", { shiftKey: true }), state()), "default");
});

void test("an IME's Enter never picks", () => {
  assert.equal(composerKeyAction(key("Enter", { isComposing: true }), state()), "default");
});
