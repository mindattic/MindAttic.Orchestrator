import { spawn } from "node:child_process";
import { closeSync, fstatSync, openSync, readFileSync, readSync } from "node:fs";
import path from "node:path";

/**
 * A chat's status line, as Claude Code draws it (M.ORCH-T5514): settings.statusLine names a command; Claude Code runs it
 * with its status JSON on stdin and prints the command's first lines under the input box, again every refreshInterval
 * seconds and after each turn. ChatHost runs the chat login's own command the same way, so a CliLite shows the line the
 * owner's CLIs show (model, repo, context %, login).
 */

/** The statusLine setting as Claude Code reads it. */
export interface StatusLineSetting {
  readonly command: string;
  /** Seconds between redraws; absent, it redraws only when the session changes. */
  readonly refreshInterval?: number;
  readonly padding?: number;
}

/** What chat.statusLine answers: the command's output (null with no command or no output) and how often to ask again. */
export interface ChatStatusLine {
  readonly text: string | null;
  readonly refreshSeconds: number | null;
}

/** The chat facts the status JSON is made from. */
export interface StatusFacts {
  readonly sessionId: string | null;
  readonly transcriptPath: string | null;
  readonly cwd: string;
  readonly model: string | null;
  readonly permissionMode: string | null;
  readonly costUsd: number;
  readonly durationMs: number;
  /** The tokens in context after the last reply, from the transcript; null when unknown (M.ORCH-T5517). */
  readonly contextTokens?: number | null;
  /** The model's context window, from the SDK's last result; null when unknown. */
  readonly contextWindow?: number | null;
}

/** How long the command may run; Claude Code gives a status line a few seconds. */
export const statusLineTimeoutMs = 5000;

/** The most output kept, so a runaway command can't flood the page. */
const maxOutputChars = 4000;

/**
 * The statusLine setting in force for a chat in `cwd` on the login whose config folder is `configDir`, as Claude Code
 * picks it: the project's settings.local.json, then its settings.json, then the login's settings.json; the first that has
 * a command-type statusLine wins.
 */
export function statusLineSettingFor(
  configDir: string,
  cwd: string,
  read: (file: string) => string | undefined = readText,
): StatusLineSetting | undefined {
  const files = [
    path.join(cwd, ".claude", "settings.local.json"),
    path.join(cwd, ".claude", "settings.json"),
    path.join(configDir, "settings.json"),
  ];
  for (const file of files) {
    const text = read(file);
    if (text === undefined) continue;
    let settings: unknown;
    try {
      settings = JSON.parse(text);
    } catch {
      continue;
    }
    if (typeof settings !== "object" || settings === null) continue;
    const line = (settings as { statusLine?: unknown }).statusLine;
    if (typeof line !== "object" || line === null) continue;
    const { type, command, refreshInterval, padding } = line as Record<string, unknown>;
    if ((type ?? "command") !== "command" || typeof command !== "string" || !command.trim()) continue;
    return {
      command,
      ...(typeof refreshInterval === "number" && refreshInterval > 0 ? { refreshInterval } : {}),
      ...(typeof padding === "number" ? { padding } : {}),
    };
  }
  return undefined;
}

/** Claude Code's status JSON for the chat. */
export function statusInput(facts: StatusFacts): Record<string, unknown> {
  const window = contextWindowOf(facts.contextTokens, facts.contextWindow);
  return {
    hook_event_name: "Status",
    session_id: facts.sessionId ?? "",
    transcript_path: facts.transcriptPath ?? "",
    cwd: facts.cwd,
    permission_mode: facts.permissionMode ?? "default",
    model: { id: facts.model ?? "", display_name: modelDisplayName(facts.model) },
    workspace: { current_dir: facts.cwd, project_dir: facts.cwd },
    version: "clilite",
    output_style: { name: "default" },
    cost: {
      total_cost_usd: facts.costUsd,
      total_duration_ms: facts.durationMs,
      total_api_duration_ms: facts.durationMs,
      total_lines_added: 0,
      total_lines_removed: 0,
    },
    exceeds_200k_tokens: (facts.contextTokens ?? 0) > 200_000,
    ...(window ? { context_window: window } : {}),
  };
}

/** How much of a transcript's end is read to find its last reply's usage. */
const transcriptTailBytes = 256 * 1024;

