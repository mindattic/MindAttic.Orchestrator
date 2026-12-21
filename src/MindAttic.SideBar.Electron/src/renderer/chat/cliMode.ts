import type { Transcript } from "./model/transcript";
/**
 * The CliLite window's Claude-CLI mode (M.ORCH-T5510): the window looks and is driven like Claude Code in a terminal. A
 * draggable title bar names the repo; the transcript is monospace on near-black with `>` prompts and `●` bullets; the input
 * sits between two rules under a working line; one status line under it names the model, the repo and the mode. Nothing is
 * picked from a list: the model changes with /model and the mode with /plan (and /goal, which Claude Code itself runs).
 */

/** A slash command the window handles itself instead of sending it to Claude Code. */
export type CliCommand =
  /** `/model` alone: say the model in use and how to change it. `/model <id>`: switch to it. */
  | { readonly kind: "model"; readonly model: string | null }
  /** `/plan`: plan mode on. `/plan off`: back to the default mode. */
  | { readonly kind: "plan"; readonly on: boolean }
  /** `/exit` or `/quit`: end the chat and close its window, as Claude Code's /exit ends the session. */
  | { readonly kind: "exit" }
  /** `!command`: bash mode, the command run in the chat's folder with no model turn (M.ORCH-T5515). */
  | { readonly kind: "shell"; readonly command: string };

/** The command `text` is, when the window handles it; undefined for anything Claude Code gets (/goal included). */
export function parseCliCommand(text: string): CliCommand | undefined {
  if (text.trimStart().startsWith("!")) {
    const command = text.trimStart().slice(1).trim();
    return command ? { kind: "shell", command } : undefined;
  }
  if (/^\/(exit|quit)\s*$/i.test(text.trim())) return { kind: "exit" };
  const match = /^\/(model|plan)(?:\s+(\S+))?\s*$/i.exec(text.trim());
  if (!match) return undefined;
  const arg = match[2] ?? null;
  if (match[1]?.toLowerCase() === "model") return { kind: "model", model: arg };
  const word = arg?.toLowerCase() ?? "on";
  if (word !== "on" && word !== "off") return undefined;
  return { kind: "plan", on: word === "on" };
}

/** The title bar's title: the repo's folder name, from the chat's working folder. */
export function repoTitle(cwd: string | null | undefined, fallback = "CliLite"): string {
  const name = (cwd ?? "").replace(/[\\/]+$/, "").split(/[\\/]/).pop() ?? "";
  return name || fallback;
}

/** A model id as the Claude CLI's status line shows it: claude-opus-5-5 is "Opus 5.5". */
export function modelLabel(model: string | null | undefined): string {
  if (!model) return "";
  const match = /^claude-([a-z]+)-(\d+)-(\d+)(?:-\d{8})?$/i.exec(model);
  if (!match?.[1]) return model;
  return `${match[1].charAt(0).toUpperCase()}${match[1].slice(1)} ${String(match[2])}.${String(match[3])}`;
}

/** The status line's mode part, as Claude Code shows it under its box ("⏸ plan mode on (shift+tab to cycle)"); "" in the default mode. */
export function modeLabel(mode: string | null | undefined): string {
  switch (mode) {
    case "plan":
      return "⏸ plan mode on (shift+tab to cycle)";
    case "acceptEdits":
      return "⏵⏵ accept edits on (shift+tab to cycle)";
    case "bypassPermissions":
      return "⏵⏵ bypass permissions on (shift+tab to cycle)";
    case "auto":
      return "⏵⏵ auto mode on (shift+tab to cycle)";
    default:
      return "";
  }
}

/** The working line while a turn runs, as Claude Code's spinner line: "Working… (12s · esc to interrupt)". */
export function workingLine(elapsedMs: number): string {
  const seconds = Math.max(0, Math.floor(elapsedMs / 1000));
  const time = seconds < 60 ? `${String(seconds)}s` : `${String(Math.floor(seconds / 60))}m ${String(seconds % 60)}s`;
  return `Working… (${time} · esc to interrupt)`;
}

