import { randomUUID } from "node:crypto";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import type { ModelInfo, SDKMessage } from "@anthropic-ai/claude-agent-sdk";
import type { ChatLaunch } from "./protocol/chat-rpc.js";
import type {
  ChatQuery,
  LaunchEnvFn,
  QueryFn,
} from "./sessions/ChatSession.js";

/**
 * ChatHost's fake engine for the frontend stress harness (M.ORCH-T4265): each chat answers with scripted markdown streamed
 * as the SDK's partial messages, so the same normaliser turns it into the same chat events. No claude.exe starts, UiHost is
 * never asked for a login's launch, and every turn reports zero usage and zero cost, so nothing reaches pacing. It is on
 * only when ChatHost is started with `--fake` or with MINDATTIC_CHATHOST_FAKE=1, never by a setting.
 */

export const fakeFlag = "--fake";
export const fakeEnvVar = "MINDATTIC_CHATHOST_FAKE";
/** The milliseconds between two text deltas. */
export const fakeDeltaMsEnvVar = "MINDATTIC_CHATHOST_FAKE_DELTA_MS";
/** The most characters one text delta carries. */
export const fakeChunkEnvVar = "MINDATTIC_CHATHOST_FAKE_CHUNK";

const defaultDeltaMs = 30;
const defaultChunkChars = 24;
const fakeModel = "fake-stress";
const titlePrefix = "stress-";

export function fakeRequested(
  argv: readonly string[] = process.argv,
  env: NodeJS.ProcessEnv = process.env,
): boolean {
  return argv.includes(fakeFlag) || env[fakeEnvVar] === "1";
}

export interface FakePacing {
  readonly deltaMs: number;
  readonly chunkChars: number;
}

