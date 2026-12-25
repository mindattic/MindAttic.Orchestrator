import { type ChildProcessWithoutNullStreams, spawn } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { createSdkMcpServer, type McpSdkServerConfigWithInstance, tool } from "@anthropic-ai/claude-agent-sdk";
import { z } from "zod";
import { mask, redact } from "../redact.js";
import { cmdQuote, codexExeEnvVar, codexHome } from "./codex.js";
import { killTree } from "./killTree.js";

/**
 * A Claude chat's `ask_codex` tool (M.ORCH-T5641): one question put to a Codex CLI run headless and read-only in the chat's
 * folder, its last message the answer. Each call is its own `codex exec` with no thread, so Codex knows only the question
 * and what it reads in the folder.
 */

/** The MCP server a Claude chat's tools are under, so the tool is `mcp__orchestrator__ask_codex`. */
export const chatToolsServer = "orchestrator";

/** How long one question may take before Codex is ended. */
export const askCodexTimeoutMs = 10 * 60_000;

/** How many questions run at once in this ChatHost, over all its chats; the ones after wait their turn. */
export const askCodexAtOnce = 3;

/** The most characters of an answer the tool returns; a longer one is cut and says so. */
export const askCodexAnswerChars = 40_000;

/** The most characters of Codex's stderr an error carries: its end, where Codex says why it stopped. */
const errorChars = 1000;

