// The chat composer's keys and queue (M.ORCH-T3673): Enter sends, Shift+Enter is a newline, Esc interrupts only a
// running turn, Up recalls the last message into an empty box, an IME's Enter never sends; queued chips' labels and the
// per-chat draft. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  canSend,
  composerDisabledReason,
  composerKeyAction,
  getDraft,
  historyMatch,
  lastMessage,
  queueChipLabel,
  setDraft,
  type ComposerKey,
  type ComposerKeyState,
} from "../src/renderer/chat/composer/keys.ts";
import type { TranscriptItem } from "../src/renderer/chat/model/transcript.ts";

function key(name: string, extra: Partial<ComposerKey> = {}): ComposerKey {
  return { key: name, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, isComposing: false, ...extra };
}

function state(extra: Partial<ComposerKeyState> = {}): ComposerKeyState {
  return { draft: "hello", running: false, disabledReason: null, lastMessage: "earlier", ...extra };
}

void test("Enter sends a draft with text", () => {
  assert.equal(composerKeyAction(key("Enter"), state()), "send");
});

void test("Enter while a turn runs still sends, for ChatHost to queue", () => {
  assert.equal(composerKeyAction(key("Enter"), state({ running: true })), "send");
});

void test("Enter on an empty or blank draft is swallowed", () => {
  assert.equal(composerKeyAction(key("Enter"), state({ draft: "" })), "block");
  assert.equal(composerKeyAction(key("Enter"), state({ draft: "  \n " })), "block");
});

void test("Enter is swallowed while ChatHost is disconnected", () => {
  assert.equal(composerKeyAction(key("Enter"), state({ disabledReason: "ChatHost is not running" })), "block");
});

void test("Shift+Enter leaves the textarea its newline", () => {
  assert.equal(composerKeyAction(key("Enter", { shiftKey: true }), state()), "default");
});

void test("an IME's Enter never sends", () => {
  assert.equal(composerKeyAction(key("Enter", { isComposing: true }), state()), "default");
});

void test("Esc interrupts a running turn and does nothing when idle", () => {
  assert.equal(composerKeyAction(key("Escape"), state({ running: true })), "interrupt");
  assert.equal(composerKeyAction(key("Escape"), state({ running: false })), "default");
});

void test("Up recalls the last message only into an empty box", () => {
  assert.equal(composerKeyAction(key("ArrowUp"), state({ draft: "" })), "recall");
  assert.equal(composerKeyAction(key("ArrowUp"), state({ draft: "typing" })), "default");
  assert.equal(composerKeyAction(key("ArrowUp"), state({ draft: "", lastMessage: null })), "default");
});

void test("canSend needs text and a connection", () => {
  assert.equal(canSend("hi", null), true);
  assert.equal(canSend(" ", null), false);
  assert.equal(canSend("hi", "down"), false);
});

void test("the composer is disabled with a reason unless the connection is open", () => {
  assert.equal(composerDisabledReason("open"), null);
  for (const s of ["idle", "connecting", "reconnecting", "down"] as const) assert.ok(composerDisabledReason(s));
});

void test("the last message is the newest queued one, else the newest sent card with text", () => {
  const items: TranscriptItem[] = [
    { kind: "user", key: "u1", messageId: "m1", text: "first", images: [] },
    { kind: "user", key: "u2", messageId: "m2", text: "second", images: [] },
    { kind: "user", key: "u3", messageId: "m3", text: null, images: [] },
    { kind: "notice", key: "n1", tone: "info", text: "note" },
  ];
  assert.equal(lastMessage(items, []), "second");
  assert.equal(lastMessage(items, [{ messageId: "q1", text: "queued", attachmentCount: 0 }]), "queued");
  assert.equal(lastMessage([], []), null);
});

void test("a queued chip shows the first line, cut, with attachments counted", () => {
  assert.equal(queueChipLabel({ messageId: "q", text: "do it", attachmentCount: 0 }), "do it");
  assert.equal(queueChipLabel({ messageId: "q", text: "line one\nline two", attachmentCount: 0 }), "line one ...");
  assert.equal(queueChipLabel({ messageId: "q", text: "x".repeat(80), attachmentCount: 0 }, 10), "xxxxxxx...");
  assert.equal(queueChipLabel({ messageId: "q", text: "see", attachmentCount: 2 }), "see (+2 attachments)");
});

