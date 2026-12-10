// The chat page's transcript reducer folds ChatHost's events into rows (M.ORCH-T3665). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatBlockBody, ChatEventBody, ChatTranscriptEvent } from "../src/shared/chat-contract.ts";
import {
  buildTranscript,
  emptyTranscript,
  noteSent,
  reduceTranscript,
  type Transcript,
  type TranscriptItem,
  type TurnBlock,
} from "../src/renderer/chat/model/transcript.ts";

/** A ChatHost event stream: the bodies given seqs from 1 in order. */
function fixture(...bodies: (ChatEventBody | ChatBlockBody)[]): ChatTranscriptEvent[] {
  return bodies.map((body, i) => ({ ...body, chatId: "c1", seq: i + 1, at: "2026-12-10T00:00:00.000Z" }));
}

/** The transcript's row at `at`, failing when there is none or it is another kind. */
function item<K extends TranscriptItem["kind"]>(t: Transcript, at: number, kind: K): Extract<TranscriptItem, { kind: K }> {
  const row = t.items[at];
  assert.ok(row?.kind === kind, `row ${String(at)} is not ${kind}`);
  return row as Extract<TranscriptItem, { kind: K }>;
}

/** The assistant turn at row `at`'s block `index`, failing when it is another type. */
function block<T extends TurnBlock["type"]>(t: Transcript, at: number, index: number, type: T): Extract<TurnBlock, { type: T }> {
  const b = item(t, at, "assistant").blocks[index];
  assert.ok(b?.type === type, `block ${String(index)} is not ${type}`);
  return b as Extract<TurnBlock, { type: T }>;
}

const usage = { input: 10, output: 20, cacheRead: 0, cacheCreation: 0 };

const oneTurn = fixture(
  { kind: "session.init", sdkSessionId: "s1", model: "opus", tools: [], slashCommands: [], permissionMode: "default", cwd: "D:\\x" },
  { kind: "turn.start", turnId: "t1", userMessageId: "m1" },
  { kind: "thinking.delta", blockId: "b0", text: "hmm", parentToolUseId: null },
  { kind: "block.end", blockId: "b0" },
  { kind: "text.delta", blockId: "b1", text: "Hel", parentToolUseId: null },
  { kind: "text.delta", blockId: "b1", text: "lo", parentToolUseId: null },
  { kind: "block.end", blockId: "b1" },
  { kind: "tool.input.delta", toolUseId: "u1", name: "Read", partialJson: '{"file' },
  { kind: "tool.input.delta", toolUseId: "u1", name: "Read", partialJson: '_path":"a"}' },
  { kind: "tool.use", toolUseId: "u1", name: "Read", input: { file_path: "a" }, parentToolUseId: null },
  { kind: "tool.result", toolUseId: "u1", isError: false, content: "body", truncated: false, parentToolUseId: null },
  { kind: "turn.end", turnId: "t1", usage, costUsd: 0.01, durationMs: 1200, stopReason: "end_turn" },
);

void test("a turn becomes a user card, an assistant turn with its blocks in order, and a footer", () => {
  const t = buildTranscript(oneTurn, noteSent(emptyTranscript, "m1", "hi"));
  assert.equal(t.model, "opus");
  assert.equal(t.streaming, false);
  assert.deepEqual(t.items.map((i) => i.kind), ["user", "assistant", "footer"]);
  assert.deepEqual(t.items[0], { kind: "user", key: "u:m1", messageId: "m1", text: "hi" });
  assert.deepEqual(item(t, 1, "assistant").blocks.map((b) => b.type), ["thinking", "text", "tool"]);
  assert.deepEqual(block(t, 1, 1, "text"), { type: "text", id: "b1", text: "Hello", done: true });
  const tool = block(t, 1, 2, "tool");
  assert.equal(tool.partialJson, '{"file_path":"a"}');
  assert.deepEqual(tool.input, { file_path: "a" });
  assert.deepEqual(tool.result, { isError: false, content: "body", truncated: false });
  assert.equal(item(t, 2, "footer").costUsd, 0.01);
});

void test("streaming is on between turn.start and turn.end", () => {
  assert.equal(buildTranscript(oneTurn.slice(0, 5)).streaming, true);
});