/** Variables a Codex run never inherits: the Claude login's credentials (codex.ts's own list). */
const claudeOnly = ["CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

/** The variable Codex's key is in (Core's ProviderCredentials.EnvVarByProvider). */
export const codexKeyEnvVar = "OPENAI_API_KEY";

type SpawnFn = (command: string, args: readonly string[], options: { cwd: string; env: NodeJS.ProcessEnv; windowsHide: boolean; shell: boolean; detached: boolean }) => ChildProcessWithoutNullStreams;

export interface AskCodexOptions {
  /** Ends Codex and the wait after this long; `askCodexTimeoutMs` when absent. */
  readonly timeoutMs?: number | undefined;
  /** Ends Codex and the wait when it aborts. */
  readonly signal?: AbortSignal | undefined;
  /** The environment Codex starts from, less the Claude credentials; ChatHost's own when absent. */
  readonly env?: NodeJS.ProcessEnv | undefined;
  /** The Vault's OpenAI key, set as `OPENAI_API_KEY`; absent when the Vault has none, and Codex uses its own sign-in. */
  readonly key?: string | undefined;
  /** Starts the process; a test passes a fake. */
  readonly spawn?: SpawnFn | undefined;
}

const cancelled = (): Error => new Error("The question to Codex was cancelled.");

let running = 0;
const waiting: (() => void)[] = [];

/** Waits for one of the `askCodexAtOnce` places; throws when `signal` aborts first. */
async function takePlace(signal: AbortSignal | undefined): Promise<void> {
  if (signal?.aborted === true) throw cancelled();
  if (running < askCodexAtOnce) {
    running++;
    return;
  }
  await new Promise<void>((resolve, reject) => {
    const aborted = (): void => {
      waiting.splice(waiting.indexOf(given), 1);
      reject(cancelled());
    };
    const given = (): void => {
      signal?.removeEventListener("abort", aborted);
      resolve();
    };
    waiting.push(given);
    signal?.addEventListener("abort", aborted, { once: true });
  });
}

/** Hands the place to the longest waiting question, or frees it. */
function leavePlace(): void {
  const next = waiting.shift();
  if (next === undefined) running--;
  else next();
}

/** The MCP servers Codex's config.toml names. They run outside Codex's sandbox, so a read-only question turns each off. */
function configuredMcpServers(home: string): string[] {
  try {
    const headers = readFileSync(path.join(home, "config.toml"), "utf8").matchAll(/^\s*\[mcp_servers\.([A-Za-z0-9_-]+)[.\]]/gm);
    return [...new Set([...headers].map((header) => header[1] ?? ""))];
  } catch {
    return [];
  }
}

/** `exec` read-only with no approvals to give, and with none of the plugins, apps and MCP servers the sandbox doesn't hold. */
function askArgs(home: string, answerFile: string): string[] {
  const off = ["features.plugins", "features.apps", ...configuredMcpServers(home).map((name) => `mcp_servers.${name}.enabled`)];
  return [
    "exec",
    "-s",
    "read-only",
    "-c",
    "approval_policy=never",
    ...off.flatMap((setting) => ["-c", `${setting}=false`]),
    "--skip-git-repo-check",
    "--output-last-message",
    answerFile,
    "-",
  ];
}

/** Codex's answer to `question`, asked read-only in `cwd`. Throws when Codex fails, runs out of time or is aborted. */
export async function askCodex(question: string, cwd: string, opts: AskCodexOptions = {}): Promise<string> {
  await takePlace(opts.signal);
  try {
    return await runCodex(question, cwd, opts);
  } finally {
    leavePlace();
  }
}

async function runCodex(question: string, cwd: string, opts: AskCodexOptions): Promise<string> {
  if (opts.signal?.aborted === true) throw cancelled();
  const timeoutMs =opts.timeoutMs ?? askCodexTimeoutMs;
  const env: NodeJS.ProcessEnv = { ...(opts.env ?? process.env) };
  for (const key of claudeOnly) Reflect.deleteProperty(env, key);
  if (opts.key !== undefined) env[codexKeyEnvVar] = opts.key;
  const key = env[codexKeyEnvVar] ?? "";
  // Codex's own commands see its environment, so its key is masked in whatever comes back.
  const withoutKey = (text: string): string => (key === "" ? text : text.replaceAll(key, mask));
  const exe = env[codexExeEnvVar] ?? "codex";
  const dir = mkdtempSync(path.join(os.tmpdir(), "chathost-ask-codex-"));
  try {
    const answerFile = path.join(dir, "answer.txt");
    // Codex works in the folder it is started in, so the folder's name is never on the command line.
    const args = askArgs(codexHome(env), answerFile);
    // `codex` is an npm .cmd shim on Windows, run through cmd with every argument quoted, as the Codex engine runs it.
    const windows = process.platform === "win32";
    const child = (opts.spawn ?? spawn)(windows ? cmdQuote(exe) : exe, windows ? args.map(cmdQuote) : args, {
      cwd,
      env,
      windowsHide: true,
      shell: windows,
      detached: !windows,
    });
    let stderr = "";
    child.stderr.on("data", (chunk: Buffer) => {
      stderr = (stderr + chunk.toString("utf8")).slice(-4000);
    });
    child.stdout.resume();
    child.stdin.on("error", () => undefined);
    child.stdin.end(question);
    const code = await new Promise<number | null>((resolve, reject) => {
      const stop = (why: Error): void => {
        killTree(child);
        reject(why);
      };
      const timer = setTimeout(() => {
        stop(new Error(`Codex did not answer within ${String(Math.round(timeoutMs / 1000))} seconds, so it was ended.`));
      }, timeoutMs);
      const aborted = (): void => {
        stop(cancelled());
      };
      const done = (): void => {
        clearTimeout(timer);
        opts.signal?.removeEventListener("abort", aborted);
      };
      opts.signal?.addEventListener("abort", aborted, { once: true });
      child.on("error", (err) => {
        done();
        reject(new Error(`Codex could not be started: ${err.message}`));
      });
      child.on("close", (exit) => {
        done();
        resolve(exit);
      });
    });
    const said = redact(withoutKey(stderr)).trim().slice(-errorChars);
    if (code !== 0) throw new Error(`Codex exited (${String(code)}): ${said || "no output"}`);
    let answer = "";
    try {
      answer = withoutKey(readFileSync(answerFile, "utf8")).trim();
    } catch {
      // No file: Codex wrote no last message.
    }
    if (answer === "") throw new Error(`Codex gave no answer${said ? `: ${said}` : "."}`);
    if (answer.length <= askCodexAnswerChars) return answer;
    return `${answer.slice(0, askCodexAnswerChars)}\n\n[Cut: the answer had ${String(answer.length)} characters and only the first ${String(askCodexAnswerChars)} are shown.]`;
  } finally {
    try {
      rmSync(dir, { recursive: true, force: true });
    } catch {
      // A Codex still ending can hold the folder; it is in the temp folder, and the answer or the error matters more.
    }
  }
}

const askCodexDescription =
  "Asks OpenAI Codex, another coding agent, a question about this folder and returns its answer: a second opinion on a design, " +
  "a bug, a review or a plan. Codex runs read-only: it can read and search the folder's files but cannot change them or run " +
  "anything that writes. It sees none of this chat, so put everything it needs in the question: the goal, the file paths, the " +
  "code or error in question and what you want back. An answer can take several minutes.";

/** What a chat's tools need of the chat. */
export interface ChatToolsOptions {
  /** The Vault's OpenAI key, read for each question; undefined when it has none. */
  readonly key: () => Promise<string | undefined>;
  /** Aborts when the turn asking is interrupted or the chat's query ends. */
  readonly stopped: () => AbortSignal;
}

/** The in-process MCP server a Claude chat in `cwd` gets: `ask_codex`. */
export function chatTools(cwd: string, { key, stopped }: ChatToolsOptions, ask: typeof askCodex = askCodex): McpSdkServerConfigWithInstance {
  return createSdkMcpServer({
    name: chatToolsServer,
    tools: [
      tool(
        "ask_codex",
        askCodexDescription,
        { question: z.string().min(1).describe("The question, with all the context Codex needs to answer it.") },
        async ({ question }, extra) => {
          const call = (extra as { signal?: unknown } | null)?.signal;
          const signal = call instanceof AbortSignal ? AbortSignal.any([call, stopped()]) : stopped();
          try {
            return { content: [{ type: "text", text: await ask(question, cwd, { signal, key: await key() }) }] };
          } catch (err) {
            return { content: [{ type: "text", text: err instanceof Error ? err.message : String(err) }], isError: true };
          }
        },
        { annotations: { title: "Ask Codex", readOnlyHint: true, openWorldHint: true } },
      ),
    ],
  });
}
