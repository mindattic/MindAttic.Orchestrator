// Thinking blocks (M.ORCH-T3667): a collapsed row with the time thought, live while it streams and fixed after
// block.end, the same from a replay's compacted block; the row's open state is kept per block. Run only when the owner
// asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatBlockBody, ChatEventBody, ChatTranscriptEvent } from "../src/shared/chat-contract.ts";
import {
  formatElapsed,
  isThinkingExpanded,
  setThinkingExpanded,
  thinkingLabel,
} from "../src/renderer/chat/blocks/thinking.ts";
import { buildTranscript, type ThinkingBlock, type Transcript } from "../src/renderer/chat/model/transcript.ts";

const T0 = Date.parse("2026-12-10T00:00:00.000Z");

/** Events with seqs from 1, each `[secondsAfterT0, body]`. */
function fixture(...timed: [number, ChatEventBody | ChatBlockBody][]): ChatTranscriptEvent[] {
  return timed.map(([seconds, body], i) => ({
    ...body,
    chatId: "c1",
    seq: i + 1,
    at: new Date(T0 + seconds * 1000).toISOString(),
  }));
}

function thinking(t: Transcript): ThinkingBlock {
  const turn = t.items.find((i) => i.kind === "assistant");
  const block = turn?.kind === "assistant" ? turn.blocks[0] : undefined;
  assert.ok(block?.type === "thinking", "the turn's first block is not thinking");
  return block;
}

const start: [number, ChatEventBody] = [0, { kind: "turn.start", turnId: "t1", userMessageId: null }];

void test("a streaming block reads Thinking with the time since it began, ticking with now", () => {
  const t = buildTranscript(
    fixture(
      start,
      [1, { kind: "thinking.delta", blockId: "b0", text: "Let me", parentToolUseId: null }],
      [2, { kind: "thinking.delta", blockId: "b0", text: " see", parentToolUseId: null }],
    ),
  );
  const block = thinking(t);
  assert.equal(block.done, false);
  assert.equal(block.text, "Let me see");
  assert.equal(block.startedAt, T0);
  assert.equal(block.endedAt, null);
  assert.equal(thinkingLabel(block, T0 + 4_000), "Thinking... 4s");
  assert.equal(thinkingLabel(block, T0 + 5_000), "Thinking... 5s");
});

void test("after block.end the row reads Thought for its duration, whatever the time now", () => {
  const block = thinking(
    buildTranscript(
      fixture(
        start,
        [1, { kind: "thinking.delta", blockId: "b0", text: "hmm", parentToolUseId: null }],
        [12, { kind: "block.end", blockId: "b0" }],
        [
          20,
          {
            kind: "turn.end",
            turnId: "t1",
            usage: { input: 1, output: 1, cacheRead: 0, cacheCreation: 0 },
            costUsd: 0,
            durationMs: 20_000,
            stopReason: "end_turn",
          },
        ],
      ),
    ),
  );
  assert.equal(block.done, true);
  assert.equal(block.endedAt, T0 + 12_000);
  assert.equal(thinkingLabel(block, T0 + 99_000), "Thought for 12s");
});

void test("a replay's compacted block has the same duration as the live one", () => {
  const block = thinking(
    buildTranscript(
      fixture(start, [12, { kind: "thinking.block", blockId: "b0", text: "hmm", parentToolUseId: null }]),
    ),
  );
  assert.equal(block.done, true);
  assert.equal(thinkingLabel(block, 0), "Thought for 12s");
});

void test("a block the turn ended without block.end ends with the turn", () => {
  const block = thinking(
    buildTranscript(
      fixture(
        start,
        [1, { kind: "thinking.delta", blockId: "b0", text: "hmm", parentToolUseId: null }],
        [
          7,
          {
            kind: "turn.end",
            turnId: "t1",
            usage: { input: 1, output: 1, cacheRead: 0, cacheCreation: 0 },
            costUsd: 0,
            durationMs: 7_000,
            stopReason: "end_turn",
          },
        ],
      ),
    ),
  );
  assert.equal(thinkingLabel(block, 0), "Thought for 7s");
});

void test("elapsed time reads in seconds, then minutes and seconds", () => {
  assert.equal(formatElapsed(-50), "0s");
  assert.equal(formatElapsed(400), "0s");
  assert.equal(formatElapsed(59_400), "59s");
  assert.equal(formatElapsed(65_000), "1m 05s");
});

void test("a block is collapsed until opened, and stays as the person left it", () => {
  assert.equal(isThinkingExpanded("c1", "b0"), false);
  setThinkingExpanded("c1", "b0", true);
  assert.equal(isThinkingExpanded("c1", "b0"), true);
  assert.equal(isThinkingExpanded("c2", "b0"), false);
  setThinkingExpanded("c1", "b0", false);
  assert.equal(isThinkingExpanded("c1", "b0"), false);
});
