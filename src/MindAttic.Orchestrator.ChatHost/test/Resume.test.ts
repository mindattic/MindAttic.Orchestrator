import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import type { Options, SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Logger } from "../src/log.js";
import type { ChatEvent } from "../src/protocol/chat-events.js";
import type { ChatLaunch } from "../src/protocol/chat-rpc.js";
import type { ChatQuery, QueryFn } from "../src/sessions/ChatSession.js";
import { SessionManager } from "../src/sessions/SessionManager.js";
import { ChatIndex, type ChatIndexEntry } from "../src/store/ChatIndex.js";
import { TranscriptStore } from "../src/store/TranscriptStore.js";

const log: Logger = { log: () => undefined, info: () => undefined, warn: () => undefined, error: () => undefined };

const launch: ChatLaunch = { claudeExe: "claude.exe", cwd: "", env: {}, billing: "subscription", settingSources: [] };

type Step = { message: SDKMessage } | { end: true } | { error: Error };

/** A query that answers what the test feeds it and records the messages put on its prompt. */
class FakeQuery {
  readonly options: Options;
  readonly sent: SDKUserMessage[] = [];
  readonly #steps: Step[] = [];
  #wake: (() => void) | undefined;

  constructor(prompt: AsyncIterable<SDKUserMessage>, options: Options) {
    this.options = options;
    void (async () => {
      for await (const message of prompt) this.sent.push(message);
    })();
  }

  init(sessionId: string): void {
    this.#push({
      message: { type: "system", subtype: "init", session_id: sessionId, model: "claude", tools: [], slash_commands: [], permissionMode: "default", cwd: "C:/repo" } as unknown as SDKMessage,
    });
  }

  end(): void {
    this.#push({ end: true });
  }

  fail(error: Error): void {
    this.#push({ error });
  }

  #push(step: Step): void {
    this.#steps.push(step);
    this.#wake?.();
  }

  async *messages(): AsyncGenerator<SDKMessage, void> {
    for (;;) {
      const step = this.#steps.shift();
      if (step === undefined) {
        await new Promise<void>((resolve) => (this.#wake = resolve));
        continue;
      }
      if ("end" in step) return;
      if ("error" in step) throw step.error;
      yield step.message;
    }
  }

  get query(): ChatQuery {
    return {
      [Symbol.asyncIterator]: () => this.messages(),
      close: () => undefined,
      interrupt: () => Promise.resolve(),
      setPermissionMode: () => Promise.resolve(undefined),
      setModel: () => Promise.resolve(),
      supportedModels: () => Promise.resolve([]),
      supportedCommands: () => Promise.resolve([]),
    } as unknown as ChatQuery;
  }
}

const dirs: string[] = [];

afterEach(() => {
  for (const dir of dirs.splice(0)) fs.rmSync(dir, { recursive: true, force: true });
});

function setup(seed?: { entry: ChatIndexEntry; transcript: readonly object[] }) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "chathost-resume-"));
  dirs.push(dir);
  const indexFile = path.join(dir, "chats.json");
  if (seed !== undefined) {
    fs.writeFileSync(indexFile, JSON.stringify([seed.entry]), "utf8");
    fs.writeFileSync(path.join(dir, `${seed.entry.chatId}.jsonl`), seed.transcript.map((r) => `${JSON.stringify(r)}\n`).join(""), "utf8");
  }
  const queries: FakeQuery[] = [];
  const queryFn: QueryFn = ({ prompt, options }) => {
    const fake = new FakeQuery(prompt, options);
    queries.push(fake);
    return fake.query;
  };
  const events: ChatEvent[] = [];
  const index = new ChatIndex(indexFile, log);
  const manager = new SessionManager({
    queryFn,
    launchEnv: () => Promise.resolve(launch),
    log,
    imagesDir: path.join(dir, "images"),
    transcripts: new TranscriptStore(dir, log),
    index,
    emit: (event) => events.push(event),
  });
  const onDisk = async (): Promise<ChatIndexEntry[]> => {
    await index.flush();
    return JSON.parse(fs.readFileSync(indexFile, "utf8")) as ChatIndexEntry[];
  };
  return { manager, queries, events, index, onDisk };
}

