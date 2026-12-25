import { type ChildProcessWithoutNullStreams, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { createInterface } from "node:readline";
import type { Options, SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import type { ChatQuery, QueryFn } from "../sessions/ChatSession.js";
import { killTree } from "./killTree.js";

/**
 * ChatHost's Codex engine (M.ORCH-T4883, feature M.ORCH-T4879): a Codex CLI run headless behind the same chat protocol as
 * a Claude chat. Each message is one `codex exec --json` turn in the chat's folder, the first starting a Codex thread and
 * every later one resuming it (`codex exec resume <thread>`), so the chat is one conversation. Codex's JSONL events are
 * turned into the Agent SDK's message shapes, so the one normaliser makes the same chat events and every frontend renders a
 * Codex chat as it renders a Claude one: its replies as text, its commands, edits, searches and MCP calls as tool cards,
 * its plan as a todo list. Images ride `--image`; files are `@path` mentions in the text, as for Claude.
 *
 * Codex asks no questions in exec mode; the chat's permission mode picks its sandbox: plan is read-only, bypassPermissions
 * runs unsandboxed, anything else writes inside the workspace.
 */

/** The provider key a Codex chat carries (Core's Providers.Codex). */
export const codexProvider = "Codex";

/** <paramref name="arg"/> as one argument on a cmd.exe command line: in double quotes (its own doubled), so spaces and cmd's
 * & | < > ^ ( ) stay literal. */
export function cmdQuote(arg: string): string {
  return `"${arg.replace(/"/g, '""')}"`;
}

/** Where the Codex exe is: MINDATTIC_CODEX_EXE, else `codex` on PATH. */
export const codexExeEnvVar = "MINDATTIC_CODEX_EXE";

/** Variables a Codex run never inherits: the Claude login's credentials UiHost's launch carries. */
const claudeOnly = ["CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

/** What a Codex chat with no model picked used to report as its model; never a real one, so never passed to Codex. */
export const codexPlaceholderModel = "codex";

/** A model as picked, or undefined for none: blank and the old placeholder (kept in older chats' index rows) are none. */
export const pickedModel = (model: string | undefined): string | undefined =>
  model === undefined || model === "" || model === codexPlaceholderModel ? undefined : model;

/** The Codex home: CODEX_HOME when set, else `.codex` under the user's home. */
export function codexHome(env: NodeJS.ProcessEnv = process.env): string {
  const set = env.CODEX_HOME;
  return set !== undefined && set.trim() !== "" ? set : path.join(os.homedir(), ".codex");
}

/**
 * The models Codex itself offers (M.ORCH-T5614): the ones its own picker lists, in its order, from the model cache the Codex
 * CLI keeps in its home. No cache (Codex never run here), no list.
 */
export function codexModels(home: string): { value: string; displayName: string; description: string }[] {
  try {
    const cache = JSON.parse(readFileSync(path.join(home, "models_cache.json"), "utf8")) as {
      models?: { slug?: unknown; display_name?: unknown; description?: unknown; visibility?: unknown; priority?: unknown }[];
    };
    return (cache.models ?? [])
      .filter((m) => typeof m.slug === "string" && m.slug !== "" && (m.visibility === undefined || m.visibility === "list"))
      .sort((a, b) => (typeof a.priority === "number" ? a.priority : Infinity) - (typeof b.priority === "number" ? b.priority : Infinity))
      .map((m) => ({
        value: m.slug as string,
        displayName: typeof m.display_name === "string" && m.display_name !== "" ? m.display_name : (m.slug as string),
        description: typeof m.description === "string" ? m.description : "",
      }));
  } catch {
    return [];
  }
}

/** The model Codex runs when none is picked: the top-level `model = "..."` of its config.toml, if it names one. */
export function codexDefaultModel(home: string): string | undefined {
  try {
    for (const line of readFileSync(path.join(home, "config.toml"), "utf8").split(/\r?\n/)) {
      // The top-level keys end at the first table header.
      if (/^\s*\[/.test(line)) return undefined;
      const match = /^\s*model\s*=\s*(?:"([^"]*)"|'([^']*)')/.exec(line);
      if (match) return pickedModel(match[1] ?? match[2]);
    }
  } catch {
    // No config: Codex's built-in default, which it doesn't say here.
  }
  return undefined;
}

/** One Codex JSONL event, as much of it as the engine reads. */
interface CodexEvent {
  readonly type: string;
  readonly thread_id?: string;
  readonly message?: string;
  readonly error?: { readonly message?: string };
  readonly usage?: { readonly input_tokens?: number; readonly cached_input_tokens?: number; readonly output_tokens?: number };
  readonly item?: CodexItem;
}

interface CodexItem {
  readonly id: string;
  readonly type: string;
  readonly text?: string;
  readonly message?: string;
  readonly command?: string;
  readonly aggregated_output?: string;
  readonly exit_code?: number | null;
  readonly status?: string;
  readonly changes?: readonly { readonly path: string; readonly kind?: string }[];
  readonly server?: string;
  readonly tool?: string;
  readonly arguments?: unknown;
  readonly result?: unknown;
  readonly error?: { readonly message?: string } | null;
  readonly query?: string;
  readonly items?: readonly { readonly text: string; readonly completed?: boolean }[];
}

/** The command line for one turn: `exec` or `exec resume <thread>`, JSON out, the prompt on stdin. */
export function codexArgs(turn: { thread: string | null; cwd: string; model?: string | undefined; mode?: string | undefined; images: readonly string[] }): string[] {
  const args = ["exec"];
  if (turn.thread !== null) args.push("resume", turn.thread);
  args.push("--json", "--skip-git-repo-check");
  // `resume` takes no -C or -s: the folder is the process's own cwd (-C names it too on a fresh thread) and the sandbox a
  // config override, which both forms take.
  if (turn.thread === null) args.push("-C", turn.cwd);
  const model = pickedModel(turn.model);
  if (model !== undefined) args.push("-m", model);
  if (turn.mode === "bypassPermissions") args.push("--dangerously-bypass-approvals-and-sandbox");
  else args.push("-c", `sandbox_mode="${turn.mode === "plan" ? "read-only" : "workspace-write"}"`);
  for (const image of turn.images) args.push("-i", image);
  args.push("-");
  return args;
}

/** The text and images of a user message, the images written to `dir` for `--image`. */
function promptOf(message: SDKUserMessage, dir: string): { text: string; images: string[] } {
  const content = message.message.content;
  if (typeof content === "string") return { text: content, images: [] };
  const texts: string[] = [];
  const images: string[] = [];
  for (const block of content) {
    if (block.type === "text") texts.push(block.text);
    else if (block.type === "image" && block.source.type === "base64") {
      const ext = block.source.media_type.split("/")[1] ?? "png";
      const file = path.join(dir, `image-${String(images.length + 1)}.${ext}`);
      writeFileSync(file, Buffer.from(block.source.data, "base64"));
      images.push(file);
    }
  }
  return { text: texts.join("\n\n"), images };
}

/**
 * Follows the first message of a Codex thread (M.ORCH-T5642): how Codex puts a question to Claude. The thread keeps it, so no
 * later turn repeats it. The command needs the network, which Codex's sandbox can block.
 */
export const askClaudeNote =
  "(Note from the Orchestrator, not part of the request above: for a second opinion you can ask Claude, another coding agent, " +
  'by running `orchestrator ask claude "<question>"`. Claude reads this folder but changes nothing, and sees none of this ' +
  "conversation, so put everything it needs in the question. An answer can take several minutes. It needs the network: if your " +
  "sandbox blocks it, carry on without it.)";

/** The text a turn sends Codex: the message's own, with `askClaudeNote` after it on a thread's first turn. */
export const turnText = (text: string, thread: string | null): string => (thread === null ? `${text}\n\n${askClaudeNote}` : text);

/** The SDK message envelope every engine message shares. */
const envelope = (sessionId: string) => ({ uuid: randomUUID(), session_id: sessionId, parent_tool_use_id: null });

/** A finished assistant message holding `content`. */
function assistant(sessionId: string, model: string, content: unknown[]): SDKMessage {
  return {
    type: "assistant",
    ...envelope(sessionId),
    message: { id: `codex_${randomUUID()}`, type: "message", role: "assistant", model, content, stop_reason: null, stop_sequence: null, usage: null },
  } as unknown as SDKMessage;
}

/** A tool result for `toolUseId`. */
function toolResult(sessionId: string, toolUseId: string, text: string, isError: boolean): SDKMessage {
  return {
    type: "user",
    ...envelope(sessionId),
    message: { role: "user", content: [{ type: "tool_result", tool_use_id: toolUseId, content: text, is_error: isError }] },
  } as unknown as SDKMessage;
}

/** What a Codex item looks like as an SDK tool call, if it is one: a name the tool cards know and its input. */
function toolCall(item: CodexItem): { name: string; input: Record<string, unknown> } | null {
  switch (item.type) {
    case "command_execution":
      return { name: "Bash", input: { command: item.command ?? "" } };
    case "file_change": {
      const changes = item.changes ?? [];
      return { name: "Edit", input: { file_path: changes[0]?.path ?? "", changes } };
    }
    case "mcp_tool_call":
      return { name: `mcp__${item.server ?? "codex"}__${item.tool ?? "tool"}`, input: (item.arguments as Record<string, unknown> | undefined) ?? {} };
    case "web_search":
      return { name: "WebSearch", input: { query: item.query ?? "" } };
    case "todo_list":
      return {
        name: "TodoWrite",
        input: { todos: (item.items ?? []).map((i) => ({ content: i.text, activeForm: i.text, status: i.completed === true ? "completed" : "pending" })) },
      };
    default:
      return null;
  }
}

/** What a finished tool item answered, and whether it failed. */
function toolOutcome(item: CodexItem): { text: string; isError: boolean } {
  switch (item.type) {
    case "command_execution":
      return { text: item.aggregated_output ?? "", isError: item.status === "failed" || (item.exit_code ?? 0) !== 0 };
    case "file_change":
      return { text: (item.changes ?? []).map((c) => `${c.kind ?? "update"} ${c.path}`).join("\n"), isError: item.status === "failed" };
    case "mcp_tool_call":
      return item.error?.message
        ? { text: item.error.message, isError: true }
        : { text: typeof item.result === "string" ? item.result : JSON.stringify(item.result ?? ""), isError: item.status === "failed" };
    default:
      return { text: "", isError: false };
  }
}

/** A result message ending a turn. */
function result(sessionId: string, began: number, usage: CodexEvent["usage"], error: string | null): SDKMessage {
  const base = {
    type: "result",
    ...envelope(sessionId),
    duration_ms: Date.now() - began,
    duration_api_ms: 0,
    num_turns: 1,
    total_cost_usd: 0,
    stop_reason: error === null ? "end_turn" : null,
    usage: {
      // OpenAI counts the cached tokens inside input_tokens; the SDK's shape keeps them apart (M.ORCH-T5617).
      input_tokens: Math.max(0, (usage?.input_tokens ?? 0) - (usage?.cached_input_tokens ?? 0)),
      output_tokens: usage?.output_tokens ?? 0,
      cache_read_input_tokens: usage?.cached_input_tokens ?? 0,
      cache_creation_input_tokens: 0,
    },
    modelUsage: {},
    permission_denials: [],
  };
  return (error === null
    ? { ...base, subtype: "success", is_error: false, result: "" }
    : { ...base, subtype: "error_during_execution", is_error: true, errors: [error] }) as unknown as SDKMessage;
}

/** A Codex event's error text: Codex nests the API's JSON error in `message`, whose own message is the one to show. */
export function errorText(raw: string | undefined): string {
  if (raw === undefined || raw === "") return "Codex failed.";
  try {
    const parsed = JSON.parse(raw) as { error?: { message?: string }; message?: string };
    return parsed.error?.message ?? parsed.message ?? raw;
  } catch {
    return raw;
  }
}

/**
 * The Codex engine as a `QueryFn`: messages from `prompt`, one `codex exec` per message, its events as SDK messages. The
 * thread resumed is `options.resume` until Codex names one.
 */
export function codexQuery(exe = process.env[codexExeEnvVar] ?? "codex"): QueryFn {
  return ({ prompt, options }) => new CodexQuery(exe, prompt, options);
}

class CodexQuery implements ChatQuery {
  readonly #exe: string;
  readonly #prompt: AsyncIterable<SDKUserMessage>;
  readonly #cwd: string;
  readonly #env: NodeJS.ProcessEnv;
  readonly #home: string;
  #model: string | undefined;
  #mode: string | undefined;
  #thread: string | null;
  #child: ChildProcessWithoutNullStreams | undefined;
  #closed = false;
  #announced = false;
  #interrupted = false;

  constructor(exe: string, prompt: AsyncIterable<SDKUserMessage>, options: Options) {
    this.#exe = exe;
    this.#prompt = prompt;
    this.#cwd = options.cwd ?? process.cwd();
    const env: NodeJS.ProcessEnv = { ...process.env };
    for (const [key, value] of Object.entries(options.env ?? {})) {
      if (value === undefined) Reflect.deleteProperty(env, key);
      else env[key] = value;
    }
    for (const key of claudeOnly) Reflect.deleteProperty(env, key);
    env.MINDATTIC_CLAUDE_BILLING = "codex";
    this.#env = env;
    this.#home = codexHome(env);
    this.#model = pickedModel(options.model);
    this.#mode = options.permissionMode;
    this.#thread = options.resume ?? null;
  }

  async *[Symbol.asyncIterator](): AsyncIterator<SDKMessage> {
    for await (const message of this.#prompt) {
      if (this.#closed) return;
      yield* this.#turn(message);
      // close() can run while the turn is yielded.
      // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition
      if (this.#closed) return;
    }
  }

  async *#turn(message: SDKUserMessage): AsyncGenerator<SDKMessage> {
    const began = Date.now();
    const dir = mkdtempSync(path.join(os.tmpdir(), "chathost-codex-"));
    try {
      const { text, images } = promptOf(message, dir);
      // On Windows `codex` is an npm .cmd shim, which only runs through cmd, so the shell stays; Node joins the args with bare
      // spaces there, so each is quoted for cmd (bughunt M.ORCH-T5465): a cwd or temp path with a space split, and & or | ran.
      const windows = process.platform === "win32";
      const args = codexArgs({ thread: this.#thread, cwd: this.#cwd, model: this.#model, mode: this.#mode, images });
      const child = spawn(windows ? cmdQuote(this.#exe) : this.#exe, windows ? args.map(cmdQuote) : args, {
        cwd: this.#cwd,
        env: this.#env,
        windowsHide: true,
        shell: windows,
        // Its own process group off Windows, so killTree's kill(-pid) ends Codex's children too (bughunt M.ORCH-T5465).
        detached: !windows,
      });
      this.#child = child;
      // A child gone before it read the prompt breaks the pipe (EPIPE); unheard, that would end ChatHost. Its exit says why.
      child.stdin.on("error", () => undefined);
      child.stdin.end(turnText(text, this.#thread));
      let stderr = "";
      child.stderr.on("data", (chunk: Buffer) => {
        stderr = (stderr + chunk.toString("utf8")).slice(-4000);
      });
      const exited = new Promise<number | null>((resolve) => {
        child.on("close", (code) => {
          resolve(code);
        });
        child.on("error", () => {
          resolve(-1);
        });
      });
      // Empty until Codex names its thread: ChatSession keeps any non-empty id and would resume a placeholder (M.ORCH-T5431).
      const session = () => this.#thread ?? "";
      // The model shown: the one picked, else the one Codex's own config runs; the placeholder only when neither says.
      const model = this.#model ?? codexDefaultModel(this.#home) ?? codexPlaceholderModel;
      const started = new Set<string>();
      let usage: CodexEvent["usage"];
      let failure: string | null = null;
      let ended = false;
      for await (const line of createInterface({ input: child.stdout })) {
        let event: CodexEvent;
        try {
          event = JSON.parse(line) as CodexEvent;
        } catch {
          continue;
        }
        switch (event.type) {
          case "thread.started":
            if (event.thread_id !== undefined) this.#thread = event.thread_id;
            if (!this.#announced) {
              this.#announced = true;
              yield {
                type: "system",
                subtype: "init",
                ...envelope(session()),
                model,
                tools: [],
                slash_commands: [],
                permissionMode: this.#mode ?? "default",
                cwd: this.#cwd,
              } as unknown as SDKMessage;
            }
            break;
          case "item.started":
          case "item.updated":
          case "item.completed": {
            const item = event.item;
            if (item === undefined) break;
            if (item.type === "agent_message" && event.type === "item.completed") {
              yield assistant(session(), model, [{ type: "text", text: item.text ?? "" }]);
            } else if (item.type === "reasoning" && event.type === "item.completed" && (item.text ?? "") !== "") {
              yield assistant(session(), model, [{ type: "thinking", thinking: item.text ?? "", signature: "" }]);
            } else if (item.type === "error" && event.type === "item.completed") {
              // Codex's own notices (fallback metadata, shortened skills): shown as a quiet line, never a failure.
              yield assistant(session(), model, [{ type: "text", text: `> ${item.message ?? ""}` }]);
            } else {
              const call = toolCall(item);
              if (call === null) break;
              const id = `codex_${item.id}`;
              if (!started.has(id)) {
                started.add(id);
                yield assistant(session(), model, [{ type: "tool_use", id, name: call.name, input: call.input }]);
              }
              if (event.type === "item.completed" && item.type !== "todo_list" && item.type !== "web_search") {
                const outcome = toolOutcome(item);
                yield toolResult(session(), id, outcome.text, outcome.isError);
              } else if (event.type === "item.completed") {
                yield toolResult(session(), id, "", false);
              }
            }
            break;
          }
          case "turn.completed":
            usage = event.usage;
            ended = true;
            break;
          case "turn.failed":
            failure = errorText(event.error?.message);
            ended = true;
            break;
          case "error":
            failure = errorText(event.message);
            break;
          default:
            break;
        }
      }
      const code = await exited;
      this.#child = undefined;
      if (this.#closed) return;
      if (this.#interrupted) {
        this.#interrupted = false;
        failure = "Interrupted.";
      } else if (!ended && failure === null) failure = code === 0 ? "Codex ended without finishing the turn." : `Codex exited (${String(code)}): ${stderr.trim() || "no output"}`;
      yield result(session(), began, usage, failure);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  }

  close(): void {
    this.#closed = true;
    if (this.#child) killTree(this.#child);
  }

  interrupt(): Promise<undefined> {
    if (this.#child !== undefined) this.#interrupted = true;
    if (this.#child) killTree(this.#child);
    return Promise.resolve(undefined);
  }

  setPermissionMode(mode: Parameters<NonNullable<ChatQuery["setPermissionMode"]>>[0]): Promise<undefined> {
    this.#mode = mode;
    return Promise.resolve(undefined);
  }

  setModel(model?: string): Promise<void> {
    this.#model = pickedModel(model);
    return Promise.resolve();
  }

  supportedModels(): ReturnType<ChatQuery["supportedModels"]> {
    return Promise.resolve(codexModels(this.#home));
  }

  supportedCommands(): ReturnType<ChatQuery["supportedCommands"]> {
    return Promise.resolve([]);
  }
}
