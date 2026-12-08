// The phone layout's breakpoints, compact toggle, touch keys and say row (M.ORCH-T3728). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  COMPACT_BELOW,
  COMPACT_HYSTERESIS,
  phoneBarRows,
  phoneLayout,
  sayInputs,
  touchKeys,
  touchSequence,
  wantsCompact,
} from "../src/renderer/shell/compact.ts";
import { registerShownTerminal, shownTerminal } from "../src/renderer/shell/shownTerminal.ts";

void test("the layout switches at WPF's breakpoints", () => {
  assert.equal(wantsCompact(COMPACT_BELOW - 1, 600, false), true);
  assert.equal(wantsCompact(COMPACT_BELOW, 600, false), false);
  assert.equal(wantsCompact(900, 1600, false), true, "portrait under 1000");
  assert.equal(wantsCompact(1000, 1600, false), false);
  assert.equal(wantsCompact(1400, 900, false), false);
});

void test("leaving the phone layout takes the hysteresis, and a zero size keeps it as it is", () => {
  assert.equal(wantsCompact(COMPACT_BELOW + COMPACT_HYSTERESIS - 1, 600, true), true);
  assert.equal(wantsCompact(COMPACT_BELOW + COMPACT_HYSTERESIS, 600, true), false);
  assert.equal(wantsCompact(0, 0, true), true);
  assert.equal(wantsCompact(0, 0, false), false);
});

void test("Compact layout turns the phone layout on at any width", () => {
  assert.equal(phoneLayout(false, true), true);
  assert.equal(phoneLayout(true, false), true);
  assert.equal(phoneLayout(false, false), false);
});

void test("each touch key sends the bytes its key would", () => {
  assert.deepEqual(
    touchKeys.map((k) => k.name),
    ["esc", "tab", "shift-tab", "up", "down", "left", "right", "ctrl-c", "enter", "voice"],
  );
  assert.ok(touchKeys.every((k) => touchSequence(k.name) !== undefined));
  assert.equal(touchSequence("shift-tab"), "\x1b[Z");
  assert.equal(touchSequence("CTRL-C"), "\x03");
  assert.equal(touchSequence("voice"), "/voice\r");
  assert.equal(touchSequence("f13"), undefined);
});

void test("Send pastes the box and presses Enter; an empty box just Enter", () => {
  assert.deepEqual(sayInputs("  hello  ", false), ["hello", "\r"]);
  assert.deepEqual(sayInputs("a\nb", true), ["\x1b[200~a\rb\x1b[201~", "\r"]);
  assert.deepEqual(sayInputs("   ", true), ["\r"]);
});

void test("the shown terminal is the last one registered until it leaves", () => {
  const first = { input: () => undefined, bracketed: () => false };
  const second = { input: () => undefined, bracketed: () => true };
  const leaveFirst = registerShownTerminal(first);
  const leaveSecond = registerShownTerminal(second);
  leaveFirst();
  assert.equal(shownTerminal(), second);
  leaveSecond();
  assert.equal(shownTerminal(), undefined);
});

void test("the bottom bar holds the CLI rows on Code only and the area tabs everywhere (M.ORCH-T3902)", () => {
  assert.deepEqual(phoneBarRows("code"), { cli: true, areas: true });
  assert.deepEqual(phoneBarRows("tickets"), { cli: false, areas: true });
  assert.deepEqual(phoneBarRows("flow"), { cli: false, areas: true });
  assert.deepEqual(phoneBarRows(undefined), { cli: true, areas: true });
});
