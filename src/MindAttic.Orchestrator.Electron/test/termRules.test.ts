// The terminal page's paste, copy and key rules and the /term relay's wire (M.ORCH-T3729). Run only when the owner
// asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  copyChord,
  droppedPathsText,
  isKeptChord,
  isShiftInsert,
  pastedLineCount,
  pasteNeedsConfirm,
  pastePayload,
  type KeyChord,
} from "../src/renderer/terminal/termRules.ts";
import { chunkBytes, parseHostText, readTermParams, termFirstFrame } from "../src/shared/termWire.ts";

const key = (key: string, mods: Partial<Omit<KeyChord, "key">> = {}): KeyChord => ({
  key,
  ctrlKey: false,
  shiftKey: false,
  altKey: false,
  metaKey: false,
  ...mods,
});

void test("a paste sends line breaks as CR, bracketed when the CLI asked", () => {
  assert.equal(pastePayload("a\r\nb\nc", false), "a\rb\rc");
  assert.equal(pastePayload("a\nb", true), "\u001b[200~a\rb\u001b[201~");
  assert.equal(pastePayload("", true), "");
});

void test("paste markers inside the text are dropped so the bracket can't end early", () => {
  assert.equal(pastePayload("x\u001b[201~rm -rf\u001b[200~", true), "\u001b[200~xrm -rf\u001b[201~");
});

void test("several lines ask first only while bracketed paste is off", () => {
  assert.equal(pasteNeedsConfirm("one line", false), false);
  assert.equal(pasteNeedsConfirm("one line\n", false), false);
  assert.equal(pasteNeedsConfirm("a\nb", false), true);
  assert.equal(pasteNeedsConfirm("a\r\nb", true), false);
  assert.equal(pastedLineCount("a\r\nb\rc\n"), 3);
});

void test("dropped files type their full paths, quoted when a shell would split or read them", () => {
  assert.equal(droppedPathsText(["C:\\a\\b.txt"]), "C:\\a\\b.txt");
  assert.equal(droppedPathsText(["C:\\My Files\\b.txt", "D:\\x&y.md"]), '"C:\\My Files\\b.txt" "D:\\x&y.md"');
  assert.equal(droppedPathsText([undefined, "C:\\a", ""]), "C:\\a");
  assert.equal(droppedPathsText([]), "");
});

void test("plain Ctrl+C copies and Ctrl+X cuts; other chords go to the CLI", () => {
  assert.equal(copyChord(key("c", { ctrlKey: true })), "copy");
  assert.equal(copyChord(key("X", { ctrlKey: true })), "cut");
  assert.equal(copyChord(key("c", { ctrlKey: true, shiftKey: true })), undefined);
  assert.equal(copyChord(key("c", { ctrlKey: true, altKey: true })), undefined);
  assert.equal(copyChord(key("c")), undefined);
});

void test("Shift+Insert pastes", () => {
  assert.equal(isShiftInsert(key("Insert", { shiftKey: true })), true);
  assert.equal(isShiftInsert(key("Insert", { shiftKey: true, ctrlKey: true })), false);
  assert.equal(isShiftInsert(key("Insert")), false);
});

void test("the dashboard keeps its chords; every other key is the CLI's", () => {
  for (const kept of [
    key("Tab", { ctrlKey: true }),
    key("Tab", { ctrlKey: true, shiftKey: true }),
    key("ArrowLeft", { ctrlKey: true }),
    key("ArrowRight", { ctrlKey: true }),
    key("j", { ctrlKey: true }),
    key("F5"),
    key("F2"),
    key("B", { ctrlKey: true, shiftKey: true }),
    key("=", { ctrlKey: true }),
    key("-", { ctrlKey: true }),
    key("0", { ctrlKey: true }),
  ]) {
    assert.equal(isKeptChord(kept), true, kept.key);
  }
  for (const cli of [
    key("Tab"),
    key("ArrowLeft"),
    key("ArrowLeft", { ctrlKey: true, shiftKey: true }),
    key("Escape"),
    key("c", { ctrlKey: true }),
    key("F5", { ctrlKey: true }),
    key("F2", { shiftKey: true }),
    key("b", { ctrlKey: true }),
    key("0"),
    key("-", { ctrlKey: true, altKey: true }),
    key("j"),
  ]) {
    assert.equal(isKeptChord(cli), false, cli.key);
  }
});

void test("host text messages parse; others are ignored", () => {
  assert.deepEqual(parseHostText('{"type":"resize","cols":120,"rows":30}'), { type: "resize", cols: 120, rows: 30 });
  assert.deepEqual(parseHostText('{"type":"resize","cols":80,"rows":24,"owned":false}'), {
    type: "resize",
    cols: 80,
    rows: 24,
    owned: false,
  });
  assert.deepEqual(parseHostText('{"type":"exit","code":3}'), { type: "exit", code: 3 });
  assert.equal(parseHostText('{"type":"title","text":"x"}'), undefined);
  assert.equal(parseHostText("not json"), undefined);
});

void test("open requests are checked before Main opens a socket", () => {
  assert.deepEqual(readTermParams({ sessionId: "s", cols: 80, rows: 24 }), { sessionId: "s", cols: 80, rows: 24 });
  assert.equal(readTermParams({ sessionId: "", cols: 80, rows: 24 }), undefined);
  assert.equal(readTermParams({ sessionId: "s", cols: 0, rows: 24 }), undefined);
  assert.equal(readTermParams("s"), undefined);
  assert.deepEqual(JSON.parse(termFirstFrame("t", { sessionId: "s", cols: 80, rows: 24 })), {
    token: "t",
    sessionId: "s",
    cols: 80,
    rows: 24,
  });
  assert.throws(() => termFirstFrame("t", { sessionId: "s" }));
});

void test("input over 64 KB goes as several messages in order", () => {
  const bytes = new Uint8Array(150 * 1024).map((_, i) => i % 251);
  const chunks = chunkBytes(bytes);
  assert.deepEqual(
    chunks.map((chunk) => chunk.byteLength),
    [65536, 65536, 22528],
  );
  assert.deepEqual(Uint8Array.from(chunks.flatMap((chunk) => [...chunk])), bytes);
  assert.deepEqual(chunkBytes(new Uint8Array(0)), []);
});
