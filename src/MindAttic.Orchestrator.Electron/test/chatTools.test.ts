// Bash output, the todo panel and plan cards (M.ORCH-T3670): ANSI colours become styled runs, todos read their state,
// and the plan's buttons answer its permission request. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatPermissionRespondParams } from "../src/shared/chat-contract.ts";
import { todoCounts, todoRows } from "../src/renderer/chat/model/todos.ts";
import { paletteColor, parseAnsi, plainStyle } from "../src/renderer/chat/tools/ansi.ts";
import { answerPlan, KEEP_PLANNING_MESSAGE } from "../src/renderer/chat/tools/plan.ts";
import { bashOutcome } from "../src/renderer/chat/tools/summaries.ts";

const ESC = "\u001b";

void test("SGR colours and attributes become styled runs", () => {
  const spans = parseAnsi(`ok ${ESC}[1;31merror${ESC}[0m done ${ESC}[92mbright${ESC}[39m`);
  assert.deepEqual(
    spans.map((s) => s.text),
    ["ok ", "error", " done ", "bright"],
  );
  assert.equal(spans[0]?.style, plainStyle);
  assert.deepEqual(spans[1]?.style, { ...plainStyle, fg: "var(--orch-ansi-1)", bold: true });
  assert.equal(spans[2]?.style, plainStyle);
  assert.equal(spans[3]?.style.fg, "var(--orch-ansi-10)");
});

void test("256-colour and true-colour codes resolve to rgb", () => {
  const spans = parseAnsi(`${ESC}[38;5;196mred${ESC}[48;2;1;2;3mbg`);
  assert.equal(spans[0]?.style.fg, paletteColor(196));
  assert.equal(paletteColor(196), "rgb(255, 0, 0)");
  assert.equal(paletteColor(232), "rgb(8, 8, 8)");
  assert.equal(spans[1]?.style.bg, "rgb(1, 2, 3)");
});

void test("other escapes are dropped and markup stays text", () => {
  const spans = parseAnsi(`${ESC}]0;title${ESC}\\${ESC}[2K<b>&amp;</b>${ESC}[?25l`);
  assert.deepEqual(spans, [{ text: "<b>&amp;</b>", style: plainStyle }]);
});

void test("a Bash result's badge reads its exit code or interruption", () => {
  assert.equal(bashOutcome(null), null);
  assert.deepEqual(bashOutcome({ isError: false, content: "hi" }), { kind: "exit", code: 0 });
  assert.deepEqual(bashOutcome({ isError: true, content: "Exit code 2\nnope" }), { kind: "exit", code: 2 });
  assert.deepEqual(bashOutcome({ isError: true, content: "[Request interrupted by user for tool use]" }), { kind: "interrupted" });
});

void test("todos read pending, in progress (activeForm) and completed", () => {
  const rows = todoRows([
    { content: "Build", status: "completed", activeForm: "Building" },
    { content: "Test", status: "in_progress", activeForm: "Testing" },
    { content: "Ship", status: "pending", activeForm: "Shipping" },
    { content: "Odd", status: "weird", activeForm: "" },
  ]);
  assert.deepEqual(rows, [
    { state: "completed", label: "Build" },
    { state: "in_progress", label: "Testing" },
    { state: "pending", label: "Ship" },
    { state: "pending", label: "Odd" },
  ]);
  assert.deepEqual(todoCounts(rows), { total: 4, completed: 1, inProgress: 1, pending: 2 });
});

void test("Approve allows the plan's request and Keep planning denies it with a message", async () => {
  const sent: ChatPermissionRespondParams[] = [];
  const respond = (params: ChatPermissionRespondParams) => {
    sent.push(params);
    return Promise.resolve({});
  };
  await answerPlan(respond, "c1", "p1", true);
  await answerPlan(respond, "c1", "p1", false, "  split step 2  ");
  await answerPlan(respond, "c1", "p1", false);
  assert.deepEqual(sent, [
    { chatId: "c1", requestId: "p1", decision: "allow" },
    { chatId: "c1", requestId: "p1", decision: "deny", message: "split step 2" },
    { chatId: "c1", requestId: "p1", decision: "deny", message: KEEP_PLANNING_MESSAGE },
  ]);
});
