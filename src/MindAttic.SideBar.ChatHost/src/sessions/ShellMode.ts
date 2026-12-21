import { spawn } from "node:child_process";
import { existsSync } from "node:fs";

/**
 * Claude Code's bash mode in a CliLite (M.ORCH-T5515): a line starting with `!` runs as a shell command in the chat's folder
 * on its login's env, with no model turn. Its output is shown, and goes to Claude with the next message in the tags Claude
 * Code records bash mode in.
 */

/** What chat.shell answers. */
export interface ChatShellResult {
  readonly stdout: string;
  readonly stderr: string;
  /** The exit code; null when it was killed for running too long or couldn't start. */
  readonly code: number | null;
  readonly timedOut: boolean;
}

/** How long a `!` command may run (Claude Code's Bash default is two minutes). */
export const shellTimeoutEnvVar = "MINDATTIC_CLILITE_SHELL_TIMEOUT_SECONDS";
const defaultShellTimeoutSeconds = 120;

/** The most output kept per stream. */
export const shellMaxOutputChars = 30_000;

/** The `!` command's timeout, from MINDATTIC_CLILITE_SHELL_TIMEOUT_SECONDS (a whole number >= 1), else 120 s. */
export function shellTimeoutMs(env = process.env): number {
  const text = (env[shellTimeoutEnvVar] ?? "").trim();
  const seconds = /^\d+$/.test(text) && Number(text) >= 1 ? Number(text) : defaultShellTimeoutSeconds;
  return seconds * 1000;
}

/**
 * The shell a `!` command runs in, as Claude Code picks one: on Windows Git Bash (CLAUDE_CODE_GIT_BASH_PATH, else Git's own
 * install), falling back to the system shell; elsewhere the system shell.
 */
export function shellFor(env: NodeJS.ProcessEnv, exists: (file: string) => boolean = existsSync, platform = process.platform): string | true {
  if (platform !== "win32") return true;
  const candidates = [
    env.CLAUDE_CODE_GIT_BASH_PATH,
    env.ProgramFiles ? `${env.ProgramFiles}\\Git\\bin\\bash.exe` : undefined,
    "C:\\Program Files\\Git\\bin\\bash.exe",
  ];
  return candidates.find((file): file is string => typeof file === "string" && file !== "" && exists(file)) ?? true;
}

/** Runs `command` through the shell in `cwd`; stdout and stderr kept up to shellMaxOutputChars each; killed at `timeoutMs`. */
export function runShell(command: string, cwd: string, env: NodeJS.ProcessEnv, timeoutMs = shellTimeoutMs()): Promise<ChatShellResult> {
  return new Promise((resolve) => {
    let stdout = "";
    let stderr = "";
    let done = false;
    let timedOut = false;
    const keep = (current: string, chunk: string) => (current.length < shellMaxOutputChars ? current + chunk : current);
    const finish = (code: number | null) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      resolve({ stdout: stdout.slice(0, shellMaxOutputChars), stderr: stderr.slice(0, shellMaxOutputChars), code, timedOut });
    };
    let child: ReturnType<typeof spawn> | undefined;
    const timer = setTimeout(() => {
      timedOut = true;
      child?.kill();
      finish(null);
    }, timeoutMs);
    timer.unref();
    try {
      child = spawn(command, { shell: shellFor(env), cwd, env, windowsHide: true, stdio: ["ignore", "pipe", "pipe"] });
      child.stdout?.setEncoding("utf8");
      child.stderr?.setEncoding("utf8");
      child.stdout?.on("data", (chunk: string) => {
        stdout = keep(stdout, chunk);
      });
      child.stderr?.on("data", (chunk: string) => {
        stderr = keep(stderr, chunk);
      });
      child.on("error", (error) => {
        stderr = keep(stderr, error.message);
        finish(null);
      });
      child.on("close", (code) => {
        finish(code);
      });
    } catch (error) {
      stderr = error instanceof Error ? error.message : String(error);
      finish(null);
    }
  });
}
