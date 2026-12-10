// The chat page opens on the newest history page and puts older pages in front (M.ORCH-T4694). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatBlockBody, ChatEventBody, ChatHistory, ChatTranscriptEvent } from "../src/shared/chat-contract.ts";
import {
  anchoredScrollTop,
  nearTop,
  openingCursor,
  prependPage,
  rebuildTranscript,
} from "../src/renderer/chat/model/paging.ts";
import { buildTranscript, emptyTranscript, noteSent } from "../src/renderer/chat/model/transcript.ts";

const usage = { input: 1, output: 2, cacheRead: 0, cacheCreation: 0 };

function chat(turns: number): ChatTranscriptEvent[] {
  const bodies: (ChatEventBody | ChatBlockBody)[] = [];
  for (let m = 0; m < turns; m++) {
    const turnId = `t${String(m)}`;
    bodies.push({ kind: "turn.start", turnId, userMessageId: `m${String(m)}` });
    bodies.push({ kind: "text.block", blockId: `${turnId}b`, text: `Answer ${String(m)}`, parentToolUseId: null });
    bodies.push({ kind: "turn.end", turnId, usage, costUsd: 0.01, durationMs: 10, stopReason: "end_turn" });
  }
  return bodies.map((body, i) => ({ ...body, chatId: "c1", seq: i + 1, at: "2026-12-10T00:00:00.000Z" }));
}

/** chat.history over `all`: the newest `limit` below `beforeSeq`. */
function history(all: ChatTranscriptEvent[], limit: number, beforeSeq?: number): ChatHistory {
  const before = beforeSeq === undefined ? all : all.filter((e) => e.seq < beforeSeq);
  const start = Math.max(0, before.length - limit);
  return { events: before.slice(start), hasMore: start > 0 };
}

void test("paging in every older page rebuilds to the full replay", () => {
  const all = chat(10);
  let cursor = openingCursor(history(all, 7));
  let retained = all.filter((e) => e.seq >= cursor.beforeSeq);
  let t = noteSent(buildTranscript(retained), "m0", "hello");
  while (cursor.hasMore) {
    const next = prependPage(retained, cursor, history(all, 7, cursor.beforeSeq));
    retained = next.events;
    cursor = next.cursor;
    t = rebuildTranscript(retained, t);
  }
  assert.deepEqual(retained, all);
  assert.deepEqual(t, noteSent(buildTranscript(all), "m0", "hello"));
});

void test("a chat without a transcript opens from seq 1 with nothing older", () => {
  assert.deepEqual(openingCursor({ events: [], hasMore: false }), { beforeSeq: 1, hasMore: false });
  assert.equal(rebuildTranscript([], emptyTranscript).items.length, 0);
});

void test("the scroll keeps its gap to the bottom and asks near the top", () => {
  assert.equal(anchoredScrollTop(500, 2000), 1500);
  assert.equal(anchoredScrollTop(500, 300), 0);
  assert.ok(nearTop(100));
  assert.ok(!nearTop(1000));
});
