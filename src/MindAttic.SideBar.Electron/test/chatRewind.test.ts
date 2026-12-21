// Double-Esc's rewind on the page (M.ORCH-T5519): a transcript.rewound event cuts the transcript at the prompt it names,
// in a one-pass replay and one event at a time alike. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatBlockBody, ChatEventBody, ChatTranscriptEvent } from "../src/shared/chat-contract.ts";
import { buildTranscript, emptyTranscript, reduceTranscript } from "../src/renderer/chat/model/transcript.ts";

const usage = { input: 1, output: 2, cacheRead: 0, cacheCreation: 0 };

function events(bodies: (ChatEventBody | ChatBlockBody)[]): ChatTranscriptEvent[] {
  return bodies.map((body, i) => ({ ...body, chatId: "c1", seq: i + 1, at: "2026-12-21T00:00:00.000Z" }));
}

function turns(n: number): (ChatEventBody | ChatBlockBody)[] {
  const out: (ChatEventBody | ChatBlockBody)[] = [];
  for (let m = 0; m < n; m++) {
    const turnId = `t${String(m)}`;
    out.push({ kind: "turn.start", turnId, userMessageId: `m${String(m)}` });
    out.push({ kind: "text.block", blockId: `${turnId}b`, text: `Answer ${String(m)}`, parentToolUseId: null });
    out.push({ kind: "turn.end", turnId, usage, costUsd: 0, durationMs: 1, stopReason: "end_turn" });
  }
  return out;
}

const userIds = (items: readonly { kind: string; messageId?: string }[]) => items.filter((i) => i.kind === "user").map((i) => i.messageId);

void test("a rewind cuts the transcript at the prompt it names", () => {
  const t = buildTranscript(events([...turns(3), { kind: "transcript.rewound", userMessageId: "m1", sdkSessionId: "s" }]));
  assert.deepEqual(userIds(t.items), ["m0"]);
  assert.equal(t.items.length, 2);
});

void test("one event at a time cuts the same way", () => {
  const all = events([...turns(3), { kind: "transcript.rewound", userMessageId: "m2", sdkSessionId: "s" }]);
  const t = all.reduce(reduceTranscript, emptyTranscript);
  assert.deepEqual(userIds(t.items), ["m0", "m1"]);
});

void test("a rewind to the first prompt empties the transcript, and later turns follow it", () => {
  const t = buildTranscript(
    events([...turns(2), { kind: "transcript.rewound", userMessageId: "m0", sdkSessionId: null }, { kind: "turn.start", turnId: "t9", userMessageId: "m9" }]),
  );
  assert.deepEqual(userIds(t.items), ["m9"]);
});

void test("a rewind naming a prompt the page doesn't hold cuts nothing", () => {
  const t = buildTranscript(events([...turns(2), { kind: "transcript.rewound", userMessageId: "elsewhere", sdkSessionId: "s" }]));
  assert.deepEqual(userIds(t.items), ["m0", "m1"]);
});