const chatId = "chat-1";
const at = "2026-12-10T00:00:00.000Z";
const openEntry: ChatIndexEntry = {
  chatId,
  login: "",
  cwd: "C:/repo",
  title: "repo",
  sdkSessionId: "sdk-old",
  model: null,
  permissionMode: "default",
  createdAt: at,
  updatedAt: at,
  closedAt: null,
};
const transcript = [
  { chatId, seq: 1, at, kind: "session.init", sdkSessionId: "sdk-old", model: "claude", tools: [], slashCommands: [], permissionMode: "default", cwd: "C:/repo" },
  { chatId, seq: 2, at, kind: "turn.start", turnId: "t1", userMessageId: null },
  { chatId, seq: 5, at, kind: "text.block", blockId: "b1", text: "Hi", parentToolUseId: null },
];

async function restored() {
  const context = setup({ entry: openEntry, transcript });
  await context.manager.restore();
  await context.manager.subscribe({ chatId }, "page");
  return context;
}

describe("Resume", () => {
  it("restores an open chat from chats.json with no query until a message needs one, its seqs continuing the transcript", async () => {
    const { manager, queries } = await restored();
    expect(manager.list()).toEqual([expect.objectContaining({ chatId, title: "repo", sdkSessionId: "sdk-old", state: "idle" })]);
    expect(queries).toHaveLength(0);
    const subscribed = await manager.subscribe({ chatId, fromSeq: 1 }, "page");
    expect(subscribed.nextSeq).toBe(6);
    expect(subscribed.events.map((e) => e.seq)).toEqual([1, 2, 5]);
  });

  it("resumes the kept session on the next send and says session.resumed before session.init", async () => {
    const { manager, queries, events } = await restored();
    await manager.send({ chatId, text: "Go on" });
    expect(queries).toHaveLength(1);
    expect(queries[0]?.options.resume).toBe("sdk-old");
    queries[0]?.init("sdk-old");
    await vi.waitFor(() => {
      expect(events.some((e) => e.kind === "session.init")).toBe(true);
    });
    expect(events.map((e) => e.kind)).toEqual(["session.resumed", "session.init"]);
    expect(events[0]).toMatchObject({ seq: 6, sdkSessionId: "sdk-old" });
    expect(events[1]?.seq).toBe(7);
  });

  it.each([
    ["ends", (q: FakeQuery) => { q.end(); }],
    ["throws", (q: FakeQuery) => { q.fail(new Error("No conversation found")); }],
  ])("sends the message to a fresh query when the resumed one %s before its session starts", async (_how, stop) => {
    const { manager, queries, events, index } = await restored();
    const { messageId } = await manager.send({ chatId, text: "Go on" });
    const first = queries[0];
    if (first === undefined) throw new Error("No query started");
    stop(first);
    await vi.waitFor(() => {
      expect(queries).toHaveLength(2);
    });
    expect(events.filter((e) => e.kind === "session.resumeFailed")).toHaveLength(1);
    expect(events.some((e) => e.kind === "turn.end")).toBe(false);
    const fresh = queries[1];
    expect(fresh?.options.resume).toBeUndefined();
    await vi.waitFor(() => {
      expect(fresh?.sent.map((m) => m.uuid)).toEqual([messageId]);
    });
    expect(index.get(chatId)?.sdkSessionId).toBeNull();
    fresh?.init("sdk-new");
    await vi.waitFor(() => {
      expect(events.at(-1)).toMatchObject({ kind: "session.init", sdkSessionId: "sdk-new" });
    });
    expect(events.some((e) => e.kind === "session.resumed")).toBe(false);
  });

  it("renames a chat in chats.json and says title.changed", async () => {
    const { manager, events, onDisk } = await restored();
    manager.rename({ chatId, title: "Release notes" });
    expect(events.at(-1)).toMatchObject({ kind: "title.changed", title: "Release notes" });
    expect((await onDisk())[0]?.title).toBe("Release notes");
    expect(manager.list()[0]?.title).toBe("Release notes");
  });

  it("titles a chat made without one from its first message's first line, cut to 60 characters", async () => {
    const { manager, onDisk } = setup();
    const { chatId: id } = await manager.create({ login: "", cwd: "C:/repo" });
    const line = "Explain why the dashboard's usage bars stop moving after the five hour window resets";
    await manager.send({ chatId: id, text: `\n  ${line}\nmore detail` });
    const title = `${line.slice(0, 59).trimEnd()}…`;
    expect(title).toHaveLength(60);
    expect((await onDisk()).find((e) => e.chatId === id)?.title).toBe(title);
    await manager.send({ chatId: id, text: "A second message" });
    expect(manager.list()[0]?.title).toBe(title);
  });
});