void test("each chat keeps its own draft", () => {
  setDraft("a", "draft a");
  setDraft("b", "draft b");
  assert.equal(getDraft("a"), "draft a");
  assert.equal(getDraft("b"), "draft b");
  setDraft("a", "");
  assert.equal(getDraft("a"), "");
});

// M.ORCH-T5511: Alt+V pastes the clipboard's image, as Claude Code's Alt+V; never with another modifier or while disconnected.
void test("Alt+V pastes the clipboard's image", () => {
  assert.equal(composerKeyAction(key("v", { altKey: true }), state()), "pasteImage");
  assert.equal(composerKeyAction(key("V", { altKey: true }), state()), "pasteImage");
});

void test("Alt+V does nothing with another modifier or while disconnected", () => {
  assert.equal(composerKeyAction(key("v", { altKey: true, ctrlKey: true }), state()), "default");
  assert.equal(composerKeyAction(key("v", { altKey: true, shiftKey: true }), state()), "default");
  assert.equal(composerKeyAction(key("v"), state()), "default");
  assert.equal(composerKeyAction(key("v", { altKey: true }), state({ disabledReason: "Disconnected" })), "default");
});

// M.ORCH-T5510: Ctrl+C clears a non-empty box as Claude Code's does, but copies when text is selected.
void test("Ctrl+C clears the draft when nothing is selected", () => {
  assert.equal(composerKeyAction(key("c", { ctrlKey: true }), state({ draft: "half a thought" })), "clearDraft");
});

void test("Ctrl+C copies a selection, and does nothing in an empty box", () => {
  assert.equal(composerKeyAction(key("c", { ctrlKey: true }), state({ draft: "text", selection: true })), "default");
  assert.equal(composerKeyAction(key("c", { ctrlKey: true }), state({ draft: "" })), "default");
  assert.equal(composerKeyAction(key("c", { ctrlKey: true, shiftKey: true }), state({ draft: "text" })), "default");
});

// M.ORCH-T5518: Ctrl+R searches earlier prompts; plain R types.
void test("Ctrl+R searches the prompt history", () => {
  assert.equal(composerKeyAction(key("r", { ctrlKey: true }), state({})), "searchHistory");
  assert.equal(composerKeyAction(key("r"), state({})), "default");
  assert.equal(composerKeyAction(key("r", { ctrlKey: true, shiftKey: true }), state({})), "default");
});

// M.ORCH-T5519: Esc twice on an empty box rewinds; once, or with text, or while running, it doesn't.
void test("a second Esc soon after the first, on an empty box, rewinds", () => {
  assert.equal(composerKeyAction(key("Escape"), state({ draft: "", escapeAgoMs: 300 })), "rewind");
  assert.equal(composerKeyAction(key("Escape"), state({ draft: "" })), "default");
  assert.equal(composerKeyAction(key("Escape"), state({ draft: "", escapeAgoMs: 5000 })), "default");
  assert.equal(composerKeyAction(key("Escape"), state({ draft: "text", escapeAgoMs: 300 })), "default");
  assert.equal(composerKeyAction(key("Escape"), state({ draft: "", running: true, escapeAgoMs: 300 })), "interrupt");
});

// M.ORCH-T5518: Ctrl+R searches earlier prompts, newest first, each prompt once.
void test("historyMatch finds the newest earlier prompt containing the text, then older ones", () => {
  const history = ["fix the build", "run git status", "Fix the BUILD", "fix the build", "hello"];
  assert.equal(historyMatch(history, "build"), "fix the build");
  assert.equal(historyMatch(history, "build", 1), "Fix the BUILD");
  assert.equal(historyMatch(history, "build", 2), undefined);
  assert.equal(historyMatch(history, ""), "hello");
  assert.equal(historyMatch([], "x"), undefined);
});