/**
 * The tokens in context after a session's last reply (M.ORCH-T5517), as Claude Code counts them for its status JSON: the last
 * assistant entry's usage, input + cache read + cache creation. Null when the transcript can't be read or has no reply yet.
 */
export function contextTokensOf(transcriptPath: string | null, read: (file: string, tailBytes: number) => string | undefined = readTail): number | null {
  if (!transcriptPath) return null;
  const text = read(transcriptPath, transcriptTailBytes);
  if (text === undefined) return null;
  const lines = text.split(/\r?\n/);
  for (let i = lines.length - 1; i >= 0; i--) {
    const line = lines[i]?.trim();
    if (!line) continue;
    let entry: unknown;
    try {
      entry = JSON.parse(line);
    } catch {
      continue;
    }
    if (typeof entry !== "object" || entry === null) continue;
    const { type, isSidechain, message } = entry as { type?: unknown; isSidechain?: unknown; message?: { usage?: Record<string, unknown> } };
    if (type !== "assistant" || isSidechain === true || !message?.usage) continue;
    const n = (key: string) => (typeof message.usage?.[key] === "number" ? message.usage[key] : 0);
    return n("input_tokens") + n("cache_read_input_tokens") + n("cache_creation_input_tokens");
  }
  return null;
}

/** Claude Code's context_window object: the window, the tokens used and the percentage (0-100, whole); null when unknown. */
export function contextWindowOf(tokens: number | null | undefined, window: number | null | undefined): Record<string, number> | null {
  if (tokens === null || tokens === undefined || !window || window <= 0) return null;
  return {
    context_window_size: window,
    total_input_tokens: tokens,
    used_percentage: Math.min(100, Math.round((100 * tokens) / window)),
  };
}

/** A model id's display name for the status JSON: claude-opus-5-5 is "Opus 5.5". */
export function modelDisplayName(model: string | null): string {
  if (!model) return "Claude";
  const match = /^claude-([a-z]+)-(\d+)-(\d+)(?:-\d{8})?$/i.exec(model);
  if (!match?.[1]) return model;
  return `${match[1].charAt(0).toUpperCase()}${match[1].slice(1)} ${String(match[2])}.${String(match[3])}`;
}

/**
 * Runs the status command in `cwd` with `input` as JSON on stdin; resolves its output with trailing blank lines dropped,
 * or null when it fails, prints nothing, or runs past `timeoutMs` (then it is killed).
 */
export function runStatusLine(
  command: string,
  input: Record<string, unknown>,
  cwd: string,
  env: NodeJS.ProcessEnv,
  timeoutMs = statusLineTimeoutMs,
): Promise<string | null> {
  return new Promise((resolve) => {
    let out = "";
    let done = false;
    const finish = (text: string | null) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      resolve(text);
    };
    let child: ReturnType<typeof spawn> | undefined;
    const timer = setTimeout(() => {
      child?.kill();
      finish(null);
    }, timeoutMs);
    timer.unref();
    try {
      child = spawn(command, { shell: true, cwd, env, windowsHide: true, stdio: ["pipe", "pipe", "ignore"] });
      child.stdout?.setEncoding("utf8");
      child.stdout?.on("data", (chunk: string) => {
        if (out.length < maxOutputChars) out += chunk;
      });
      child.on("error", () => {
        finish(null);
      });
      child.on("close", (code) => {
        const text = out.slice(0, maxOutputChars).replace(/\s+$/, "");
        finish(code === 0 && text ? text : null);
      });
      child.stdin?.on("error", () => undefined);
      child.stdin?.end(JSON.stringify(input));
    } catch {
      finish(null);
    }
  });
}

function readText(file: string): string | undefined {
  try {
    return readFileSync(file, "utf8");
  } catch {
    return undefined;
  }
}

function readTail(file: string, tailBytes: number): string | undefined {
  let fd: number | undefined;
  try {
    fd = openSync(file, "r");
    const size = fstatSync(fd).size;
    const length = Math.min(size, tailBytes);
    const buffer = Buffer.alloc(length);
    readSync(fd, buffer, 0, length, size - length);
    return buffer.toString("utf8");
  } catch {
    return undefined;
  } finally {
    if (fd !== undefined) closeSync(fd);
  }
}
