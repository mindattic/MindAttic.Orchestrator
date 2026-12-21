import { spawn } from "node:child_process";
import { mkdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";

/**
 * A CliLite's repo services (M.ORCH-T5513, PRS-T1714, IP-T805). Claude Code runs a project's SessionStart hooks when its
 * process starts, which for a CliLite is its first message and again after every park, never when the chat is opened. So
 * ChatHost runs the repo's own project SessionStart hooks itself as a CliLite opens (Prose's and IdiotProof's start their
 * Hubs), and keeps the open chats in a file a repo's service reads to know a CliLite still uses it while parked (Prose's
 * Hub stops itself when no Prose client runs).
 */

/** One open chat, as the open-chats file lists it. */
export interface OpenChat {
  readonly chatId: string;
  readonly cwd: string;
  readonly provider: string | null;
  readonly login: string;
}

/** The open-chats file's shape: ChatHost's pid, so a reader can tell a file left by a ChatHost that died, and the chats. */
export interface OpenChatsFile {
  readonly pid: number;
  readonly at: string;
  readonly chats: readonly OpenChat[];
}

/** The settings files of a project whose hooks Claude Code runs (project, then local). */
export const projectSettingsFiles = [".claude/settings.json", ".claude/settings.local.json"] as const;

/** How long one SessionStart hook may run before ChatHost stops waiting for it (it is left running). */
export const repoHookTimeoutEnvVar = "MINDATTIC_CLILITE_HOOK_TIMEOUT_SECONDS";
const defaultHookTimeoutSeconds = 120;

/** Where ChatHost keeps the open chats: %LOCALAPPDATA%\MindAttic\Orchestrator\open-chats.json. */
export function openChatsPath(env = process.env): string {
  const local = env.LOCALAPPDATA?.trim() ? env.LOCALAPPDATA.trim() : path.join(os.homedir(), "AppData", "Local");
  return path.join(local, "MindAttic", "Orchestrator", "open-chats.json");
}

/** Writes the open chats (via a temp file and a rename, so a reader never sees half of it); a failure is only logged by the caller. */
export function writeOpenChats(chats: readonly OpenChat[], file = openChatsPath()): void {
  mkdirSync(path.dirname(file), { recursive: true });
  const body: OpenChatsFile = { pid: process.pid, at: new Date().toISOString(), chats };
  const temp = `${file}.${String(process.pid)}.tmp`;
  writeFileSync(temp, JSON.stringify(body, null, 2), "utf8");
  renameSync(temp, file);
}

/**
 * The commands of the project's SessionStart hooks in `cwd`, as Claude Code reads them: each settings file's
 * hooks.SessionStart groups whose matcher is absent, "", "*" or matches "startup", every command-type hook in them.
 */
export function projectSessionStartCommands(cwd: string, read: (file: string) => string | undefined = readText): string[] {
  const commands: string[] = [];
  for (const relative of projectSettingsFiles) {
    const text = read(path.join(cwd, relative));
    if (text === undefined) continue;
    let settings: unknown;
    try {
      settings = JSON.parse(text);
    } catch {
      continue;
    }
    for (const group of sessionStartGroups(settings)) {
      if (!matchesStartup(group.matcher)) continue;
      for (const hook of Array.isArray(group.hooks) ? (group.hooks as unknown[]) : []) {
        if (isRecord(hook) && (hook.type ?? "command") === "command" && typeof hook.command === "string" && hook.command.trim())
          commands.push(hook.command);
      }
    }
  }
  return commands;
}

/** The seconds a hook may run, from MINDATTIC_CLILITE_HOOK_TIMEOUT_SECONDS (a whole number >= 1), else 120. */
export function repoHookTimeoutMs(env = process.env): number {
  const text = (env[repoHookTimeoutEnvVar] ?? "").trim();
  const seconds = /^\d+$/.test(text) && Number(text) >= 1 ? Number(text) : defaultHookTimeoutSeconds;
  return seconds * 1000;
}

/**
 * Runs each of `commands` in `cwd` through the shell, as Claude Code runs a hook: the SessionStart input as JSON on stdin,
 * CLAUDE_PROJECT_DIR set. Resolves with each command's exit code (null when it timed out or couldn't start), in order.
 */
export async function runSessionStartHooks(
  commands: readonly string[],
  cwd: string,
  sessionId: string,
  env: NodeJS.ProcessEnv,
  timeoutMs = repoHookTimeoutMs(),
): Promise<(number | null)[]> {
  const input = JSON.stringify({ session_id: sessionId, cwd, hook_event_name: "SessionStart", source: "startup" });
  const codes: (number | null)[] = [];
  for (const command of commands) codes.push(await runOne(command, cwd, input, { ...env, CLAUDE_PROJECT_DIR: cwd }, timeoutMs));
  return codes;
}

function readText(file: string): string | undefined {
  try {
    return readFileSync(file, "utf8");
  } catch {
    return undefined;
  }
}

function runOne(command: string, cwd: string, input: string, env: NodeJS.ProcessEnv, timeoutMs: number): Promise<number | null> {
  return new Promise((resolve) => {
    let done = false;
    const finish = (code: number | null) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      resolve(code);
    };
    const timer = setTimeout(() => {
      finish(null);
    }, timeoutMs);
    timer.unref();
    try {
      const child = spawn(command, { shell: true, cwd, env, windowsHide: true, stdio: ["pipe", "ignore", "ignore"] });
      child.on("error", () => {
        finish(null);
      });
      child.on("exit", (code) => {
        finish(code);
      });
      child.stdin.on("error", () => undefined);
      child.stdin.end(input);
    } catch {
      finish(null);
    }
  });
}

interface HookGroup {
  readonly matcher?: unknown;
  readonly hooks?: unknown;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function sessionStartGroups(settings: unknown): HookGroup[] {
  if (!isRecord(settings) || !isRecord(settings.hooks)) return [];
  const groups = settings.hooks.SessionStart;
  return Array.isArray(groups) ? groups.filter(isRecord) : [];
}

/** A SessionStart matcher picks the source ("startup", "resume", "clear", "compact"): absent, "" or "*" means every one. */
function matchesStartup(matcher: unknown): boolean {
  if (matcher === undefined || matcher === null || matcher === "" || matcher === "*") return true;
  if (typeof matcher !== "string") return false;
  try {
    return new RegExp(`^(?:${matcher})$`).test("startup");
  } catch {
    return matcher === "startup";
  }
}
