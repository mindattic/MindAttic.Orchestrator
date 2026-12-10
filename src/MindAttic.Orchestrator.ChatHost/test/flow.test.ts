import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import type { SDKMessage } from "@anthropic-ai/claude-agent-sdk";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { defaultFlowIntervalMs, FlowReporter } from "../src/flow.js";
import type { Logger } from "../src/log.js";
import type { FlowReport, FlowReported } from "../src/protocol/chat-rpc.js";
import type { ChatQuery, QueryFn } from "../src/sessions/ChatSession.js";
import { SessionManager, type ChatFlow } from "../src/sessions/SessionManager.js";
import { ChatIndex } from "../src/store/ChatIndex.js";
import { TranscriptStore } from "../src/store/TranscriptStore.js";

const quiet: Logger = { log: () => undefined, info: () => undefined, warn: () => undefined, error: () => undefined };

const zero: ChatFlow = { chatsOpen: 0, turnsRunning: 0, heldMessages: 0, waitingAsks: 0, eventsTotal: 0, messagesTotal: 0 };

describe("FlowReporter", () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  function reporter(counts: () => ChatFlow, answer: (report: FlowReport) => Promise<FlowReported>, log: Logger = quiet) {
    const reports: FlowReport[] = [];
    const flow = new FlowReporter({
      counts,
      report: (report) => {
        reports.push(report);
        return answer(report);
      },
      log,
      now: () => new Date("2026-12-10T00:00:00Z"),
    });
    return { flow, reports };
  }

  it("reports at once, then only when the counts change, at most once per interval", async () => {
    let counts = zero;
    const { flow, reports } = reporter(() => counts, () => Promise.resolve({ intervalMs: 500 }));
    flow.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(reports).toEqual([{ ...zero, atUtc: "2026-12-10T00:00:00.000Z" }]);
    expect(flow.intervalMs).toBe(500);

    await vi.advanceTimersByTimeAsync(2000);
    expect(reports).toHaveLength(1);

    counts = { ...zero, chatsOpen: 1 };
    await vi.advanceTimersByTimeAsync(499);
    counts = { ...zero, chatsOpen: 1, eventsTotal: 3 };
    expect(reports).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(reports).toHaveLength(2);
    expect(reports[1]?.eventsTotal).toBe(3);
    flow.stop();
  });

  it("waits the default interval until UiHost answers", async () => {
    let counts = zero;
    const { flow, reports } = reporter(() => counts, () => Promise.reject(new Error("refused")));
    flow.start();
    await vi.advanceTimersByTimeAsync(0);
    counts = { ...zero, chatsOpen: 2 };
    await vi.advanceTimersByTimeAsync(defaultFlowIntervalMs - 1);
    expect(reports).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(reports).toHaveLength(2);
    flow.stop();
  });

  it("keeps trying a refused report at the interval and logs it once", async () => {
    const warn = vi.fn();
    let refuse = true;
    const { flow, reports } = reporter(
      () => zero,
      () => (refuse ? Promise.reject(new Error("1006")) : Promise.resolve({ intervalMs: 1000 })),
      { ...quiet, warn },
    );
    flow.start();
    await vi.advanceTimersByTimeAsync(defaultFlowIntervalMs * 3);
    expect(reports).toHaveLength(4);
    expect(warn).toHaveBeenCalledTimes(1);

    refuse = false;
    await vi.advanceTimersByTimeAsync(defaultFlowIntervalMs);
    expect(reports).toHaveLength(5);
    await vi.advanceTimersByTimeAsync(5000);
    expect(reports).toHaveLength(5);
    flow.stop();
  });

  it("stops reporting once stopped", async () => {
    let n = 0;
    const { flow, reports } = reporter(() => ({ ...zero, eventsTotal: n++ }), () => Promise.resolve({ intervalMs: 100 }));
    flow.start();
    await vi.advanceTimersByTimeAsync(250);
    flow.stop();
    const sent = reports.length;
    await vi.advanceTimersByTimeAsync(1000);
    expect(reports).toHaveLength(sent);
  });
});

describe("SessionManager.flow", () => {
  const dirs: string[] = [];
  afterEach(() => {
    for (const dir of dirs.splice(0)) fs.rmSync(dir, { recursive: true, force: true });
  });

  /** A query that takes its prompt and never answers, so a turn once started keeps running. */
  const queryFn: QueryFn = ({ prompt }) => {
    const taken: unknown[] = [];
    void (async () => {
      for await (const message of prompt) taken.push(message);
    })();
    return {
      [Symbol.asyncIterator]: () => ({ next: () => new Promise<IteratorResult<SDKMessage>>(() => undefined) }),
      close: () => undefined,
      interrupt: () => Promise.resolve(),
    } as unknown as ChatQuery;
  };

  it("counts chats, running turns, held messages and messages sent", async () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "chathost-flow-"));
    dirs.push(dir);
    const chats = new SessionManager({
      queryFn,
      launchEnv: () => Promise.resolve({ claudeExe: "claude.exe", cwd: "", env: {}, billing: "subscription", settingSources: [] }),
      log: quiet,
      imagesDir: path.join(dir, "images"),
      transcripts: new TranscriptStore(dir, quiet),
      index: new ChatIndex(path.join(dir, "chats.json"), quiet),
      emit: () => undefined,
    });
    expect(chats.flow()).toEqual(zero);

    const { chatId } = await chats.create({ login: "", cwd: dir });
    await chats.send({ chatId, text: "one" });
    await chats.send({ chatId, text: "two" });
    const flow = chats.flow();
    expect(flow.chatsOpen).toBe(1);
    expect(flow.turnsRunning).toBe(1);
    expect(flow.heldMessages).toBe(1);
    expect(flow.waitingAsks).toBe(0);
    expect(flow.messagesTotal).toBe(1);
    expect(flow.eventsTotal).toBeGreaterThan(0);
    await chats.closeAll();
  });
});
