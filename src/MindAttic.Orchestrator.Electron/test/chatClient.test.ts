// The renderer's ChatHost client resumes a chat from its last seq after a reconnect (M.ORCH-T4681). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { BridgeClient, BridgeConnection, type TransportFactory } from "@mindattic/electron-bridge";
import { FakeHost } from "@mindattic/electron-testing";
import {
  chatEventName,
  type ChatEvent,
  type ChatSubscribeParams,
  type ChatSubscribed,
} from "../src/shared/chat-contract.ts";
import { ChatClient } from "../src/renderer/chat/client.ts";

const chatId = "c1";

const textEvent = (seq: number): ChatEvent => ({
  chatId,
  seq,
  at: "2026-12-10T00:00:00.000Z",
  kind: "text.delta",
  blockId: "b1",
  text: `part ${String(seq)}`,
  parentToolUseId: null,
});

/** A ChatHost stand-in: `chat.subscribe` replays the chat's events from `fromSeq` and logs each call's params. */
function chatHost(): { host: FakeHost; log: ChatEvent[]; subscribes: ChatSubscribeParams[] } {
  const log: ChatEvent[] = [];
  const subscribes: ChatSubscribeParams[] = [];
  const host = new FakeHost({
    name: "Fake.ChatHost",
    methods: {
      "chat.subscribe": (params: ChatSubscribeParams): ChatSubscribed => {
        subscribes.push(params);
        const from = params.fromSeq;
        return {
          events: from === undefined ? [] : log.filter((event) => event.seq >= from),
          nextSeq: log.length + 1,
          permissions: [],
          questions: [],
        };
      },
    },
  });
  return { host, log, subscribes };
}

function emit(host: FakeHost, log: ChatEvent[], seq: number): void {
  const event = textEvent(seq);
  if (!log.some((e) => e.seq === seq)) log.push(event);
  host.emit(chatEventName, { ...event });
}

async function waitFor(check: () => boolean, what: string): Promise<void> {
  const until = Date.now() + 5000;
  while (!check()) {
    if (Date.now() > until) assert.fail(`timed out waiting for ${what}`);
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
}

const transports: Record<string, (host: FakeHost) => Promise<TransportFactory>> = {
  memory: (host) => Promise.resolve(host.memory()),
  loopback: async (host) => (await host.start()).loopback(),
};

for (const [name, transportOf] of Object.entries(transports)) {
  void test(`${name}: a dropped connection resubscribes from the last seq and drops what was already seen`, async () => {
    const { host, log, subscribes } = chatHost();
    const connection = new BridgeConnection(
      new BridgeClient({ transport: await transportOf(host), role: "electron" }),
      { backoff: { initialMs: 1, maxMs: 1, jitter: 0 } },
    );
    const chats = new ChatClient(connection);
    try {
      await chats.start();
      const seen: number[] = [];
      await chats.subscribe(chatId, (event) => seen.push(event.seq));

      emit(host, log, 1);
      emit(host, log, 2);
      await waitFor(() => seen.length === 2, "the live events");

      host.drop();
      log.push(textEvent(3));
      await waitFor(() => subscribes.length === 2 && seen.length === 3, "the resubscribe");
      assert.deepEqual(subscribes, [{ chatId }, { chatId, fromSeq: 3 }]);

      emit(host, log, 2);
      emit(host, log, 4);
      await waitFor(() => seen.length === 4, "the live event after the resume");
      assert.deepEqual(seen, [1, 2, 3, 4]);
    } finally {
      chats.stop();
      await host.stop();
    }
  });
}

void test("subscribing from a seq replays from it, and an unsubscribed chat gets nothing", async () => {
  const { host, log, subscribes } = chatHost();
  log.push(textEvent(1), textEvent(2), textEvent(3));
  host.mapMethod("chat.unsubscribe", () => ({}));
  const chats = new ChatClient(new BridgeConnection(new BridgeClient({ transport: host.memory(), role: "electron" })));
  try {
    await chats.start();
    const seen: number[] = [];
    const subscription = await chats.subscribe(chatId, (event) => seen.push(event.seq), 2);
    assert.deepEqual(subscribes, [{ chatId, fromSeq: 2 }]);
    assert.equal(subscription.subscribed.nextSeq, 4);
    assert.deepEqual(seen, [2, 3]);

    await subscription.unsubscribe();
    emit(host, log, 4);
    await new Promise((resolve) => setTimeout(resolve, 20));
    assert.deepEqual(seen, [2, 3]);
  } finally {
    chats.stop();
    await host.stop();
  }
});
