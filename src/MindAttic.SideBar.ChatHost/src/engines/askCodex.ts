import { type ChildProcessWithoutNullStreams, spawn } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { createSdkMcpServer, type McpSdkServerConfigWithInstance, tool } from "@anthropic-ai/claude-agent-sdk";
import { z } from "zod";
import { cmdQuote, codexExeEnvVar } from "./codex.js";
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

/** Variables a Codex run never inherits: the Claude login's credentials (codex.ts's own list). */
const claudeOnly = ["CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

type SpawnFn = (command: string, args: readonly string[], options: { cwd: string; env: NodeJS.ProcessEnv; windowsHide: boolean; shell: boolean; detached: boolean }) => ChildProcessWithoutNullStreams;

export interface AskCodexOptions {
  /** Ends Codex and the wait after this long; `askCodexTimeoutMs` when absent. */
  readonly timeoutMs?: number | undefined;
  /** Ends Codex and the wait when it aborts. */
  readonly signal?: AbortSignal | undefined;
  /** The environment Codex starts from, less the Claude credentials; ChatHost's own when absent. */
  readonly env?: NodeJS.ProcessEnv | undefined;
  /** Starts the process; a test passes a fake. */
  readonly spawn?: SpawnFn | undefined;
}

/** Codex's answer to `question`, asked read-only in `cwd`. Throws when Codex fails, runs out of time or is aborted. */
export async function askCodex(question: string, cwd: string, opts: AskCodexOptions = {}): Promise<string> {
  const timeoutMs = opts.timeoutMs ?? askCodexTimeoutMs;
  const env: NodeJS.ProcessEnv = { ...(opts.env ?? process.env) };
  for (const key of claudeOnly) Reflect.deleteProperty(env, key);
  const exe = env[codexExeEnvVar] ?? "codex";
  const dir = mkdtempSync(path.join(os.tmpdir(), "chathost-ask-codex-"));
  try {
    const answerFile = path.join(dir, "answer.txt");
    const args = ["exec", "-s", "read-only", "--skip-git-repo-check", "-C", cwd, "--output-last-message", answerFile, "-"];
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
      const stop = (why: string): void => {
        killTree(child);
        reject(new Error(why));
      };
      const timer = setTimeout(() => {
        stop(`Codex did not answer within ${String(Math.round(timeoutMs / 1000))} seconds, so it was ended.`);
      }, timeoutMs);
      const aborted = (): void => {
        stop("The question to Codex was cancelled.");
      };
      const done = (): void => {
        clearTimeout(timer);
        opts.signal?.removeEventListener("abort", aborted);
      };
      if (opts.signal?.aborted === true) aborted();
      else opts.signal?.addEventListener("abort", aborted, { once: true });
      child.on("error", (err) => {
        done();
        reject(new Error(`Codex could not be started: ${err.message}`));
      });
      child.on("close", (exit) => {
        done();
        resolve(exit);
      });
    });
    if (code !== 0) throw new Error(`Codex exited (${String(code)}): ${stderr.trim() || "no output"}`);
    let answer = "";
    try {
      answer = readFileSync(answerFile, "utf8").trim();
    } catch {
      // No file: Codex wrote no last message.
    }
    if (answer === "") throw new Error(`Codex gave no answer${stderr.trim() ? `: ${stderr.trim()}` : "."}`);
    return answer;
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

const askCodexDescription =
  "Asks OpenAI Codex, another coding agent, a question about this folder and returns its answer: a second opinion on a design, " +
  "a bug, a review or a plan. Codex runs read-only: it can read and search the folder's files but cannot change them or run " +
  "anything that writes. It sees none of this chat, so put everything it needs in the question: the goal, the file paths, the " +
  "code or error in question and what you want back. An answer can take several minutes.";

/** The in-process MCP server a Claude chat in `cwd` gets: `ask_codex`. */
export function chatTools(cwd: string, ask: typeof askCodex = askCodex): McpSdkServerConfigWithInstance {
  return createSdkMcpServer({
    name: chatToolsServer,
    tools: [
      tool("ask_codex", askCodexDescription, { question: z.string().min(1).describe("The question, with all the context Codex needs to answer it.") }, async ({ question }, extra) => {
        const signal = (extra as { signal?: unknown } | null)?.signal;
        try {
          return { content: [{ type: "text", text: await ask(question, cwd, { signal: signal instanceof AbortSignal ? signal : undefined }) }] };
        } catch (err) {
          return { content: [{ type: "text", text: err instanceof Error ? err.message : String(err) }], isError: true };
        }
      }),
    ],
  });
}