/** The longest argument a tool line shows before it is cut with "…". */
const CLI_TOOL_ARG_MAX = 120;

/** The name Claude Code prints before a tool's argument: Edit is "Update", Grep and Glob are "Search", Task is "Task". */
export function cliToolName(name: string): string {
  switch (name) {
    case "Edit":
    case "MultiEdit":
    case "NotebookEdit":
      return "Update";
    case "Grep":
    case "Glob":
      return "Search";
    case "WebFetch":
      return "Fetch";
    case "WebSearch":
      return "Web Search";
    default:
      return name;
  }
}

/** A tool call's line as Claude Code prints it: "Bash(git status)", "Read(src/app.ts)", "Update(src/app.ts)". */
export function cliToolLine(name: string, input: unknown): string {
  const record = typeof input === "object" && input !== null ? (input as Record<string, unknown>) : {};
  const keys = ["command", "file_path", "notebook_path", "pattern", "url", "query", "description", "prompt", "skill"];
  const value = keys.map((key) => record[key]).find((v): v is string => typeof v === "string" && v.trim() !== "");
  const first = (value ?? "").trim().split(/\r?\n/)[0] ?? "";
  const arg = first.length > CLI_TOOL_ARG_MAX ? `${first.slice(0, CLI_TOOL_ARG_MAX - 1)}…` : first;
  return `${cliToolName(name)}(${arg})`;
}

/**
 * A Bash call with a description, as Claude Code draws it now (M.ORCH-T5527): the description is the tool's line and
 * "$ command" sits under its "⎿" while it runs; undefined for any other call, which keeps "Name(arg)".
 */
export function cliBashLines(name: string, input: unknown): { readonly head: string; readonly command: string } | undefined {
  if (name !== "Bash" || typeof input !== "object" || input === null) return undefined;
  const { description, command } = input as { description?: unknown; command?: unknown };
  if (typeof description !== "string" || !description.trim() || typeof command !== "string") return undefined;
  const first = command.trim().split(/\r?\n/)[0] ?? "";
  return { head: description.trim(), command: `$ ${first.length > CLI_TOOL_ARG_MAX ? `${first.slice(0, CLI_TOOL_ARG_MAX - 1)}…` : first}` };
}

/** A tool result's lines under its "⎿", as Claude Code folds them: the first `keep` lines, and how many more are hidden. */
export function cliResultLines(content: string, keep = 3): { readonly lines: readonly string[]; readonly hidden: number } {
  const lines = content.split(/\r?\n/);
  while (lines.length > 0 && lines[lines.length - 1]?.trim() === "") lines.pop();
  if (lines.length === 0) return { lines: ["(No content)"], hidden: 0 };
  return { lines: lines.slice(0, keep), hidden: Math.max(0, lines.length - keep) };
}

/** One `!` command run in bash mode and what it printed. */
export interface ShellRun {
  readonly command: string;
  readonly stdout: string;
  readonly stderr: string;
}

/**
 * The bash-mode runs as Claude Code records them for the model (M.ORCH-T5515): each `<bash-input>` with its
 * `<bash-stdout>` and `<bash-stderr>`, one after another; "" with none.
 */
export function bashContext(runs: readonly ShellRun[]): string {
  return runs
    .map((run) => `<bash-input>${run.command}</bash-input>\n<bash-stdout>${run.stdout.replace(/\s+$/, "")}</bash-stdout><bash-stderr>${run.stderr.replace(/\s+$/, "")}</bash-stderr>`)
    .join("\n");
}

/** The message sent after bash-mode runs: their record, then the person's text. */
export function withBashContext(runs: readonly ShellRun[], text: string): string {
  const context = bashContext(runs);
  return context ? `${context}\n\n${text}` : text;
}