function positiveInt(value: string | undefined, fallback: number): number {
  const parsed = Number.parseInt(value ?? "", 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : fallback;
}

export function fakePacing(env: NodeJS.ProcessEnv = process.env): FakePacing {
  return {
    deltaMs: positiveInt(env[fakeDeltaMsEnvVar], defaultDeltaMs),
    chunkChars: positiveInt(env[fakeChunkEnvVar], defaultChunkChars),
  };
}

/**
 * A fake ChatHost's own data folder (M.ORCH-T4775): its lock, chathost.json, chathost.token and chats, so it runs beside
 * the real one and a real ChatHost never restores a fake chat as a Claude chat.
 */
export const fakeDataDir = (dir: string): string => path.join(dir, "stress");

/** A fake chat's title: `stress-` and the title asked for, or the folder's name. */
export function fakeTitle(title: string | undefined, cwd: string): string {
  const name = title ?? (path.basename(cwd) || cwd);
  return name.startsWith(titlePrefix) ? name : `${titlePrefix}${name}`;
}

/** The launch for a fake chat, made here: no credential, no claude.exe, no billing. */
export const fakeLaunchEnv: LaunchEnvFn = (_login, cwd): Promise<ChatLaunch> =>
  Promise.resolve({
    claudeExe: "",
    cwd,
    env: {},
    billing: "fake",
    settingSources: [],
  });

const longParagraph = Array.from(
  { length: 6 },
  (_, i) =>
    `Sentence ${String(i + 1)} of a long paragraph keeps the renderer wrapping text across many lines, so reflow, ` +
    "selection and scrolling all have real work to do while the stream is still arriving, the way a long answer does.",
).join(" ");

const scripts: readonly string[] = [
  [
    "## A code block",
    "",
    "Here is a small function and how it is called:",
    "",
    "```ts",
    "export function chunk<T>(items: readonly T[], size: number): T[][] {",
    "  const out: T[][] = [];",
    "  for (let i = 0; i < items.length; i += size) out.push(items.slice(i, i + size));",
    "  return out;",
    "}",
    "```",
    "",
    "```csharp",
    "public static IEnumerable<T[]> Chunk<T>(this IReadOnlyList<T> items, int size)",
    "{",
    "    for (var i = 0; i < items.Count; i += size)",
    "        yield return items.Skip(i).Take(size).ToArray();",
    "}",
    "```",
  ].join("\n"),
  [
    "## Lists",
    "",
    "1. Read the ticket and its parent.",
    "2. Find where the work belongs:",
    "   - the session that owns it,",
    "   - the events it emits,",
    "   - the place it is configured.",
    "3. Build, then **commit** with `git commit`.",
    "",
    "- [x] typecheck",
    "- [x] lint",
    "- [ ] the owner runs the suite",
  ].join("\n"),
  [
    "## A table",
    "",
    "| Frontend | Host | Frames over limit | p95 frame (ms) |",
    "| --- | --- | ---: | ---: |",
    "| Electron | Chromium | 3 | 18.2 |",
    "| Tauri | WebView2 | 5 | 19.7 |",
    "| MAUI | WebView2 | 4 | 19.1 |",
    "| WPF shell | WebView2 | 4 | 18.9 |",
    "",
    "> The numbers above are scripted; nothing was measured.",
  ].join("\n"),
  [
    "## Long paragraphs",
    "",
    longParagraph,
    "",
    longParagraph,
    "",
    `_${longParagraph}_`,
  ].join("\n"),
];

const zeroUsage = {
  input_tokens: 0,
  output_tokens: 0,
  cache_read_input_tokens: 0,
  cache_creation_input_tokens: 0,
};

/** The SDK's message types carry many fields the normaliser never reads; a fake one fills only those it does. */
const sdk = (message: Record<string, unknown>): SDKMessage =>
  message as unknown as SDKMessage;

/**
 * The SDK's `query` for a fake chat: each message taken from `prompt` is answered with the next scripted turn, its text
 * streamed in `pacing.chunkChars` deltas every `pacing.deltaMs`, then the whole message and a result with no usage.
 */
export function createFakeQuery(pacing: FakePacing = fakePacing()): QueryFn {
  return ({ prompt, options }): ChatQuery => {
    const sessionId = options.resume ?? `fake-${randomUUID()}`;
    let model = options.model ?? fakeModel;
    let permissionMode = options.permissionMode ?? "default";
    let closed = false;
    let turn: AbortController | undefined;

    const event = (body: Record<string, unknown>): SDKMessage =>
      sdk({
        type: "stream_event",
        event: body,
        parent_tool_use_id: null,
        session_id: sessionId,
        uuid: randomUUID(),
      });

    async function* turnMessages(
      script: string,
      signal: AbortSignal,
    ): AsyncGenerator<SDKMessage> {
      const started = Date.now();
      const messageId = `msg_fake_${randomUUID()}`;
      yield event({ type: "message_start", message: { id: messageId } });
      yield event({
        type: "content_block_start",
        index: 0,
        content_block: { type: "text", text: "" },
      });
      let sent = 0;
      while (sent < script.length && !signal.aborted) {
        const size = Math.max(
          1,
          Math.round(pacing.chunkChars * (0.5 + Math.random())),
        );
        yield event({
          type: "content_block_delta",
          index: 0,
          delta: { type: "text_delta", text: script.slice(sent, sent + size) },
        });
        sent += size;
        await delay(pacing.deltaMs, undefined, { signal }).catch(
          () => undefined,
        );
      }
      const text = script.slice(0, sent);
      yield event({ type: "content_block_stop", index: 0 });
      yield event({ type: "message_stop" });
      yield sdk({
        type: "assistant",
        message: {
          id: messageId,
          role: "assistant",
          model,
          content: [{ type: "text", text }],
        },
        parent_tool_use_id: null,
        session_id: sessionId,
        uuid: randomUUID(),
      });
      yield sdk({
        type: "result",
        subtype: "success",
        is_error: false,
        result: text,
        total_cost_usd: 0,
        usage: zeroUsage,
        duration_ms: Date.now() - started,
        stop_reason: signal.aborted ? null : "end_turn",
        session_id: sessionId,
        uuid: randomUUID(),
      });
    }

    async function* messages(): AsyncGenerator<SDKMessage> {
      let turns = 0;
      for await (const _message of prompt) {
        if (closed) return;
        if (turns === 0) {
          yield sdk({
            type: "system",
            subtype: "init",
            session_id: sessionId,
            model,
            tools: [],
            slash_commands: [],
            permissionMode,
            cwd: options.cwd ?? "",
            uuid: randomUUID(),
          });
        }
        const script = scripts[turns % scripts.length] ?? "";
        turns++;
        turn = new AbortController();
        yield* turnMessages(script, turn.signal);
        turn = undefined;
      }
    }

    return Object.assign(messages(), {
      close: (): void => {
        closed = true;
        turn?.abort();
      },
      interrupt: (): Promise<undefined> => {
        turn?.abort();
        return Promise.resolve(undefined);
      },
      setPermissionMode: (
        mode: typeof permissionMode,
      ): Promise<{ mode: typeof permissionMode }> => {
        permissionMode = mode;
        return Promise.resolve({ mode });
      },
      setModel: (next?: string): Promise<void> => {
        model = next ?? fakeModel;
        return Promise.resolve();
      },
      supportedModels: (): Promise<ModelInfo[]> =>
        Promise.resolve([
          {
            value: fakeModel,
            displayName: "Fake (stress)",
            description: "Scripted markdown; no Claude, no usage.",
          },
        ]),
      supportedCommands: () => Promise.resolve([]),
    }) as ChatQuery;
  };
}