void test("a message's text sent after its turn started fills its card; an unknown one stays null", () => {
  const started = buildTranscript(oneTurn.slice(0, 2));
  assert.deepEqual(started.items[0], { kind: "user", key: "u:m1", messageId: "m1", text: null });
  assert.equal(item(noteSent(started, "m1", "late"), 0, "user").text, "late");
});

void test("a queued message's text names its card when its turn starts", () => {
  const t = buildTranscript(
    fixture(
      { kind: "queue.changed", pending: [{ messageId: "m2", text: "queued", attachmentCount: 0 }] },
      { kind: "queue.changed", pending: [] },
      { kind: "turn.start", turnId: "t2", userMessageId: "m2" },
    ),
  );
  assert.equal(item(t, 0, "user").text, "queued");
  assert.deepEqual(t.queue, []);
});

void test("compacted blocks from a replay are whole and done; repeated seqs change nothing", () => {
  const events = fixture(
    { kind: "turn.start", turnId: "t1", userMessageId: null },
    { kind: "text.block", blockId: "b1", text: "All of it", parentToolUseId: null },
  );
  const t = buildTranscript(events);
  assert.deepEqual(t.items.map((i) => i.kind), ["assistant"]);
  const repeated = events[1];
  assert.ok(repeated);
  assert.equal(reduceTranscript(t, repeated), t);
  assert.deepEqual(item(t, 0, "assistant").blocks, [{ type: "text", id: "b1", text: "All of it", done: true }]);
});

void test("subagent blocks stay out of the chat's own turn", () => {
  const t = buildTranscript(
    fixture(
      { kind: "turn.start", turnId: "t1", userMessageId: null },
      { kind: "text.delta", blockId: "b9", text: "inner", parentToolUseId: "u1" },
      { kind: "tool.use", toolUseId: "u9", name: "Bash", input: {}, parentToolUseId: "u1" },
    ),
  );
  assert.deepEqual(item(t, 0, "assistant").blocks, []);
});

void test("a subagent's tool calls and results sit under its Task card", () => {
  const t = buildTranscript(
    fixture(
      { kind: "turn.start", turnId: "t1", userMessageId: null },
      { kind: "tool.use", toolUseId: "u1", name: "Task", input: { description: "d", prompt: "p" }, parentToolUseId: null },
      { kind: "text.delta", blockId: "b9", text: "inner", parentToolUseId: "u1" },
      { kind: "tool.use", toolUseId: "u9", name: "Bash", input: { command: "ls" }, parentToolUseId: "u1" },
      { kind: "tool.result", toolUseId: "u9", isError: true, content: "no", truncated: false, parentToolUseId: "u1" },
      { kind: "tool.result", toolUseId: "u1", isError: false, content: "done", truncated: false, parentToolUseId: null },
    ),
  );
  assert.deepEqual(item(t, 0, "assistant").blocks.map((b) => b.type), ["tool"]);
  const task = block(t, 0, 0, "tool");
  assert.deepEqual(task.result, { isError: false, content: "done", truncated: false });
  assert.deepEqual(task.children, [
    { type: "tool", id: "u9", name: "Bash", input: { command: "ls" }, partialJson: "", result: { isError: true, content: "no", truncated: false }, children: [] },
  ]);
});

void test("permission and question requests sit in the turn and take their answers", () => {
  const t = buildTranscript(
    fixture(
      { kind: "turn.start", turnId: "t1", userMessageId: null },
      {
        kind: "permission.request",
        requestId: "p1",
        toolUseId: "u1",
        toolName: "Bash",
        input: {},
        suggestions: [],
        title: "Run it?",
        description: null,
        allowAlways: false,
      },
      { kind: "permission.resolved", requestId: "p1", decision: "allow" },
      { kind: "question.request", requestId: "q1", toolUseId: "u2", questions: [] },
      { kind: "question.resolved", requestId: "q1", answers: null },
      { kind: "error", message: "boom", retryable: true },
    ),
  );
  assert.equal(block(t, 0, 0, "permission").decision, "allow");
  assert.equal(block(t, 0, 1, "question").answers, null);
  assert.deepEqual(t.items[1], { kind: "notice", key: "n:6", tone: "error", text: "boom" });
});
