import type { Options, SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import { describe, expect, it } from "vitest";
import type { ChatEvent } from "../src/protocol/chat-events.js";
import { billsApiKey, cliLiteKeepsMcp, cliLiteMcpEnvVar, cliLiteQuery, leanOptions } from "../src/engines/cliLite.js";
import type { Logger } from "../src/log.js";
import { ChatSession, type ChatQuery, type QueryFn } from "../src/sessions/ChatSession.js";

// M.ORCH-T5505: CliLite's engine choice (member login vs API key), its lean options, and its after-turn parking (M.ORCH-T5503).

const silent: Logger = { log: () => undefined, info: () => undefined, warn: () => undefined, error: () => undefined };

/** A query that records how it was made and stands in for both engines; never iterated by these tests. */
function recordingQuery(label: string, made: { label: string; options: Options }[]): QueryFn {
  return ({ options }) => {
    made.push({ label, options });
    return {} as ChatQuery;
  };
}

describe("CliLite engine choice", () => {
  const prompt: AsyncIterable<SDKUserMessage> = { [Symbol.asyncIterator]: () => ({ next: () => Promise.resolve({ done: true, value: undefined }) }) };

  it("runs the API key's launch on the Messages engine", () => {
    const made: { label: string; options: Options }[] = [];
    const options: Options = { env: { MINDATTIC_CLAUDE_BILLING: "api" }, mcpServers: { x: { command: "x" } } };
    expect(billsApiKey(options)).toBe(true);
    cliLiteQuery(recordingQuery("api", made), recordingQuery("sdk", made))({ prompt, options });
    expect(made).toEqual([{ label: "api", options }]);
  });

  it("runs a member login's launch on Claude Code through the Agent SDK, made lean", () => {
    const made: { label: string; options: Options }[] = [];
    const options: Options = { env: { MINDATTIC_CLAUDE_BILLING: "login" }, mcpServers: { x: { command: "x" } }, cwd: "D:/repo" };
    expect(billsApiKey(options)).toBe(false);
    cliLiteQuery(recordingQuery("api", made), recordingQuery("sdk", made))({ prompt, options });
    expect(made).toHaveLength(1);
    expect(made[0]?.label).toBe("sdk");
    expect(made[0]?.options).toEqual(leanOptions(options, cliLiteKeepsMcp()));
    expect(made[0]?.options.plugins).toEqual([]);
  });

  it("treats a launch with no billing as a member login", () => {
    expect(billsApiKey({})).toBe(false);
  });
});

describe("leanOptions", () => {
  it("keeps the login's MCP servers when asked and still drops plugins (M.ORCH-T5507)", () => {
    const options: Options = { cwd: "D:/repo", mcpServers: { artifacts: { command: "node" } }, plugins: [{ type: "local", path: "D:/plugin" }] };
    const lean = leanOptions(options, true);
    expect(lean.mcpServers).toEqual({ artifacts: { command: "node" } });
    expect(lean.strictMcpConfig).toBeUndefined();
    expect(lean.plugins).toEqual([]);
  });

  it("drops MCP servers and plugins and keeps everything else", () => {
    const options: Options = {
      cwd: "D:/repo",
      model: "claude-opus-5-5",
      env: { A: "1" },
      settingSources: ["user", "project", "local"],
      mcpServers: { artifacts: { command: "node" } },
      plugins: [{ type: "local", path: "D:/plugin" }],
    };
    const lean = leanOptions(options);
    expect(lean.mcpServers).toEqual({});
    expect(lean.strictMcpConfig).toBe(true);
    expect(lean.plugins).toEqual([]);
    expect(lean.cwd).toBe("D:/repo");
    expect(lean.model).toBe("claude-opus-5-5");
    expect(lean.env).toEqual({ A: "1" });
    expect(lean.settingSources).toEqual(["user", "project", "local"]);
    expect(options.mcpServers).toEqual({ artifacts: { command: "node" } });
  });
});

/** One query the fake engine started: the session it resumed, and whether it was closed (its claude.exe ended). */
interface FakeRun {
  readonly resume: string | undefined;
  /** The rewind's cut and fork (M.ORCH-T5519), when the query resumed up to an entry. */
  readonly resumeSessionAt?: string | undefined;
  readonly forkSession?: boolean | undefined;
  closed: boolean;
}

/** A QueryFn standing in for Claude Code: init, then a result per message, until its input ends or it is closed. */
function fakeEngine(runs: FakeRun[], windDownMs = 0): QueryFn {
  return ({ prompt, options }) => {
    const run: FakeRun = { resume: options.resume, resumeSessionAt: options.resumeSessionAt, forkSession: options.forkSession, closed: false };
    runs.push(run);
    const sessionId = options.resume ?? "session-1";
    let stop: (() => void) | undefined;
    const stopped = new Promise<void>((resolve) => (stop = resolve));
    async function* messages(): AsyncGenerator<SDKMessage> {
      const iterator = prompt[Symbol.asyncIterator]();
      let initSent = false;
      for (;;) {
        const next = await Promise.race([iterator.next(), stopped.then(() => ({ done: true, value: undefined }) as const)]);
        if (next.done || run.closed) {
          // A real claude.exe takes a moment to end after it is closed (M.ORCH-T5520).
          if (windDownMs > 0) await new Promise((resolve) => setTimeout(resolve, windDownMs));
          return;
        }
        if (!initSent) {
          initSent = true;
          yield { type: "system", subtype: "init", session_id: sessionId, model: "fake", tools: [], slash_commands: [], permissionMode: "default", cwd: "D:/repo", apiKeySource: "none" } as unknown as SDKMessage;
        }
        yield {
          type: "result",
          subtype: "success",
          is_error: false,
          duration_ms: 1,
          duration_api_ms: 1,
          num_turns: 1,
          result: "ok",
          stop_reason: "end_turn",
          total_cost_usd: 0,
          usage: { input_tokens: 1, output_tokens: 1, cache_read_input_tokens: 0, cache_creation_input_tokens: 0 },
          modelUsage: {},
          permission_denials: [],
          uuid: "00000000-0000-0000-0000-000000000000",
          session_id: sessionId,
        } as unknown as SDKMessage;
      }
    }
    const iterable = messages();
    return Object.assign(iterable, {
      close: () => {
        run.closed = true;
        stop?.();
      },
      interrupt: () => Promise.resolve(),
      setPermissionMode: () => Promise.resolve(),
      setModel: () => Promise.resolve(),
      supportedModels: () => Promise.resolve([]),
      supportedCommands: () => Promise.resolve([]),
    }) as unknown as ChatQuery;
  };
}

function chat(
  runs: FakeRun[],
  parkAfterTurnMs: number | undefined,
  windDownMs = 0,
): { session: ChatSession; turnEnds: () => number; errors: () => string[] } {
  let ends = 0;
  const errors: string[] = [];
  const session = new ChatSession({
    chatId: "chat-1",
    login: "jordan@example.com",
    cwd: "D:/repo",
    title: "test",
    provider: "Lite",
    parkAfterTurnMs,
    launch: { claudeExe: "claude.exe", cwd: "D:/repo", env: {}, billing: "login", settingSources: ["user"] },
    queryFn: fakeEngine(runs, windDownMs),
    launchEnv: () => Promise.resolve({ claudeExe: "claude.exe", cwd: "D:/repo", env: {}, billing: "login", settingSources: ["user"] }),
    onEvent: (event: ChatEvent) => {
      if (event.kind === "turn.end") ends++;
      if (event.kind === "error") errors.push(event.message);
    },
    log: silent,
  });
  return { session, turnEnds: () => ends, errors: () => errors };
}

const message = (text: string) => ({ content: text, text, attachmentCount: 0 });
const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
async function until(condition: () => boolean, ms = 2000): Promise<void> {
  const deadline = Date.now() + ms;
  while (!condition()) {
    if (Date.now() > deadline) throw new Error("timed out waiting");
    await sleep(5);
  }
}

describe("cliLiteKeepsMcp", () => {
  it("is on unless the setting turns it off", () => {
    expect(cliLiteKeepsMcp({})).toBe(true);
    expect(cliLiteKeepsMcp({ [cliLiteMcpEnvVar]: "1" })).toBe(true);
    for (const off of ["0", "off", " OFF ", "false", "no"]) expect(cliLiteKeepsMcp({ [cliLiteMcpEnvVar]: off })).toBe(false);
  });
});

describe("CliLite after-turn parking", () => {
  it("ends the query parkAfterTurnMs after a turn ends", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds } = chat(runs, 40);
    await session.send(message("hi"));
    await until(() => turnEnds() === 1);
    expect(runs[0]?.closed).toBe(false);
    await until(() => runs[0]?.closed === true);
    session.close();
  });

  it("does not park while a new message arrived before the timer", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds } = chat(runs, 150);
    await session.send(message("one"));
    await until(() => turnEnds() === 1);
    await sleep(60);
    await session.send(message("two"));
    await until(() => turnEnds() === 2);
    // 60 ms + the second turn is under the 150 ms the first turn's timer had: it was cancelled, so the query is still up.
    expect(runs).toHaveLength(1);
    expect(runs[0]?.closed).toBe(false);
    session.close();
  });

  it("resumes the same session on the next message after parking", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds } = chat(runs, 20);
    await session.send(message("remember zebra"));
    await until(() => turnEnds() === 1);
    await until(() => runs[0]?.closed === true);
    await session.send(message("what word?"));
    await until(() => turnEnds() === 2);
    expect(runs).toHaveLength(2);
    expect(runs[1]?.resume).toBe("session-1");
    session.close();
  });

  it("never parks a chat with no parkAfterTurnMs", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds } = chat(runs, undefined);
    await session.send(message("hi"));
    await until(() => turnEnds() === 1);
    await sleep(80);
    expect(runs[0]?.closed).toBe(false);
    session.close();
  });
});

