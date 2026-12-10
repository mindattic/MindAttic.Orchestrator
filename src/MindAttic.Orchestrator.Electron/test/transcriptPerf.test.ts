// A long transcript opens fast and streams in frame batches (M.ORCH-T4695). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { performance } from "node:perf_hooks";
import type { ChatBlockBody, ChatEventBody, ChatTranscriptEvent } from "../src/shared/chat-contract.ts";
import { createFrameBatch } from "../src/renderer/chat/frameBatch.ts";
import { buildTranscript, reduceTranscript } from "../src/renderer/chat/model/transcript.ts";

/** The model side's share of "opens in under a second": folding the whole replay. */
const BUILD_BUDGET_MS = 500;

const usage = { input: 10, output: 20, cacheRead: 0, cacheCreation: 0 };

/** `messages` sent messages, each a turn with thinking, streamed text, a tool call and its result, and a footer. */
function longChat(messages: number): ChatTranscriptEvent[] {
  const bodies: (ChatEventBody | ChatBlockBody)[] = [
    { kind: "session.init", sdkSessionId: "s1", model: "opus", tools: [], slashCommands: [], permissionMode: "default", cwd: "D:\\x" },
  ];
  for (let m = 0; m < messages; m++) {
    const turnId = `t${String(m)}`;
    bodies.push({ kind: "turn.start", turnId, userMessageId: `m${String(m)}` });
    bodies.push({ kind: "thinking.delta", blockId: `${turnId}a`, text: "Considering the request.", parentToolUseId: null });
    bodies.push({ kind: "block.end", blockId: `${turnId}a` });
    for (let d = 0; d < 8; d++)
      bodies.push({ kind: "text.delta", blockId: `${turnId}b`, text: `Word ${String(d)} of the answer, `, parentToolUseId: null });
    bodies.push({ kind: "block.end", blockId: `${turnId}b` });
    bodies.push({ kind: "tool.input.delta", toolUseId: `${turnId}u`, name: "Read", partialJson: '{"file_path":"a.ts"}' });
    bodies.push({ kind: "tool.use", toolUseId: `${turnId}u`, name: "Read", input: { file_path: "a.ts" }, parentToolUseId: null });
    bodies.push({ kind: "tool.result", toolUseId: `${turnId}u`, isError: false, content: "line\n".repeat(40), truncated: false, parentToolUseId: null });
    bodies.push({ kind: "turn.end", turnId, usage, costUsd: 0.01, durationMs: 1200, stopReason: "end_turn" });
  }
  return bodies.map((body, i) => ({ ...body, chatId: "c1", seq: i + 1, at: "2026-12-10T00:00:00.000Z" }));
}

void test("a 5,000-message replay folds in one pass within budget", () => {
  const events = longChat(5000);
  buildTranscript(longChat(50));
  const started = performance.now();
  const t = buildTranscript(events);
  const elapsed = performance.now() - started;
  assert.equal(t.items.length, 15000);
  assert.equal(t.lastSeq, events.length);
  assert.ok(elapsed < BUILD_BUDGET_MS, `buildTranscript took ${elapsed.toFixed(0)} ms, budget ${String(BUILD_BUDGET_MS)} ms`);
});

void test("one pass and event by event fold to the same transcript", () => {
  const events = longChat(20);
  assert.deepEqual(buildTranscript(events), events.reduce(reduceTranscript, buildTranscript([])));
});

void test("a frame's deltas keep every row they did not touch and leave the starting transcript as it was", () => {
  const events = longChat(30);
  const before = buildTranscript(events.slice(0, -5));
  const rows = before.items.slice();
  const after = buildTranscript(events.slice(-5), before);
  assert.deepEqual(before.items, rows);
  assert.equal(before.items.length, rows.length);
  for (let i = 0; i < before.items.length - 1; i++) assert.equal(after.items[i], before.items[i], `row ${String(i)} was rebuilt`);
  assert.notEqual(after.items.at(-1), before.items.at(-1));
});

void test("events already folded change nothing, not even the transcript's identity", () => {
  const events = longChat(3);
  const t = buildTranscript(events);
  assert.equal(buildTranscript(events, t), t);
});

void test("N events in one frame make one flush with all of them in order", () => {
  const frames: (() => void)[] = [];
  const flushes: number[][] = [];
  const batch = createFrameBatch<number>(
    (values) => flushes.push(values),
    (callback) => frames.push(callback),
    () => undefined,
  );
  for (let i = 0; i < 250; i++) batch.add(i);
  assert.equal(frames.length, 1);
  assert.equal(flushes.length, 0);
  frames[0]?.();
  assert.equal(flushes.length, 1);
  assert.deepEqual(flushes[0], Array.from({ length: 250 }, (_, i) => i));
  batch.add(250);
  assert.equal(frames.length, 2);
});

void test("a cancelled batch drops its waiting events and never flushes", () => {
  const frames: (() => void)[] = [];
  const cancelled: number[] = [];
  let flushes = 0;
  const batch = createFrameBatch<number>(
    () => flushes++,
    (callback) => frames.push(callback),
    (handle) => cancelled.push(handle),
  );
  batch.add(1);
  batch.cancel();
  assert.deepEqual(cancelled, [1]);
  assert.equal(flushes, 0);
});