/**
 * The state glyph before the window's title (M.ORCH-T5516), as a Claude CLI's terminal title carries one: working ◑,
 * waiting on you ?, idle ○, ChatHost down ·; "" when unknown.
 */
export function titleGlyph(status: string | null | undefined): string {
  switch (status) {
    case "busy":
      return "◑";
    case "asking":
      return "?";
    case "idle":
      return "○";
    case "unavailable":
      return "·";
    default:
      return "";
  }
}

/** The window's title: its state glyph and repo, e.g. "◑ Prose". */
export function windowTitle(status: string | null | undefined, cwd: string | null | undefined): string {
  const glyph = titleGlyph(status);
  return glyph ? `${glyph} ${repoTitle(cwd)}` : repoTitle(cwd);
}

/**
 * Ctrl+R's search through earlier prompts (M.ORCH-T5518), as Claude Code's: the `skip`-th newest prompt in `history`
 * (oldest first) containing `query`, case-insensitive, the same prompt never twice; undefined when there is no such one.
 */
export function historyMatch(history: readonly string[], query: string, skip = 0): string | undefined {
  const needle = query.toLowerCase();
  const seen = new Set<string>();
  let left = skip;
  for (let i = history.length - 1; i >= 0; i--) {
    const prompt = history[i] ?? "";
    if (!prompt.trim() || seen.has(prompt)) continue;
    seen.add(prompt);
    if (!prompt.toLowerCase().includes(needle)) continue;
    if (left === 0) return prompt;
    left--;
  }
  return undefined;
}

/** The mode's word in the status line (M.ORCH-T5523): default, plan, accept edits, bypass or auto. */
export function modeWord(mode: string | null | undefined): string {
  switch (mode) {
    case "plan":
      return "plan";
    case "acceptEdits":
      return "accept edits";
    case "bypassPermissions":
      return "bypass";
    case "auto":
      return "auto";
    default:
      return "default";
  }
}

const modeAnsi: Readonly<Record<string, string>> = {
  plan: "\u001b[34m",
  "accept edits": "\u001b[35m",
  bypass: "\u001b[31m",
  auto: "\u001b[33m",
  default: "\u001b[2m",
};

/** A "|" between status segments, with the spaces and colour codes around it. */
const separator = new RegExp(`[ \\t]*(?:${String.fromCharCode(27)}\\[[0-9;]*m)*\\|(?:${String.fromCharCode(27)}\\[[0-9;]*m)*[ \\t]*`);

/**
 * The status line with the mode put in as its second segment (M.ORCH-T5523), so it reads MODEL | MODE | REPO | CONTEXT [User]:
 * after the line's first "|", with that same separator after it; at the end when the line has no "|". Only its first line is kept.
 */
export function withModeSegment(line: string, mode: string | null | undefined): string {
  const first = line.split(/\r?\n/, 1)[0] ?? "";
  const word = modeWord(mode);
  const coloured = `${modeAnsi[word] ?? ""}${word}\u001b[0m`;
  const found = separator.exec(first);
  if (!found) return first.trim() ? `${first} | ${coloured}` : coloured;
  const cut = found.index + found[0].length;
  return `${first.slice(0, cut)}${coloured}${found[0]}${first.slice(cut)}`;
}

/**
 * The chat's state from its own transcript (M.ORCH-T5526), as its SideBar row's badge names it: "asking" while a permission
 * or question waits on you, "busy" while a turn runs, else "idle".
 */
export function transcriptStatus(transcript: Pick<Transcript, "items" | "streaming">): "busy" | "asking" | "idle" {
  const last = transcript.items.at(-1);
  if (last?.kind === "assistant") {
    for (const block of last.blocks) {
      if (block.type === "permission" && block.decision === null) return "asking";
      if (block.type === "question" && block.answers === undefined) return "asking";
    }
  }
  return transcript.streaming ? "busy" : "idle";
}