// M.ORCH-T5520: a message sent while a parked or rewound claude.exe is still ending is answered by the next one.
describe("a retired run winding down", () => {
  it("leaves a message sent meanwhile to the next run", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds, errors } = chat(runs, 10, 150);
    await session.send(message("one"));
    await until(() => turnEnds() === 1);
    await until(() => runs[0]?.closed === true);
    // The first claude.exe is still ending (150 ms) when the next message goes.
    await session.send(message("two"));
    await until(() => turnEnds() === 2);
    await sleep(200);
    expect(errors()).toEqual([]);
    expect(runs).toHaveLength(2);
    session.close();
  });
});

// M.ORCH-T5519: a rewind ends the query; the next message resumes the session up to the cut, as a fork.
describe("rewind", () => {
  it("resumes up to the cut as a fork, answering the next message", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds, errors } = chat(runs, undefined, 100);
    await session.send(message("one"));
    await until(() => turnEnds() === 1);
    await session.rewound("m-two", "entry-9");
    await session.send(message("again"));
    await until(() => turnEnds() === 2);
    expect(errors()).toEqual([]);
    expect(runs[1]?.resume).toBe("session-1");
    expect(runs[1]?.resumeSessionAt).toBe("entry-9");
    expect(runs[1]?.forkSession).toBe(true);
    session.close();
  });

  it("starts a fresh session when the first prompt is rewound", async () => {
    const runs: FakeRun[] = [];
    const { session, turnEnds } = chat(runs, undefined);
    await session.send(message("one"));
    await until(() => turnEnds() === 1);
    await session.rewound("m-one", null);
    expect(session.sdkSessionId).toBeNull();
    await session.send(message("again"));
    await until(() => turnEnds() === 2);
    expect(runs[1]?.resume).toBeUndefined();
    expect(runs[1]?.resumeSessionAt).toBeUndefined();
    session.close();
  });

  it("is refused while a turn runs", async () => {
    const runs: FakeRun[] = [];
    const { session } = chat(runs, undefined);
    void session.send(message("one"));
    await until(() => session.busy);
    await expect(session.rewound("m", "e")).rejects.toThrow();
    session.close();
  });
});
